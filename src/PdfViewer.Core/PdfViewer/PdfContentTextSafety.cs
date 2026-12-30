// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfViewer;

public static partial class PdfContentEditing
{
	// Bound the transient glyph table and grouping work separately. A dense CAD
	// page can contain hundreds of thousands of paths and only a few labels.
	private const int MaxPageCharacters = 250_000;
	private const int MaxGroupObjects = 16_384;
	private const int MaxGroupText = 2_048;
	private const int MaxSourceProgramBytes = 16 * 1024 * 1024;
	private const int MaxSourceParts = 256;
	private const int MaxTextLength = 5_000;

	private sealed class SourceGlyphs
	{
		public readonly List<(uint Code, double X, double Y)> Items = new();
		public PdfTextEditRestriction Restriction;
	}

	internal static PdfTextEditRestriction ClassifyCharacter(uint code, bool mappingError)
	{
		if (mappingError || code > 0x10ffff || !Rune.IsValid((int)code) ||
			code is < 32 or >= 0x7f and <= 0x9f or >= 0xe000 and <= 0xf8ff or 0xfffd or 0xfffe or 0xffff)
			return PdfTextEditRestriction.UnicodeMapping;
		if (code > 0xffff)
			return PdfTextEditRestriction.UnsupportedLayout;
		return PdfTextEditRestriction.None;
	}

	private static PdfTextEditRestriction ReadGlyphs(nint textPage, Dictionary<nint, SourceGlyphs> targets)
	{
		if (textPage == 0) return PdfTextEditRestriction.UnicodeMapping;
		int count = PdfiumNative.FPDFText_CountChars(textPage);
		if (count > MaxPageCharacters) return PdfTextEditRestriction.ResourceLimit;
		for (int i = 0; i < count; i++)
		{
			nint owner = PdfiumNative.FPDFText_GetTextObject(textPage, i);
			if (!targets.TryGetValue(owner, out var source) || PdfiumNative.FPDFText_IsGenerated(textPage, i) != 0) continue;
			uint code = PdfiumNative.FPDFText_GetUnicode(textPage, i);
			var error = ClassifyCharacter(code, PdfiumNative.FPDFText_HasUnicodeMapError(textPage, i) != 0);
			if (error == PdfTextEditRestriction.UnicodeMapping) source.Restriction = error;
			if (source.Restriction != PdfTextEditRestriction.None) continue;
			if (error != PdfTextEditRestriction.None) source.Restriction = error;
			else if (source.Items.Count == MaxTextLength) source.Restriction = PdfTextEditRestriction.ResourceLimit;
			else if (PdfiumNative.FPDFText_GetCharOrigin(textPage, i, out double x, out double y) == 0 ||
				!double.IsFinite(x + y)) source.Restriction = PdfTextEditRestriction.UnsupportedLayout;
			else source.Items.Add((code, x, y));
		}
		return PdfTextEditRestriction.None;
	}

	private static PdfContentObject InspectText(nint page, nint textPage, nint obj,
		PdfContentObject item, SourceGlyphs glyphs, PdfTextEditRestriction failure)
	{
		if (failure != PdfTextEditRestriction.None) return item with { TextRestriction = failure };
		if (glyphs.Restriction != PdfTextEditRestriction.None) return item with { TextRestriction = glyphs.Restriction };
		if (glyphs.Items.Count == 0)
		{
			bool empty = PdfiumNative.FPDFTextObj_GetText(obj, textPage, Array.Empty<ushort>(), 0) == 2;
			return item with { TextRestriction = empty ? PdfTextEditRestriction.Empty : PdfTextEditRestriction.UnicodeMapping };
		}
		bool marked = PdfiumNative.FPDFPageObj_CountMarks(obj) != 0;
		if (PdfiumNative.FPDFTextObj_GetTextRenderMode(obj) != 0 || marked && !SingleLayerMark(obj) ||
			PdfiumNative.FPDFPageObj_HasTransparency(obj) != 0 || PdfiumNative.FPDFTextObj_GetFont(obj) == 0 ||
			!TryTextRectangleClip(page, obj, item.Bounds, out var clip) ||
			PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix) == 0)
			return item with { TextRestriction = PdfTextEditRestriction.UnsupportedLayout };

