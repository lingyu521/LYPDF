using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PdfViewer;

public static class PdfTextUrlWatermark
{
	private const string Dll = "pdfium.dll";
	private const int TextObject = 1;
	private const int FormObject = 5;
	private const int NameObject = 4;

	public enum Phase { Inspect, Remove, Verify }

	public sealed record CopyResult(byte[] Pdf, int MatchedPages, int RemovedOccurrences);

	private sealed record PageProof(PdfiumNative.FS_RECTF Bounds, (double, double) Media, int Rotation,
		string Label, int AnnotationCount, byte[] TextHash, byte[] PixelHash);

	public static bool TryAddress(string? address, out Uri? uri)
	{
		string? text = address?.Trim();
		if (text?.StartsWith("www.", StringComparison.OrdinalIgnoreCase) == true)
		{
			text = "http://" + text;
		}
		return PdfLinks.TryUri(text, out uri) && uri!.Scheme is "https" or "http";
	}

	// Call through the PDFium gate, with the document still open.
	public static bool CanModifyPageContent(PdfDocument document) =>
		PdfiumNative.CanModifyPageContent(document.DocPtr);

	// Per-document, short-lived lookup for the link manager and its verified
	// copy command. Ordinary links and protected documents stay on the old path.
	public sealed class CoveredLookup(PdfDocument document)
	{
		private Dictionary<int,string>? pages;

		internal string? Find(int index, nint page, CancellationToken token)
		{
			if (!document.AllowsEditRecovery || !CanModifyPageContent(document) || !WatermarkReview.MayCoverUrl(page))
				return null;
			if (pages == null)
			{
				var found = new Dictionary<int,string>();
				try
				{
					var review = WatermarkReview.Capture(document, token);
					foreach (var item in review.Scan(token).Items)
						if (item.Kind == MarkKind.HiddenUrl && item.CanRemove && TryAddress(item.Detail, out var uri))
							found.Add(item.Page, uri!.AbsoluteUri);
				}
				catch (IOException) { found.Clear(); }
				pages = found;
			}
			return pages.GetValueOrDefault(index);
		}

		public IReadOnlyList<PdfLinkAnnotation> ReadLinks(int index, CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			var links = PdfLinks.ReadPageWithText(document, index);
			if (!links.Any(link => link.Visible && !link.IsAnnotation)) return links;
			nint page = document.OpenPage(index);
			if (page == 0) return links;
			try
			{
				string? address = Find(index, page, token);
				return address == null ? links : links.Select(link =>
					!link.IsAnnotation && link.Target.Address == address ? link with { Visible = false } : link).ToArray();
			}
			finally { PdfiumNative.FPDF_ClosePage(page); }
		}
	}

	// Call through the PDFium gate. Inspection is read-only even on protected documents.
	public static int CountMatchingPages(PdfDocument document, Uri address, CancellationToken token = default)
	{
		int matched = 0;
		var covered = new CoveredLookup(document);
		for (int index = 0; index < document.PageCount; index++)
		{
			token.ThrowIfCancellationRequested();
			using var page = new PageText(document, index);
			if (FindForms(page, address).Count != 0 || covered.Find(index, page.Page, token) == address.AbsoluteUri)
			{
				matched++;
			}
		}
		return matched;
	}

