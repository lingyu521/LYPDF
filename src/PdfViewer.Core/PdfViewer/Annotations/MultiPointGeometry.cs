using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class MultiPointGeometry
{
	public static bool CanFinish(IReadOnlyList<PdfPoint> points, bool polygon)
	{
		if (points.Count < (polygon ? 3 : 2) || points.Any((PdfPoint p) => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
		{
			return false;
		}
		if (!polygon)
		{
			return points.Skip(1).Any((PdfPoint p) => !p.Equals(points[0]));
		}
		PdfPoint pdfPoint = points[0];
		double num = 0.0;
		for (int num2 = 1; num2 < points.Count - 1; num2++)
		{
			num += (points[num2].X - pdfPoint.X) * (points[num2 + 1].Y - pdfPoint.Y) - (points[num2].Y - pdfPoint.Y) * (points[num2 + 1].X - pdfPoint.X);
		}
		return Math.Abs(num) > 1E-10;
	}
}
