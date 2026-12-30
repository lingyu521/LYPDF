using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PdfViewer;

public sealed partial class PdfDocument
{
	private const int DenseMarkupThreshold = 512;
	private bool _readerSource;
	private PdfDocument? _readerDisplay;
	private ReaderAnnotationPage? _readerDisplayInfo;

	// Opt in only for the initial reader file. Edit snapshots, recovery documents,
	// exports and in-memory assembly results must not opt in implicitly.
	public static PdfDocument OpenReaderFile(string path) => PrepareReader(new PdfDocument(path));

	// The caller owns a verified file lease. Never reopen its path to obtain bytes.
	public static PdfDocument OpenReaderFile(string path, FileStream source) =>
		PrepareReader(new PdfDocument(PdfInput.FromReaderStream(source), path, IntPtr.Zero));

	private static PdfDocument PrepareReader(PdfDocument doc)
	{
		try
		{
			doc._readerSource = doc.AllowsEditRecovery && PdfiumNative.FPDF_GetFormType(doc._doc) == 0;
			return doc;
		}
		catch { doc.Dispose(); throw; }
	}

	public bool CanReuseOriginalForReading =>
		_readerSource && !IsDisposed && ContentVersion == 0 && !_sourcePageOrderChanged;

	private void InvalidateReaderSource()
	{
		_readerSource = false;
		_historySource = false;
		ForgetRecentPage();
		ReleaseReaderDisplay();
	}

	private void ReleaseReaderDisplay()
	{
		_readerDisplay?.Dispose();
		_readerDisplay = null;
		_readerDisplayInfo = null;
	}