	// Call through the PDFium gate. The working document and validated output are separate from the loaded original.
	public static CopyResult CreateCopy(byte[] original, string permissionPassword, Uri address, CancellationToken token,
		Action<Phase, int, int>? progress = null)
	{
		if (permissionPassword.Contains('\0'))
		{
			throw new UnauthorizedAccessException("无法验证 PDF 权限密码。");
		}
		nint password = permissionPassword.Length != 0 ? Marshal.StringToCoTaskMemUTF8(permissionPassword) : 0;
		try
		{
			using var document = OpenWithPermission(original, password);
			if (document.HasSignatures)
			{
				throw new IOException("已签名 PDF 无法移除水印。");
			}

			int revision = PdfiumNative.FPDF_GetSecurityHandlerRevision(document.DocPtr);
			uint permissions = PdfiumNative.FPDF_GetDocUserPermissions(document.DocPtr);
			int count = document.PageCount;
			var bookmarkHash = BookmarkHash(document);
			var sourceProof = new PageProof[count];
			int occurrences = 0;
			int matchedPages = 0;
			var covered = new CoveredLookup(document);
			var coveredPages = new HashSet<int>();
			for (int index = 0; index < count; index++)
			{
				token.ThrowIfCancellationRequested();
				using var page = new PageText(document, index);
				var forms = FindForms(page, address);
				var excluded = forms.Select(form => form.Text).ToHashSet();
				if (covered.Find(index, page.Page, token) == address.AbsoluteUri)
				{
					coveredPages.Add(index);
					excluded.Add(PdfiumNative.FPDFPage_GetObject(page.Page, 0));
				}
				if (excluded.Count != 0)
				{
					matchedPages++;
					occurrences += excluded.Count;
				}
				sourceProof[index] = CaptureProof(document, index, page, excluded);
				progress?.Invoke(Phase.Inspect, index + 1, count);
			}
			if (matchedPages == 0)
			{
				throw new IOException("未找到与该网址匹配的独立透明水印。");
			}

			// These forms contain only the selected transparent URL. Replacing their streams keeps
			// page content streams, geometry and ordering intact. A shared form becomes empty once.
			for (int index = 0; index < count; index++)
			{
				token.ThrowIfCancellationRequested();
				using var page = new PageText(document, index);
				foreach (var form in FindForms(page, address))
				{
					// Retain the inactive child until generation so PDFium will commit an empty stream.
					if (PdfiumNative.FPDFPageObj_SetIsActive(form.Text, 0) == 0 ||
						PdfiumNative.FPDFFormObj_GenerateContent(form.Form) == 0)
					{
						throw new IOException("无法更新水印内容流。");
					}
				}
				progress?.Invoke(Phase.Remove, index + 1, count);
			}

			token.ThrowIfCancellationRequested();
			byte[] bytes;
			if (coveredPages.Count > 0)
			{
				var review = WatermarkReview.Capture(document, token);
				var plan = review.Scan(token);
				var urls = plan.Items.Where(i => i.Kind == MarkKind.HiddenUrl && i.CanRemove &&
					TryAddress(i.Detail, out var uri) && uri!.AbsoluteUri == address.AbsoluteUri).ToArray();
				if (!coveredPages.SetEquals(urls.Select(i => i.Page))) throw new IOException("网址水印预检已变化。");
				bytes = review.Apply(plan, urls.Select(i => i.Id), token);
			}
			else
			{
				using var buffer = new MemoryStream();
				if (!PdfiumSave.SaveTo(document.DocPtr, buffer).ok)
				{
					throw new IOException("无法生成去水印 PDF 副本。");
				}
				bytes = buffer.ToArray();
			}
			using var reopened = OpenWithPermission(bytes, password);
			if (reopened.PageCount != count || PdfiumNative.FPDF_GetSecurityHandlerRevision(reopened.DocPtr) != revision ||
				PdfiumNative.FPDF_GetDocUserPermissions(reopened.DocPtr) != permissions || !BookmarkHash(reopened).AsSpan().SequenceEqual(bookmarkHash))
			{
				throw new IOException("核对副本失败，页数、书签或安全设置发生变化。");
			}

			for (int index = 0; index < count; index++)
			{
				token.ThrowIfCancellationRequested();
				using var page = new PageText(reopened, index);
				var expected = sourceProof[index];
				var actual = CaptureProof(reopened, index, page, excludedText: null);
				if (!actual.Bounds.Equals(expected.Bounds) || actual.Media != expected.Media || actual.Rotation != expected.Rotation ||
					actual.Label != expected.Label || actual.AnnotationCount != expected.AnnotationCount ||
					!actual.TextHash.AsSpan().SequenceEqual(expected.TextHash) || !actual.PixelHash.AsSpan().SequenceEqual(expected.PixelHash))
				{
					throw new IOException("核对副本失败，页面图面、文字或批注发生变化。");
				}
				if (PdfLinks.ReadPageWithText(reopened, index).Any(link => link.Target.Kind == PdfLinkKind.Uri &&
					TryAddress(link.Target.Address, out var found) && found!.AbsoluteUri == address.AbsoluteUri))
				{
					throw new IOException("此网址仍存在于其他页面内容中，无法仅通过移除透明水印清除。");
				}
				progress?.Invoke(Phase.Verify, index + 1, count);
			}
			token.ThrowIfCancellationRequested();
			return new(bytes, matchedPages, occurrences);
		}
		finally
		{
			if (password != 0)
			{
				Marshal.ZeroFreeCoTaskMemUTF8(password);
			}
		}
	}

