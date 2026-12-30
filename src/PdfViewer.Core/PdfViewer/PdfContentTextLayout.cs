// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer;

public static partial class PdfContentEditing
{
	// A tracked label can produce one object per glyph. Load and scan the page
	// once to verify the written text and map the actual glyphs to caret offsets.
	private static PdfTextEditGeometry ReadWrittenGeometry(nint page, PdfContentObject block, string text,
		IReadOnlyList<LayoutRun> lines, IReadOnlyList<(LayoutRun Run, nint Obj, int Start, int Length)> pieces,
		ParagraphFont[] styles, nint spacingFont)
	{
		nint textPage = PdfiumNative.FPDFText_LoadPage(page);
		if (textPage == 0) throw new IOException("Unable to read the edited text.");
		try
		{
			var indices = new Dictionary<nint, List<int>>(pieces.Count);
			foreach (var piece in pieces)
				if (piece.Obj != 0) indices.Add(piece.Obj, new List<int>(piece.Length));
			int count = PdfiumNative.FPDFText_CountChars(textPage);
			if (count < 0 || count > MaxPageCharacters + MaxTextLength * 3)
				throw new InvalidOperationException("The edited page exceeds the text processing limit.");
			for (int i = 0; i < count; i++)
				if (indices.TryGetValue(PdfiumNative.FPDFText_GetTextObject(textPage, i), out var group) &&
					PdfiumNative.FPDFText_IsGenerated(textPage, i) == 0) group.Add(i);

			var carets = new PdfPoint[text.Length + 1];
			var bounds = new PdfRect[text.Length];
			var visualLines = new List<PdfTextVisualLine>(lines.Count);
			bool exact = true;
			int cursor = 0;
			foreach (var line in lines)
			{
				var end = line.Baseline;
				while (cursor < pieces.Count && ReferenceEquals(pieces[cursor].Run, line))
				{
					var piece = pieces[cursor++];
					if (piece.Obj == 0) continue;
					var chars = indices[piece.Obj];
					string expected = text.Substring(piece.Start, piece.Length);
					string actual = ReadEncodedText(piece.Obj, textPage, chars);
					if (actual != expected && (actual.Length != 0 || styles[piece.Start].Font != spacingFont ||
						expected.AsSpan().ContainsAnyExcept(' ')))
						throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", expected);
					var geometry = ReadTextGeometryOnObject(page, piece.Obj, block, textPage, chars, expected);
					exact &= geometry.ExactMapping;
					for (int i = 0; i < piece.Length; i++)
					{
						carets[piece.Start + i] = geometry.Carets[i];
						bounds[piece.Start + i] = geometry.CharacterBounds[i];
					}
					end = geometry.Carets[^1];
				}
				int offset = line.Start + line.Length;
				carets[offset] = end;
				visualLines.Add(new PdfTextVisualLine(line.Start, line.Length, line.Baseline, end));
				if (offset < text.Length && text[offset] == '\n') bounds[offset] = new PdfRect(end.X, end.Y, 0, 0);
			}
			return new PdfTextEditGeometry(text, carets, bounds, exact) { Lines = visualLines };
		}
		finally { PdfiumNative.FPDFText_ClosePage(textPage); }
	}

	/// <summary>Inspect the actual preview/commit geometry in unrotated page points.</summary>
	public static PdfTextLayoutWarning CheckTextLayout(PdfContentObject source, PdfTextEditGeometry geometry,
		double pointSize, PdfRect pageBounds, IReadOnlyList<PdfContentObject> nearby)
	{
		if (!double.IsFinite(pointSize) || pointSize <= 0) throw new ArgumentOutOfRangeException(nameof(pointSize));
		var warning = PdfTextLayoutWarning.None;
		bool fixedWidth = source.WidthMode == PdfTextWidthMode.Fixed ||
			source.WidthMode == PdfTextWidthMode.Auto && (source.ReflowText || source.TextLines.Count > 1);
		var placement = source.TextPlacement;
		if (fixedWidth && source.TextBlockWidth > 0)
		{
			if (geometry.Lines.Count == 0 && geometry.Carets.Count > 1)
				CheckLine(geometry.Carets[0], geometry.Carets[^1]);
			foreach (var line in geometry.Lines) CheckLine(line.Baseline, line.End);
		}

		double x1 = double.PositiveInfinity, y1 = double.PositiveInfinity;
		double x2 = double.NegativeInfinity, y2 = double.NegativeInfinity;
		foreach (var ink in geometry.CharacterBounds)
		{
			if (ink.Width <= 0 || ink.Height <= 0) continue;
			if (!TextBoundsInsideClip(ink, pageBounds)) warning |= PdfTextLayoutWarning.OutsidePage;
			if (TextBoundsInsideClip(ink, source.Bounds)) continue;
			x1 = Math.Min(x1, ink.X);
			y1 = Math.Min(y1, ink.Y);
			x2 = Math.Max(x2, ink.X + ink.Width);
			y2 = Math.Max(y2, ink.Y + ink.Height);
		}
		if (x2 <= x1 || y2 <= y1) return warning;

		// Reject most of a large vector page by the new ink's coarse extent before
		// testing individual glyphs. Never construct a glyph-by-object table.
		double gap = Math.Clamp(pointSize * .04, .15, .75);
		int remaining = 100_000;
		for (int i = 0; i < nearby.Count; i++)
		{
			var other = nearby[i];
			var b = other.Bounds;
			if (other.Index == source.Index || b.X > x2 + gap || b.Y > y2 + gap ||
				b.X + b.Width < x1 - gap || b.Y + b.Height < y1 - gap) continue;
			if (IsPart(other.Index, source.TextParts)) continue;
			// Do not turn the enclosing drawing frame or background image into a warning on every edit.
			if (other.Kind != PdfContentKind.Text && TextBoundsInsideClip(source.Bounds, b) &&
				x1 >= b.X + gap && y1 >= b.Y + gap && x2 <= b.X + b.Width - gap && y2 <= b.Y + b.Height - gap) continue;
			foreach (var ink in geometry.CharacterBounds)
			{
				if (--remaining < 0) return warning | PdfTextLayoutWarning.NearbyContent;
				if (ink.Width <= 0 || ink.Height <= 0 || TextBoundsInsideClip(ink, source.Bounds) ||
					ink.X + ink.Width < b.X - gap || ink.Y + ink.Height < b.Y - gap ||
					ink.X > b.X + b.Width + gap || ink.Y > b.Y + b.Height + gap) continue;
				return warning | PdfTextLayoutWarning.NearbyContent;
			}
		}
		return warning;

		void CheckLine(PdfPoint start, PdfPoint end)
		{
			double length = placement == null ? double.Hypot(end.X - start.X, end.Y - start.Y)
				: Math.Abs(Along(placement, end) - Along(placement, start));
			if (length > source.TextBlockWidth + .01) warning |= PdfTextLayoutWarning.ExceedsWidth;
		}

		static bool IsPart(int index, IReadOnlyList<PdfContentObject> parts)
		{
			for (int j = 0; j < parts.Count; j++)
				if (parts[j].Index == index) return true;
			return false;
		}
	}
}