	// A path that ends at re has no paint operator. This deliberately does not
	// match S, f, B, Do, text, clipping, resource invocation, or a second path.
	private static readonly Regex UnpaintedRectangle = new(
		@"\A[ \r\n\t]*1 1 1 RG 0 w (?:[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+) +){4}re[ \r\n\t]*\z",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	internal static bool IsUnpaintedRectangle(string appearance) =>
		appearance.Length <= 255 && UnpaintedRectangle.IsMatch(appearance);

	private static bool IsNonPaintingReaderSquare(nint annot, ExternalPdfAnnotation item)
	{
		if (item.Subtype != PdfiumNative.FPDF_ANNOT_SQUARE || item.Flags != ExternalPdfAnnotation.ReadOnlyFlag ||
			item.GroupParentIndex >= 0 || item.IsReply || item.IsImageMarkup ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "Border") == 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "C") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "Measure") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "ITEx") != 0 ||
			PdfiumNative.FPDFAnnot_GetBorder(annot, out _, out _, out float width) == 0 || width != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "IC") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "BS") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "BE") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "Popup") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "IT") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "Image") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "GroupNesting") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "RT") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annot, "OC") != 0 || PdfiumNative.FPDFAnnot_HasKey(annot, "AS") != 0)
			return false;
		if (PdfiumNative.FPDFAnnot_HasKey(annot, "AP") == 0)
			return item.HasInvisibleCadShxAppearance;
		uint bytes = PdfiumNative.FPDFAnnot_GetAP(annot, 0, 0, 0);
		if (bytes is <= 2 or > 512 || bytes % 2 != 0 ||
			PdfiumNative.FPDFAnnot_GetAP(annot, 1, 0, 0) > 2 || PdfiumNative.FPDFAnnot_GetAP(annot, 2, 0, 0) > 2)
			return false;
		nint buffer = Marshal.AllocHGlobal((int)bytes);
		try
		{
			return PdfiumNative.FPDFAnnot_GetAP(annot, 0, buffer, bytes) == bytes &&
				IsUnpaintedRectangle(Marshal.PtrToStringUni(buffer, (int)bytes / 2 - 1)!);
		}
		finally { Marshal.FreeHGlobal(buffer); }
	}

	// File opens prepare the initial page while the managed save baseline is
	// computed. Cache only the first page the reader is about to request.
	public void PrepareFirstReaderPage()
	{
		if (CanReuseOriginalForReading && PageCount > 0 && !_disableLineWeights)
			_ = AcquireRenderPage(0, showExternalAnnotations: true);
	}

	// The display document already parses the whole page. On a dense first
	// frame use a metadata handle to validate the source, leaving content
	// parsing on the original until a real operation (e.g. text selection).
	private nint AcquireRenderPage(int index, bool showExternalAnnotations, System.Threading.CancellationToken cancellation = default)
	{
		if (!showExternalAnnotations || !CanReuseOriginalForReading || _disableLineWeights ||
			_heldIndex == index || _annotationPageCacheVersion != ContentVersion ||
			!_annotationAppearanceUsage.ContainsKey(index))
			return cancellation.IsCancellationRequested ? 0 : AcquirePage(index, cancellation);

		if (_readerDisplay is { } current && current._heldIndex == index &&
			_readerAnnotationPages.TryGetValue(index, out var cached) && ReferenceEquals(cached, _readerDisplayInfo))
			return current._heldPage;

		nint metadata = PdfiumNative.FPDF_LoadPageMetadata(_doc, index);
		if (metadata != 0)
		{
			try
			{
				if (PdfiumNative.FPDFPage_GetAnnotCount(metadata) >= DenseMarkupThreshold)
				{
					var info = GetReaderAnnotations(index, metadata);
					if (info.External.Count != 0 && info.NonPainting.Count >= DenseMarkupThreshold)
					{
						ReleasePageCacheCore(navigation: true);
						if (TryGetReaderDisplay(index, metadata, info, out var display, cancellation))
							return display;
					}
				}
			}
			finally { PdfiumNative.FPDF_ClosePage(metadata); }
		}
		return cancellation.IsCancellationRequested ? 0 : AcquirePage(index, cancellation);
	}

	private static bool RemoveNonPaintingFromCopy(nint page, ReaderAnnotationPage info, int originalCount,
		Func<bool>? shouldYield = null)
	{
		for (int i = info.NonPainting.Count - 1; i >= 0; i--)
		{
			if ((i & 127) == 0 && shouldYield?.Invoke() == true) return false;
			if (PdfiumNative.FPDFPage_RemoveAnnot(page, info.NonPainting[i]) == 0) return false;
		}
		return PdfiumNative.FPDFPage_GetAnnotCount(page) == originalCount - info.NonPainting.Count;
	}

	// Thumbnail rendering includes the native appearances of editable marks.
	// Never borrow the reader's masked page. Only the proven non-painting
	// objects may be removed, and only on a disposable copy of the input.
	private bool TryRenderDenseThumbnail(int index, int width, int height, Func<bool> shouldYield, out byte[]? pixels)
	{
		pixels = null;
		if (!CanReuseOriginalForReading || _disableLineWeights || _annotationPageCacheVersion != ContentVersion ||
			!_annotationAppearanceUsage.ContainsKey(index))
			return false;
		try
		{
			nint metadata = PdfiumNative.FPDF_LoadPageMetadata(_doc, index);
			if (metadata == 0) return false;
			ReaderAnnotationPage info;
			int count;
			try
			{
				count = PdfiumNative.FPDFPage_GetAnnotCount(metadata);
				if (count < DenseMarkupThreshold) return false;
				info = GetReaderAnnotations(index, metadata);
				if (info.NonPainting.Count < DenseMarkupThreshold) return false;
			}
			finally { PdfiumNative.FPDF_ClosePage(metadata); }

			if (shouldYield()) return true;
			using var copy = CreateOriginalSnapshot("");
			nint page = copy.AcquirePreviewPage(index, shouldYield);
			if (shouldYield()) return true;
			if (page == 0 || PdfiumNative.FPDFPage_GetAnnotCount(page) != count) return false;
			bool interrupted = false;
			if (!RemoveNonPaintingFromCopy(page, info, count, () => interrupted = shouldYield()))
				return interrupted;
			pixels = RasterExport.RenderInteractivePreview(copy, page, width, height, 0, shouldYield);
			return true;
		}
		catch (Exception e) when (e is IOException or InvalidOperationException or EntryPointNotFoundException)
		{
			return false;
		}
	}

	// Called only under PdfiumGate. Keep the original page and its annotation
	// indices untouched for picking, editing, saving, printing and export. This
	// disposable display copy is private to one held page, never returned by AcquirePage.
	private bool TryGetReaderDisplay(int index, nint sourcePage, ReaderAnnotationPage info, out nint display, System.Threading.CancellationToken cancellation = default)
	{
		if (ReferenceEquals(_readerDisplayInfo, info))
		{
			display = _readerDisplay?._heldPage ?? 0;
			return display != 0;
		}
		ReleaseReaderDisplay();
		_readerDisplayInfo = info;
		display = 0;
		PdfDocument? copy = null;
		try
		{
			copy = CreateOriginalSnapshot("");
			nint page = copy.AcquirePage(index, cancellation);
			int count = PdfiumNative.FPDFPage_GetAnnotCount(sourcePage);
			if (page == 0 || PdfiumNative.FPDFPage_GetAnnotCount(page) != count)
				return false;

			// Apply the ordinary managed-overlay mask before indices shift.
			foreach (int slot in info.Managed)
			{
				nint annot = PdfiumNative.FPDFPage_GetAnnot(page, slot);
				if (annot == 0) return false;
				try
				{
					int flags = PdfiumNative.FPDFAnnot_GetFlags(annot);
					if (PdfiumNative.FPDFAnnot_SetFlags(annot, flags | HiddenAnnotation) == 0)
						return false;
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(annot); }
			}
			if (!RemoveNonPaintingFromCopy(page, info, count))
				return false;
			_readerDisplay = copy;
			copy = null;
			display = page;
			return true;
		}
		catch (Exception e) when (e is IOException or InvalidOperationException or EntryPointNotFoundException)
		{
			return false;
		}
		finally
		{
			copy?.Dispose();
			if (display == 0 && cancellation.IsCancellationRequested) _readerDisplayInfo = null;
		}
	}
}
