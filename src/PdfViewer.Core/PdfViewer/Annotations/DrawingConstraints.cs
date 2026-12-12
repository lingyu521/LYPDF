using System;

namespace PdfViewer.Annotations;

public static class DrawingConstraints
{
	public static PdfPoint Square(PdfPoint from, PdfPoint to)
	{
		double num = to.X - from.X;
		double num2 = to.Y - from.Y;
		double num3 = Math.Max(Math.Abs(num), Math.Abs(num2));
		return new PdfPoint(from.X + ((num < 0.0) ? (0.0 - num3) : num3), from.Y + ((num2 < 0.0) ? (0.0 - num3) : num3));
	}

	public static bool VisibleDrag(PdfPoint from, PdfPoint to, double pixelsPerPoint, bool area)
	{
		double num = Math.Abs(to.X - from.X) * pixelsPerPoint;
		double num2 = Math.Abs(to.Y - from.Y) * pixelsPerPoint;
		if (double.IsFinite(num) && double.IsFinite(num2) && pixelsPerPoint > 0.0)
		{
			if (!area)
			{
				return Math.Sqrt(num * num + num2 * num2) >= 3.999999;
			}
			if (num >= 3.999999)
			{
				return num2 >= 3.999999;
			}
			return false;
		}
		return false;
	}

	public static (PdfPoint From, PdfPoint To) ResolveSnappedDrag(PdfPoint rawFrom, PdfPoint rawTo, PdfPoint snappedFrom, PdfPoint snappedTo, double pixelsPerPoint, bool area)
	{
		if (!VisibleDrag(rawFrom, rawTo, pixelsPerPoint, area))
		{
			return (From: snappedFrom, To: snappedFrom);
		}
		if (VisibleDrag(snappedFrom, snappedTo, pixelsPerPoint, area))
		{
			return (From: snappedFrom, To: snappedTo);
		}
		if (VisibleDrag(snappedFrom, rawTo, pixelsPerPoint, area))
		{
			return (From: snappedFrom, To: rawTo);
		}
		if (VisibleDrag(rawFrom, snappedTo, pixelsPerPoint, area))
		{
			return (From: rawFrom, To: snappedTo);
		}
		return (From: rawFrom, To: rawTo);
	}

	public static PdfPoint Angle45(PdfPoint origin, PdfPoint point)
	{
		double num = point.X - origin.X;
		double num2 = point.Y - origin.Y;
		double num3 = Math.Round(Math.Atan2(num2, num) / (Math.PI / 4.0)) * Math.PI / 4.0;
		double num4 = Math.Cos(num3);
		double num5 = Math.Sin(num3);
		double num6 = num * num4 + num2 * num5;
		return new PdfPoint(origin.X + num4 * num6, origin.Y + num5 * num6);
	}
}