	private static PdfDocument OpenWithPermission(byte[] bytes, nint password)
	{
		PdfDocument document;
		try
		{
			document = new PdfDocument(bytes, "", password);
		}
		catch (InvalidOperationException error) when (error.Message.Contains("错误码 4", StringComparison.Ordinal))
		{
			throw new UnauthorizedAccessException("PDF 权限密码缺失或不正确。");
		}
		if (!CanModifyPageContent(document))
		{
			document.Dispose();
			throw new UnauthorizedAccessException("PDF 权限密码缺失或不正确。");
		}
		return document;
	}

	private static List<(nint Form, nint Text)> FindForms(PageText page, Uri address)
	{
		var forms = new List<(nint Form, nint Text)>();
		for (int index = 0, count = PdfiumNative.FPDFPage_CountObjects(page.Page); index < count; index++)
		{
			nint form = PdfiumNative.FPDFPage_GetObject(page.Page, index);
			if (PdfiumNative.FPDFPageObj_GetType(form) != FormObject || PdfiumNative.FPDFFormObj_CountObjects(form) != 1 ||
				!HasPaginationArtifact(form))
			{
				continue;
			}
			nint text = PdfiumNative.FPDFFormObj_GetObject(form, 0);
			if (PdfiumNative.FPDFPageObj_GetType(text) != TextObject || !PaintsNothing(text))
			{
				continue;
			}
			ulong size = PdfiumNative.FPDFTextObj_GetText(text, page.Text, null!, 0);
			if (size <= 2 || size > 8192 || (size & 1) != 0)
			{
				continue;
			}
			var chars = new ushort[size / sizeof(ushort)];
			if (PdfiumNative.FPDFTextObj_GetText(text, page.Text, chars, size) == size &&
				TryAddress(new string(Array.ConvertAll(chars, item => (char)item)).TrimEnd('\0'), out var uri) &&
				uri!.AbsoluteUri == address.AbsoluteUri)
			{
				forms.Add((form, text));
			}
		}
		return forms;
	}

	private static bool PaintsNothing(nint text)
	{
		// Reject modes that contribute a clipping path, even if their colors are transparent.
		int mode = PdfiumNative.FPDFTextObj_GetTextRenderMode(text);
		if (mode == 3)
		{
			return true;
		}
		bool transparentFill = PdfiumNative.FPDFPageObj_GetFillColor(text, out _, out _, out _, out uint fill) != 0 && fill == 0;
		bool transparentStroke = PdfiumNative.FPDFPageObj_GetStrokeColor(text, out _, out _, out _, out uint stroke) != 0 && stroke == 0;
		return mode switch { 0 => transparentFill, 1 => transparentStroke, 2 => transparentFill && transparentStroke, _ => false };
	}

