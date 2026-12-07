using System;

namespace PdfViewer.Annotations;

public static class CadDrawingMath
{
	public const double PointsPerMillimetre = 2.834645669291339;

	public const double DefaultSpacingMillimetres = 10.0;

	public static double NormalizeSpacingMillimetres(double value)
	{
		if (!double.IsFinite(value))
		{
			return 10.0;
		}
		return Math.Clamp(value, 0.1, 1000.0);
	}

	public static PdfPoint Orthogonal(PdfPoint anchor, PdfPoint point)
	{
		if (!(Math.Abs(point.X - anchor.X) >= Math.Abs(point.Y - anchor.Y)))
		{
			return new PdfPoint(anchor.X, point.Y);
		}
		return new PdfPoint(point.X, anchor.Y);
	}

	public static PdfPoint Constrain(PdfPoint anchor, PdfPoint point, bool shift45, bool orthogonal)
	{
		if (!shift45)
		{
			if (!orthogonal)
			{
				return point;
			}
			return Orthogonal(anchor, point);
		}
		return DrawingConstraints.Angle45(anchor, point);
	}

	public static bool OnConstraint(PdfPoint anchor, PdfPoint candidate, bool shift45, bool orthogonal, double epsilon = 0.01)
	{
		PdfPoint pdfPoint = Constrain(anchor, candidate, shift45, orthogonal);
		if (Math.Abs(pdfPoint.X - candidate.X) <= epsilon)
		{
			return Math.Abs(pdfPoint.Y - candidate.Y) <= epsilon;
		}
		return false;
	}

	public static PdfPoint SnapGrid(PdfPoint point, double spacingPoints)
	{
		if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(spacingPoints) || spacingPoints <= 0.0)
		{
			return point;
		}
		return new PdfPoint(Math.Round(point.X / spacingPoints, MidpointRounding.AwayFromZero) * spacingPoints, Math.Round(point.Y / spacingPoints, MidpointRounding.AwayFromZero) * spacingPoints);
	}

	public static double DisplaySpacing(double snapSpacingPoints, double screenDipsPerPoint, double visibleWidthPoints, double visibleHeightPoints, int maxLines = 256)
	{
		if (!double.IsFinite(snapSpacingPoints) || snapSpacingPoints <= 0.0 || !double.IsFinite(screenDipsPerPoint) || screenDipsPerPoint <= 0.0)
		{
			return double.NaN;
		}
		double num = Math.Max(1.0, Math.Max(12.0 / (snapSpacingPoints * screenDipsPerPoint), (Math.Max(0.0, visibleWidthPoints) + Math.Max(0.0, visibleHeightPoints)) / (snapSpacingPoints * (double)Math.Max(4, maxLines - 2))));
		double num2 = Math.Pow(10.0, Math.Floor(Math.Log10(num)));
		double num3 = num / num2;
		double num4 = ((num3 <= 1.0) ? 1 : ((num3 <= 2.0) ? 2 : ((num3 <= 5.0) ? 5 : 10)));
		return snapSpacingPoints * num2 * num4;
	}
}
