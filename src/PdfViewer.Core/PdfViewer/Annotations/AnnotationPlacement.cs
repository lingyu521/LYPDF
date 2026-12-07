using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class AnnotationPlacement
{
	public static PdfPoint Rotate(PdfPoint point, PdfPoint origin, double angle)
	{
		double num = angle * Math.PI / 180.0;
		double num2 = Math.Cos(num);
		double num3 = Math.Sin(num);
		double num4 = point.X - origin.X;
		double num5 = point.Y - origin.Y;
		return new PdfPoint(origin.X + num4 * num2 - num5 * num3, origin.Y + num4 * num3 + num5 * num2);
	}

	public static double HighlightOpacity(double opacity)
	{
		if (!double.IsFinite(opacity) || !(opacity > 0.0) || !(opacity < 0.9))
		{
			return 0.35;
		}
		return Math.Clamp(opacity, 0.2, 0.6);
	}

	public static void OrientStamp(AnnotSpec spec, double angle)
	{
		if (spec.Pts.Count < 2 || Math.Abs(angle % 360.0) < 0.001)
		{
			return;
		}
		PdfPoint origin = spec.Pts[0];
		PdfRect stampBox = spec.StampBox;
		PdfPoint[] source = new PdfPoint[4]
		{
			new PdfPoint(stampBox.X, stampBox.Y),
			new PdfPoint(stampBox.X + stampBox.Width, stampBox.Y),
			new PdfPoint(stampBox.X + stampBox.Width, stampBox.Y + stampBox.Height),
			new PdfPoint(stampBox.X, stampBox.Y + stampBox.Height)
		}.Select((PdfPoint p) => Rotate(p, origin, angle)).ToArray();
		double num = source.Min((PdfPoint p) => p.X);
		double num2 = source.Min((PdfPoint p) => p.Y);
		double num3 = source.Max((PdfPoint p) => p.X) - num;
		double num4 = source.Max((PdfPoint p) => p.Y) - num2;
		spec.Pts = new List<PdfPoint>
		{
			new PdfPoint(num, num2),
			new PdfPoint(num + num3, num2 + num4)
		};
		spec.StampBox = new PdfRect(num, num2, num3, num4);
		if (spec.StampOutline == null)
		{
			return;
		}
		spec.StampOutline = spec.StampOutline.Select((List<PdfPoint> poly) => poly.Select((PdfPoint p) => Rotate(p, origin, angle)).ToList()).ToList();
	}
}
