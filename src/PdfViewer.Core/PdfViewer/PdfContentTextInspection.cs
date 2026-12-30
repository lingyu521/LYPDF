// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer;

public static partial class PdfContentEditing
{
	private readonly record struct Anchor(int Index, PdfiumNative.FS_MATRIX Matrix);
	private sealed record TextContext(int Ordinal, int Objects, int Images, int Marks, List<Anchor> Anchors);

	/// <summary>On-demand capability check for a selected text object, under PdfiumGate.</summary>
	public static PdfContentObject InspectTextEdit(PdfDocument document, int pageIndex, PdfContentObject expected)
	{
		RequireEditable(document);
		if (!expected.CanEditText) return expected;
		var source = expected.TextPlacement != null ? expected : ReadDetails(document, pageIndex, expected);
		bool mustPreserve = source.PreserveStream;
		try
		{
			nint page = document.OpenPage(pageIndex);
			if (page == 0) throw UnsafeRewrite();
			TextContext context;
			try
			{
				mustPreserve |= PdfiumNative.FPDFPage_CountObjects(page) > MaxGroupObjects;
				if (!mustPreserve && (source.TextParts.Count > 1 || source.TextLines.Count > 1)) return source;
				context = ReadContext(page, source);
			}
			finally { PdfiumNative.FPDF_ClosePage(page); }
			if (!mustPreserve && context.Images == 0) return source;
			if (source.TextParts.Count > 1 || source.TextLines.Count > 1) throw UnsafeRewrite();
			var plan = LocateText(document, pageIndex, source.Text, context.Ordinal);
			if (!mustPreserve && !plan.Inline) return source;
			return source with { InPlaceOnly = true, PreserveStream = true };
		}
		catch (Exception ex) when (StreamFailure(ex))
		{
			// Ordinary pages retain R035's independent image-count verification.
			return mustPreserve || ex is InlineExtentException ? source with { PreserveStream = true, InPlaceOnly = false,
				TextRestriction = PdfTextEditRestriction.UnsafeRewrite } : source;
		}
	}

	private static bool StreamFailure(Exception ex) => ex is IOException or InvalidDataException or
		ArgumentException or KeyNotFoundException or OverflowException or FormatException or InvalidOperationException;

	private static TextContext ReadContext(nint page, PdfContentObject source)
	{
		nint target = Resolve(page, source);
		int count = PdfiumNative.FPDFPage_CountObjects(page);
		int ordinal = -1, images = 0;
		var anchors = new List<Anchor>();
		for (int i = 0; i < count; i++)
		{
			nint obj = PdfiumNative.FPDFPage_GetObject(page, i);
			int kind = obj == 0 ? 0 : PdfiumNative.FPDFPageObj_GetType(obj);
			if (kind is < 1 or > 5) throw UnsafeRewrite();
			if (kind == 3) images++;
			if (kind != 1) continue;
			if (i == source.Index) ordinal = anchors.Count;
			if (anchors.Count >= MaxGroupObjects || PdfiumNative.FPDFPageObj_GetMatrix(obj, out var m) == 0)
				throw UnsafeRewrite();
			anchors.Add(new Anchor(i, m));
		}
		if (ordinal < 0) throw UnsafeRewrite();
		return new TextContext(ordinal, count, images, PdfiumNative.FPDFPageObj_CountMarks(target), anchors);
	}

	private static PdfTextEditGeometry EditOriginalStream(PdfDocument document, int pageIndex, PdfContentObject source,
		TextContext context, string text, bool previewOnly)
	{
		try
		{
			if (!document.CanShareHistoryInput || text.Any(char.IsSurrogate)) throw UnsafeRewrite();
			var plan = LocateText(document, pageIndex, source.Text, context.Ordinal);
			byte[] suffix = plan.Suffix(source.Text, text);
			PdfTextEditGeometry? result = null;
			document.InstallTextRevision(suffix, previewOnly, candidate =>
			{
				nint check = PdfiumNative.FPDF_LoadPage(candidate, pageIndex);
				if (check == 0) throw UnsafeRewrite();
				try { result = VerifyTextRevision(check, context, source, text); }
				finally { PdfiumNative.FPDF_ClosePage(check); }
			});
			return result!;
		}
		catch (IOException ex) when (ex.Message == ImageIntegrityError) { throw; }
		catch (Exception ex) when (StreamFailure(ex)) { throw UnsafeRewrite(); }
	}

	private static PdfTextEditGeometry VerifyTextRevision(nint page, TextContext before, PdfContentObject source, string text)
	{
		var after = ReadContext(page, source);
		if (before.Images != after.Images) throw new IOException(ImageIntegrityError);
		if (before.Objects != after.Objects || before.Marks != after.Marks || before.Ordinal != after.Ordinal ||
			before.Anchors.Count != after.Anchors.Count) throw UnsafeRewrite();
		// Text shared in one BT/ET can move even when its own bytes are intact.
		for (int i = 0; i < before.Anchors.Count; i++)
		{
			var a = before.Anchors[i];
			var b = after.Anchors[i];
			if (a.Index != b.Index || !Near(a.Matrix.a, b.Matrix.a) || !Near(a.Matrix.b, b.Matrix.b) ||
				!Near(a.Matrix.c, b.Matrix.c) || !Near(a.Matrix.d, b.Matrix.d) ||
				!Near(a.Matrix.e, b.Matrix.e) || !Near(a.Matrix.f, b.Matrix.f)) throw UnsafeRewrite();
		}
		nint obj = Resolve(page, source);
		if (PdfiumNative.FPDFPageObj_GetBounds(obj, out float l, out float btm, out float r, out float t) == 0 ||
			!float.IsFinite(l + btm + r + t) || r <= l || t <= btm) throw UnsafeRewrite();
		Origin(page, out double left, out double top);
		var bounds = new PdfRect(l - left, top - t, r - l, t - btm);
		if (source.TextClipBounds is { } clip && !TextBoundsInsideClip(bounds, clip)) throw UnsafeRewrite();
		nint textPage = PdfiumNative.FPDFText_LoadPage(page);
		if (textPage == 0) throw UnsafeRewrite();
		try
		{
			var glyphs = new SourceGlyphs();
			var failure = ReadGlyphs(textPage, new Dictionary<nint, SourceGlyphs> { [obj] = glyphs });
			var updated = InspectText(page, textPage, obj, source with { Bounds = bounds }, glyphs, failure);
			if (!updated.CanEditText || updated.Text != text || updated.FontFamily != source.FontFamily ||
				updated.FontSize != source.FontSize || !Nullable.Equals(updated.TextClipBounds, source.TextClipBounds))
				throw UnsafeRewrite();
			var geometry = ReadTextGeometryOnObject(page, obj, updated, textPage, verifiedText: text);
			if (!geometry.ExactMapping || geometry.Carets.Count != text.Length + 1) throw UnsafeRewrite();
			return geometry;
		}
		finally { PdfiumNative.FPDFText_ClosePage(textPage); }

		static bool Near(float a, float b) => Math.Abs(a - b) <= .001f;
	}
}
