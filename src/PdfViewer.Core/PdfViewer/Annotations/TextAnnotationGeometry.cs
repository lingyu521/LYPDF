using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class TextAnnotationGeometry
{
	public static double ContentWidth(AnnotSpec spec) =>
		spec.TextContentWidth ?? spec.TextBoxWidth ??
		(spec.Pts.Count >= 2 ? Math.Abs(spec.Pts[1].X - spec.Pts[0].X) : 0.0);

	public static double ContentHeight(AnnotSpec spec)
	{
		if (spec.TextContentHeight.HasValue)
			return spec.TextContentHeight.Value;

		// Earlier annotations recorded the effective frame only. Reproduce the
		// original line-box offset until the user explicitly edits the text.
		double num = 4.0;
		int start = 0;
		string[] array = (spec.Text ?? "").Split('\n');
		foreach (string text in array)
		{
			double num2 = ((text.Length == 0) ? spec.FontSize : 0.0);
			int num3 = start + text.Length;
			int offset;
			int num4;
			for (offset = 0; offset < text.Length; offset += Math.Max(1, num4))
			{
				TextFormatRun textFormatRun = spec.TextRuns?.FirstOrDefault((TextFormatRun value) => start + offset >= value.Start && start + offset < value.Start + value.Length);
				num2 = Math.Max(num2, Math.Clamp(textFormatRun?.FontSize ?? spec.FontSize, 4.0, 288.0));
				num4 = ((textFormatRun == null) ? (text.Length - offset) : Math.Min(text.Length - offset, textFormatRun.Start + textFormatRun.Length - start - offset));
				if (textFormatRun == null && spec.TextRuns != null)
				{
					num4 = Math.Min(num4, (from value in spec.TextRuns
						where value.Start > start + offset
						select value.Start - start - offset).DefaultIfEmpty(num4).Min());
				}
			}
			num += Math.Clamp((num2 > 0.0 && double.IsFinite(num2)) ? num2 : spec.FontSize, 4.0, 288.0) * 1.4;
			start = num3 + 1;
		}
		return num;
	}

	public static double VerticalOffset(AnnotSpec spec)
	{
		return Math.Max(0.0, FrameHeight(spec) - ContentHeight(spec)) * (Math.Clamp(spec.TextVerticalAlignment, 0, 2) / 2.0);
	}

	public static double HorizontalOffset(AnnotSpec spec) =>
		spec.TextContentWidth.HasValue
			? Math.Max(0.0, FrameWidth(spec) - ContentWidth(spec)) * (Math.Clamp(spec.TextAlignment, 0, 2) / 2.0)
			: 0.0;

	public static double FrameWidth(AnnotSpec spec) =>
		Math.Max(spec.TextBoxMinWidth, spec.TextBoxWidth ?? ContentWidth(spec));

	public static double FrameHeight(AnnotSpec spec)
	{
		double height = spec.TextBoxHeight > 0.0
			? spec.TextBoxHeight
			: spec.TextContentHeight ?? (spec.Pts.Count >= 2 ? Math.Abs(spec.Pts[1].Y - spec.Pts[0].Y) : ContentHeight(spec));
		return Math.Max(spec.TextBoxMinHeight, height);
	}

	public static PdfPoint GlyphOrigin(AnnotSpec spec)
	{
		PdfPoint origin = spec.Pts[0];
		return AnnotationPlacement.Rotate(new PdfPoint(origin.X + HorizontalOffset(spec), origin.Y + VerticalOffset(spec)), origin, spec.Rotation);
	}

	public static void PlaceFrameAtGlyphOrigin(AnnotSpec spec, PdfPoint glyphOrigin)
	{
		PdfPoint origin = AnnotationPlacement.Rotate(
			new PdfPoint(glyphOrigin.X - HorizontalOffset(spec), glyphOrigin.Y - VerticalOffset(spec)), glyphOrigin, spec.Rotation);
		PlaceFrameAtOrigin(spec, origin);
	}

	public static void PlaceFrameAtOrigin(AnnotSpec spec, PdfPoint origin)
	{
		PdfPoint opposite = AnnotationPlacement.Rotate(origin.Offset(FrameWidth(spec), FrameHeight(spec)), origin, spec.Rotation);
		if (spec.Pts.Count == 0)
			spec.Pts.Add(origin);
		else
			spec.Pts[0] = origin;
		if (spec.Pts.Count == 1)
			spec.Pts.Add(opposite);
		else
			spec.Pts[1] = opposite;
	}

	public static List<PdfPoint> Frame(AnnotSpec spec)
	{
		PdfPoint o = spec.Pts[0];
		double num = FrameWidth(spec);
		double num2 = FrameHeight(spec);
		return new PdfPoint[4]
		{
			o,
			new PdfPoint(o.X + num, o.Y),
			new PdfPoint(o.X + num, o.Y + num2),
			new PdfPoint(o.X, o.Y + num2)
		}.Select((PdfPoint p) => AnnotationPlacement.Rotate(p, o, spec.Rotation)).ToList();
	}
}