	private static bool HasPaginationArtifact(nint form)
	{
		// PDFium exposes a name-valued mark's type. Combined with the single invisible URL,
		// this restricts edits to standalone page artifacts and leaves ordinary PDF text alone.
		byte[] name = new byte[18]; // UTF-16 for Artifact plus the terminator
		for (uint index = 0, count = (uint)Math.Max(0, PdfiumNative.FPDFPageObj_CountMarks(form)); index < count; index++)
		{
			nint mark = FPDFPageObj_GetMark(form, index);
			if (FPDFPageObjMark_GetName(mark, name, (uint)name.Length, out uint required) != 0 &&
				required == name.Length && Encoding.Unicode.GetString(name, 0, 16) == "Artifact" &&
				FPDFPageObjMark_GetParamValueType(mark, "Type") == NameObject &&
				FPDFPageObjMark_GetParamValueType(mark, "Subtype") == NameObject)
			{
				return true;
			}
		}
		return false;
	}

	private static PageProof CaptureProof(PdfDocument doc, int index, PageText page, HashSet<nint>? excludedText)
	{
		if (!PdfPageBox.TryReadVisible(page.Page, out var bounds))
		{
			throw new IOException("无法核对页面边界。");
		}
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		Span<uint> scalar = stackalloc uint[1];
		int chars = PdfiumNative.FPDFText_CountChars(page.Text);
		for (int glyph = 0; glyph < chars; glyph++)
		{
			if (PdfiumNative.FPDFText_IsGenerated(page.Text, glyph) != 0 ||
				(excludedText != null && excludedText.Count != 0 && excludedText.Contains(PdfiumNative.FPDFText_GetTextObject(page.Text, glyph))))
			{
				continue;
			}
			scalar[0] = PdfiumNative.FPDFText_GetUnicode(page.Text, glyph);
			hash.AppendData(MemoryMarshal.AsBytes(scalar));
		}

		var (width, height) = doc.GetPageSize(index);
		if (!double.IsFinite(width + height) || width <= 0 || height <= 0)
		{
			throw new IOException("无法核对页面尺寸。");
		}
		double zoom = Math.Min(1, 1024 / (Math.Max(width, height) * (96.0 / 72)));
		var bitmap = doc.Render(index, zoom, 0);
		if (bitmap.Pixels == null || bitmap.Pixels.Length == 0)
		{
			throw new IOException("无法渲染页面进行图面核对。");
		}
		return new(bounds, doc.GetMediaBox(index), doc.GetPageRotation(index), doc.GetPageLabel(index),
			PdfiumNative.FPDFPage_GetAnnotCount(page.Page), hash.GetHashAndReset(), SHA256.HashData(bitmap.Pixels));
	}

	private static byte[] BookmarkHash(PdfDocument document) =>
		SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document.GetBookmarksTree()));

	private sealed class PageText : IDisposable
	{
		public nint Page { get; }
		public nint Text { get; }

		public PageText(PdfDocument document, int pageIndex)
		{
			Page = PdfiumNative.FPDF_LoadPage(document.DocPtr, pageIndex);
			if (Page == 0)
			{
				throw new IOException("无法读取 PDF 水印页面。");
			}
			Text = PdfiumNative.FPDFText_LoadPage(Page);
			if (Text == 0)
			{
				PdfiumNative.FPDF_ClosePage(Page);
				throw new IOException("无法读取 PDF 页面文字。");
			}
		}

		public void Dispose()
		{
			PdfiumNative.FPDFText_ClosePage(Text);
			PdfiumNative.FPDF_ClosePage(Page);
		}
	}

	[DllImport(Dll)]
	private static extern nint FPDFPageObj_GetMark(nint obj, uint index);

	[DllImport(Dll)]
	private static extern int FPDFPageObjMark_GetName(nint mark, [Out] byte[] buffer, uint length, out uint required);

	[DllImport(Dll)]
	private static extern int FPDFPageObjMark_GetParamValueType(nint mark, [MarshalAs(UnmanagedType.LPStr)] string key);
}
