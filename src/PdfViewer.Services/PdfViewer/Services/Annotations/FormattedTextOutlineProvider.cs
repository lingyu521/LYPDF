using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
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

	public static TextOutline? Get(AnnotSpec spec) => Get(spec, null);

	public static TextOutline? Get(AnnotSpec spec, List<LinePlacement>? linePlacements)
	{
		if (string.IsNullOrWhiteSpace(spec.Text))
		{
			return null;
		}
		using Bitmap image = new Bitmap(1, 1);
		using Graphics graphics = Graphics.FromImage(image);
		using StringFormat stringFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
		stringFormat.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
		List<List<(string, string, double, double, TextOutline)>> list = new List<List<(string, string, double, double, TextOutline)>>();
		int index = 0;
		string[] array = spec.Text.Split('\n');
		foreach (string text in array)
		{
			List<(string, string, double, double, TextOutline)> list2 = new List<(string, string, double, double, TextOutline)>();
			int offset = 0;
			while (offset < text.Length)
			{
				TextFormatRun textFormatRun = spec.TextRuns?.FirstOrDefault((TextFormatRun r) => index + offset >= r.Start && index + offset < r.Start + r.Length);
				string text2 = textFormatRun?.FontFamily ?? spec.FontFamily;
				double num = Math.Clamp(textFormatRun?.FontSize ?? spec.FontSize, 4.0, 288.0);
				int num2 = ((textFormatRun == null) ? (text.Length - offset) : Math.Min(text.Length - offset, textFormatRun.Start + textFormatRun.Length - index - offset));
				if (textFormatRun == null && spec.TextRuns != null)
				{
					num2 = Math.Min(num2, (from r in spec.TextRuns
						where r.Start > index + offset
						select r.Start - index - offset).DefaultIfEmpty(num2).Min());
				}
				string text3 = text.Substring(offset, Math.Max(1, num2));
				var outline = TextOutlineProvider.Get(text3, text2, (float)num);
				if (spec.HasCallout && outline == null && !string.IsNullOrWhiteSpace(text3))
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
				list2.Add((text3, text2, num, item, outline));
				offset += text3.Length;
			}
			list.Add(list2);
			index += text.Length + 1;
		}
		double num3 = Math.Max(1.0, list.Max((List<(string Text, string Font, double Size, double Width, TextOutline Outline)> l) => l.Sum(((string Text, string Font, double Size, double Width, TextOutline Outline) p) => p.Width)));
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
		int paragraphStart = 0;
		foreach (List<(string, string, double, double, TextOutline)> item2 in list)
		{
			double num4 = item2.Sum(((string Text, string Font, double Size, double Width, TextOutline Outline) p) => p.Width);
			double ascent = item2.Select(((string Text, string Font, double Size, double Width, TextOutline Outline) p) => p.Outline?.Ascent ?? p.Size).DefaultIfEmpty(spec.FontSize).Max();
			double num5 = item2.Select(((string Text, string Font, double Size, double Width, TextOutline Outline) p) => p.Size * 1.4).DefaultIfEmpty(spec.FontSize * 1.4).Max();
			double x = TextInset + ((spec.TextAlignment == 1) ? ((num3 - num4) / 2.0) : ((spec.TextAlignment == 2) ? (num3 - num4) : 0.0));
			linePlacements?.Add(new LinePlacement(paragraphStart, x, y + ascent, num5));
			foreach (var part in item2)
			{
				if (part.Item5 != null)
				{
					double runTop = y + ascent - part.Item5.Ascent;
					if (double.IsPositiveInfinity(inkTop))
						firstInkLine = y;
					inkTop = Math.Min(inkTop, runTop + part.Item5.MinY);
					inkBottom = Math.Max(inkBottom, runTop + part.Item5.MaxY);
					endOfLastInkLine = y + num5;
					foreach (List<PdfPoint> poly in part.Item5.Polys)
					{
						textOutline.Polys.Add(poly.Select((PdfPoint p) => new PdfPoint(p.X + x, p.Y + runTop)).ToList());
					}
				}
				x += part.Item4;
				paragraphStart += part.Item1.Length;
			}
			y += num5;
			paragraphStart++;
		}
		// Match the bottom margin to the visible top margin. Count deliberately
		// empty paragraphs at either end as text rather than extra padding.
		double trailingLines = y - endOfLastInkLine;
		double topMargin = Math.Max(2.0, inkTop - firstInkLine + 2.0);
		textOutline.MaxY = double.IsFinite(inkBottom) ? inkBottom + topMargin + trailingLines : y + 2.0;
		return textOutline;
	}
}