		string text = string.Create(glyphs.Items.Count, glyphs.Items, static (chars, source) =>
		{
			for (int i = 0; i < source.Count; i++) chars[i] = (char)source[i].Code;
		});
		var part = DescribeLinePart(page, textPage, obj, item, text);
		var p = part.TextPlacement!;
		double nx = double.Hypot(p.XAxis.X, p.XAxis.Y);
		double ny = double.Hypot(p.DownAxis.X, p.DownAxis.Y);
		double det = p.XAxis.X * p.DownAxis.Y - p.XAxis.Y * p.DownAxis.X;
		if (!double.IsFinite(det + part.EffectiveFontSize + p.Baseline.X + p.Baseline.Y + p.InkWidth) ||
			nx < 1e-9 || ny < 1e-9 || Math.Abs(det) < nx * ny * .01 || part.EffectiveFontSize <= 0 ||
			!TryReadTracking(obj, part, matrix, glyphs.Items, out var tracking) || marked && tracking != null)
			return item with { TextRestriction = PdfTextEditRestriction.UnsupportedLayout };
		return part with
		{
			InPlaceOnly = marked, TextClipBounds = clip, TextBlockWidth = Math.Max(.01, p.InkWidth * nx),
			TextLineHeight = part.EffectiveFontSize * 1.25,
			TextPlacement = tracking == null ? p : p with { Tracking = tracking }
		};
	}

	// Resolve against the live page on every destructive operation, including raw
	// automation callers. A record copied without its restrictions is not proof.
	private sealed record InPlaceTarget(PdfContentObject Source, TextContext? Context = null);

	private static InPlaceTarget? RequireTextWrite(PdfDocument document, int pageIndex,
		PdfContentObject expected, bool allowInPlace = false)
	{
		if (expected.Kind != PdfContentKind.Text && expected.TextParts.Count == 0) return null;
		RequireEditable(document);
		if (expected.TextRestriction == PdfTextEditRestriction.UnsafeRewrite) throw UnsafeRewrite();
		if (!expected.CanEditText || expected.TextParts.Count > MaxSourceParts) throw MoveOnly();
		nint page = document.OpenPage(pageIndex);
		if (page == 0) throw new IOException("Unable to load the content-editing page.");
		nint textPage = 0;
		try
		{
			IReadOnlyList<PdfContentObject> parts = expected.TextParts.Count == 0 ? [expected] : expected.TextParts;
			var targets = new Dictionary<nint, SourceGlyphs>(parts.Count);
			foreach (var part in parts)
			{
				if (!part.CanEditText || !targets.TryAdd(Resolve(page, part), new SourceGlyphs())) throw MoveOnly();
			}
			if (!targets.ContainsKey(Resolve(page, expected))) throw MoveOnly();
			textPage = PdfiumNative.FPDFText_LoadPage(page);
			var error = ReadGlyphs(textPage, targets);
			foreach (var part in parts)
			{
				nint obj = Resolve(page, part);
				var live = InspectText(page, textPage, obj, part, targets[obj], error);
				if (!live.CanEditText) throw MoveOnly();
				if (expected.PreserveStream || PdfiumNative.FPDFPage_CountObjects(page) > MaxGroupObjects)
				{
					if (!allowInPlace || parts.Count != 1 || expected.TextLines.Count > 1 ||
						expected.Text.Length > 0 && live.Text != expected.Text) throw UnsafeRewrite();
					return new InPlaceTarget(live with
					{
						PreserveStream = true, InPlaceOnly = true, FallbackOnly = expected.FallbackOnly,
						ReflowText = expected.ReflowText, WidthMode = expected.WidthMode
					}, ReadContext(page, live));
				}
				if (live.InPlaceOnly)
				{
					if (!allowInPlace || expected.TextParts.Count != 0 || expected.TextLines.Count != 0) throw MoveOnly();
					return new InPlaceTarget(live);
				}
			}
			return null;
		}
		finally
		{
			if (textPage != 0) PdfiumNative.FPDFText_ClosePage(textPage);
			PdfiumNative.FPDF_ClosePage(page);
		}

		static InvalidOperationException MoveOnly() => new("This text object can only be moved.");
	}

	[DllImport("pdfium")]
	private static extern nint FPDFPageObj_GetMark(nint obj, uint index);

	[DllImport("pdfium")]
	private static extern int FPDFPageObjMark_GetName(nint mark, [Out] byte[] buffer, uint length, out uint required);

	private static bool SingleLayerMark(nint obj)
	{
		if (PdfiumNative.FPDFPageObj_CountMarks(obj) != 1) return false;
		nint mark = FPDFPageObj_GetMark(obj, 0);
		var name = new byte[6];
		return mark != 0 && FPDFPageObjMark_GetName(mark, name, 6, out uint required) != 0 && required == 6 &&
			Encoding.Unicode.GetString(name) == "OC\0";
	}

	private static PdfTextEditGeometry EditInPlace(PdfDocument document, int pageIndex, InPlaceTarget target,
		string text, double size, byte[]? replacementFont, bool previewOnly = false)
	{
		var source = target.Source;
		if (replacementFont != null || source.FallbackOnly || source.ReflowText || source.WidthMode == PdfTextWidthMode.Fixed ||
			!double.IsFinite(size) || Math.Abs(size - source.EffectiveFontSize) > .001 ||
			string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength || text.Any(char.IsControl))
		{
			if (source.PreserveStream) throw UnsafeRewrite();
			throw new InvalidOperationException("Layer text requires the original font and size and a single line.");
		}
		if (source.Text == text) return ReadTextGeometry(document, pageIndex, source);
		if (target.Context != null) return EditOriginalStream(document, pageIndex, source, target.Context, text, previewOnly);
		PdfTextEditGeometry? geometry = null;
		Mutate(document, pageIndex, source, (page, obj) =>
		{
			nint mark = FPDFPageObj_GetMark(obj, 0);
			ReplaceTextOnObject(page, obj, text);
			PdfiumNative.FPDFPageObj_Transform(obj, 1, 0, 0, 1, 0, 0);
			Origin(page, out var left, out var top);
			if (!SingleLayerMark(obj) || FPDFPageObj_GetMark(obj, 0) != mark ||
				PdfiumNative.FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) == 0 ||
				!float.IsFinite(l + b + r + t) || r < l || t < b ||
				!TryTextRectangleClip(page, obj, new PdfRect(l - left, top - t, r - l, t - b), out var clip) ||
				!Nullable.Equals(clip, source.TextClipBounds))
				throw new InvalidOperationException("The edited paragraph would extend beyond its original clipping boundary. Reduce the font size or paragraph width.");
			geometry = ReadTextGeometryOnObject(page, obj, source);
		});
		return geometry!;
	}

	internal static bool AllowsEditableEmbedding(ReadOnlySpan<byte> data)
	{
		if (data.Length is < 12 or > 67_108_864) return false;
		int tables = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
		if (tables > (data.Length - 12) / 16) return false;
		for (int i = 0; i < tables; i++)
		{
			var entry = data.Slice(12 + i * 16, 16);
			if (!entry[..4].SequenceEqual("OS/2"u8)) continue;
			uint offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
			uint size = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
			if (size < 10 || offset + (long)size > data.Length) return false;
			return (BinaryPrimitives.ReadUInt16BigEndian(data[((int)offset + 8)..]) & 0x206) == 0;
		}
		return false;
	}

	private static void RequireEmbedding(byte[]? font)
	{
		if (font != null && !AllowsEditableEmbedding(font))
			throw new InvalidOperationException("The selected font does not permit editable outline embedding.");
	}
}
