using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Globalization;
using PdfViewer.Annotations;

namespace PdfViewer.Services.Annotations;

public static class FormattedTextOutlineProvider
{
	public static string InstalledName(string name)
	{
		try
		{
			using FontFamily fontFamily = new FontFamily(name);
			return fontFamily.Name;
		}
		catch
		{
			return name;
		}
	}

	public static string[] InstalledFonts()
	{
		using InstalledFontCollection installedFontCollection = new InstalledFontCollection();
		return installedFontCollection.Families.Select((FontFamily f) => f.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy((string n) => n, StringComparer.CurrentCultureIgnoreCase)
			.ToArray();
	}

	public const double TextInset = 2.0;
	public readonly record struct LinePlacement(int Start, double Left, double Baseline, double Advance);

	// Lines refer to the original UTF-16 offsets. Soft breaks never enter /Contents,
	// RichEdit ranges, clipboard text or undo history.
	private static List<(int Start, string Text)> LayoutLines(AnnotSpec spec, Graphics graphics, StringFormat format, List<TextFormatRun> runs)
	{
		var result = new List<(int, string)>();
		string source = spec.Text!;
		double available = spec.WrapWidth - 2 * TextInset;
		int runIndex = 0;
		var advances = new Dictionary<(string, double, string), double>();
		var fonts = new Dictionary<(string, double), Font>();
		double Advance(int position, string element)
		{
			while (position >= runs[runIndex].Start + runs[runIndex].Length) runIndex++;
			var run = runs[runIndex];
			string face = run.FontFamily;
			double size = run.FontSize;
			var key = (face, size, element);
			if (advances.TryGetValue(key, out double width)) return width;
			if (!fonts.TryGetValue((face, size), out var font))
				fonts[(face, size)] = font = new Font(face, (float)size, FontStyle.Regular, GraphicsUnit.Pixel);
			return advances[key] = graphics.MeasureString(element, font, int.MaxValue, format).Width;
		}

		try
		{
			int start = 0, offset = 0, next = 0;
			var imported = spec.ImportedLayout?.Matches(spec) == true ? spec.ImportedLayout.Starts : null;
			if (spec.TextJustified && spec.WrapText && imported == null)
				return TextJustification.Wrap(source, available, Advance);
			double used = 0;
			while (offset < source.Length)
			{
				if (source[offset] == '\n')
				{
					result.Add((start, source[start..offset]));
					start = ++offset;
					used = 0;
					continue;
				}
				if (!spec.WrapText) { offset++; continue; }
				if (imported != null)
				{
					if (next < imported.Length && offset == imported[next])
					{
						result.Add((start, source[start..offset]));
						start = offset;
						next++;
					}
					offset++;
					continue;
				}
				int length = StringInfo.GetNextTextElementLength(source.AsSpan(offset));
				double advance = Advance(offset, source.Substring(offset, length));
				if (offset > start && used + advance > available + .01)
				{
					result.Add((start, source[start..offset]));
					start = offset;
					used = 0;
				}
				used += advance;
				offset += length;
			}
			result.Add((start, source[start..]));
			return result;
		}
		finally
		{
			foreach (var font in fonts.Values) font.Dispose();
		}
	}

	public static TextOutline? Get(AnnotSpec spec) => Get(spec, null);

	public static TextOutline? Get(AnnotSpec spec, List<LinePlacement>? linePlacements) =>
		GetResolved(spec, AnnotationTypeface.Resolve(spec), linePlacements);

	public static TextOutline? SubstitutedPreview(AnnotSpec spec)
	{
		var runs = AnnotationTypeface.Resolve(spec, out bool substituted);
		return substituted ? GetResolved(spec, runs, null) : null;
	}

	private static TextOutline? GetResolved(AnnotSpec spec, List<TextFormatRun> runs, List<LinePlacement>? linePlacements)
	{
		if (string.IsNullOrWhiteSpace(spec.Text))
		{
			return null;
		}
		using Bitmap image = new Bitmap(1, 1);
		using Graphics graphics = Graphics.FromImage(image);
		using StringFormat stringFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
		stringFormat.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
		var list = new List<List<(double Size, double Width, TextOutline Outline, bool Gap)>>();
		var lines = LayoutLines(spec, graphics, stringFormat, runs);
		int runIndex = 0;
		for (int line = 0; line < lines.Count; line++)
		{
			var (index, text) = lines[line];
			bool justify = spec.TextJustified && spec.WrapText && TextJustification.ExpandLine(lines, line);
			if (justify)
			{
				// Preserve source offsets for rich runs. Outer whitespace must not
				// become an expansion opportunity or push a single glyph to the edge.
				var trimmed = text.Trim();
				if (trimmed.Length > 0 && trimmed.Length != text.Length &&
					StringInfo.GetNextTextElementLength(trimmed.AsSpan()) < trimmed.Length)
				{
					index += text.Length - text.TrimStart().Length;
					text = trimmed;
				}
			}
			int[] gaps = justify ? TextJustification.Gaps(text) : [];
			int nextGap = 0;
			var list2 = new List<(double, double, TextOutline, bool)>();
			int offset = 0;
			while (offset < text.Length)
			{
				int position = index + offset;
				while (position >= runs[runIndex].Start + runs[runIndex].Length) runIndex++;
				var run = runs[runIndex];
				string text2 = run.FontFamily;
				double num = run.FontSize;
				int count = Math.Min(text.Length - offset, run.Start + run.Length - position);
				if (nextGap < gaps.Length) count = Math.Min(count, gaps[nextGap] - offset);
				string text3 = text.Substring(offset, count);
				var outline = TextOutlineProvider.Get(text3, text2, (float)num);
				if ((spec.HasCallout || spec.WrapText) && outline == null && !string.IsNullOrWhiteSpace(text3))
				{
					// RichEdit can report a fallback face that GDI+ cannot outline.
					foreach (string fallback in new[] { spec.FontFamily, TextOutlineProvider.DefaultFontFamily, FontFamily.GenericSansSerif.Name })
					{
						if (string.Equals(fallback, text2, StringComparison.OrdinalIgnoreCase))
							continue;
						outline = TextOutlineProvider.Get(text3, fallback, (float)num);
						if (outline != null)
						{
							text2 = fallback;
							break;
						}
					}
				}
				using Font font = new Font(text2, (float)num, FontStyle.Regular, GraphicsUnit.Pixel);
				double item = graphics.MeasureString(text3, font, int.MaxValue, stringFormat).Width;
				offset += text3.Length;
				bool gap = nextGap < gaps.Length && offset == gaps[nextGap];
				if (gap) nextGap++;
				list2.Add((num, item, outline, gap));
			}
			list.Add(list2);
		}
		double num3 = spec.WrapText ? spec.WrapWidth - 2 * TextInset :
			Math.Max(1, list.Max(line => line.Sum(p => p.Width)));
		double y = TextInset;
		double inkTop = double.PositiveInfinity;
		double inkBottom = double.NegativeInfinity;
		double firstInkLine = 0.0, endOfLastInkLine = 0.0;
		TextOutline textOutline = new TextOutline
		{
			MinX = 0.0,
			MinY = 0.0,
			MaxX = num3 + 2 * TextInset
		};
		int lineIndex = 0;
		foreach (var item2 in list)
		{
			double num4 = item2.Sum(p => p.Width);
			int gaps = item2.Count(p => p.Gap);
			double extra = gaps > 0 ? Math.Max(0, num3 - num4) / gaps : 0;
			double ascent = item2.Select(p => p.Outline?.Ascent ?? p.Size).DefaultIfEmpty(spec.FontSize).Max();
			double num5 = item2.Select(p => p.Size).DefaultIfEmpty(spec.FontSize).Max() *
				(spec.WrapText ? spec.WrapLineScale : 1.4);
			double x = TextInset + ((spec.TextAlignment == 1) ? ((num3 - num4) / 2.0) : ((spec.TextAlignment == 2) ? (num3 - num4) : 0.0));
			linePlacements?.Add(new LinePlacement(lines[lineIndex].Start, x, y + ascent, num5));
			foreach (var part in item2)
			{
				if (part.Outline != null)
				{
					double runTop = y + ascent - part.Outline.Ascent;
					if (double.IsPositiveInfinity(inkTop))
						firstInkLine = y;
					inkTop = Math.Min(inkTop, runTop + part.Outline.MinY);
					inkBottom = Math.Max(inkBottom, runTop + part.Outline.MaxY);
					endOfLastInkLine = y + num5;
					foreach (List<PdfPoint> poly in part.Outline.Polys)
					{
						textOutline.Polys.Add(poly.Select((PdfPoint p) => new PdfPoint(p.X + x, p.Y + runTop)).ToList());
					}
				}
				x += part.Width + (part.Gap ? extra : 0);
			}
			y += num5;
			lineIndex++;
		}
		// Match the bottom margin to the visible top margin. Count deliberately
		// empty paragraphs at either end as text rather than extra padding.
		double trailingLines = y - endOfLastInkLine;
		double topMargin = Math.Max(2.0, inkTop - firstInkLine + 2.0);
		textOutline.MaxY = double.IsFinite(inkBottom) ? inkBottom + topMargin + trailingLines : y + 2.0;
		if (spec.WrapText && double.IsFinite(inkBottom))
			textOutline.MaxY = inkBottom + TextInset + trailingLines;
		return textOutline;
	}
}
