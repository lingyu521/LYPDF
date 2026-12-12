using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class FreehandGeometry
{
	public static List<PdfPoint> Smooth(IReadOnlyList<PdfPoint> input, double tolerance)
	{
		List<PdfPoint> list = new List<PdfPoint>();
		foreach (PdfPoint item in input)
		{
			if (!double.IsFinite(item.X) || !double.IsFinite(item.Y))
			{
				continue;
			}
			if (list.Count != 0)
			{
				List<PdfPoint> list2 = list;
				if (!(Distance(list2[list2.Count - 1], item) > 1E-08))
				{
					continue;
				}
			}
			list.Add(item);
		}
		if (list.Count < 3)
		{
			return list;
		}
		for (int i = 0; i < 2; i++)
		{
			list = SmoothPass(list, Math.Max(0.0, tolerance));
		}
		return list;
	}

	private static List<PdfPoint> SmoothPass(IReadOnlyList<PdfPoint> points, double tolerance)
	{
		if (points.Count < 3)
		{
			return points.ToList();
		}
		List<PdfPoint> list = new List<PdfPoint> { points[0] };
		for (int i = 1; i < points.Count - 1; i++)
		{
			PdfPoint a = points[i - 1];
			PdfPoint pdfPoint = points[i];
			PdfPoint b = points[i + 1];
			double num = Distance(a, pdfPoint);
			double num2 = Distance(pdfPoint, b);
			if (((pdfPoint.X - a.X) * (b.X - pdfPoint.X) + (pdfPoint.Y - a.Y) * (b.Y - pdfPoint.Y)) / (num * num2) < 0.26 && Math.Min(num, num2) > tolerance * 8.0)
			{
				list.Add(pdfPoint);
				continue;
			}
			PdfPoint pdfPoint2 = new PdfPoint(0.25 * a.X + 0.75 * pdfPoint.X, 0.25 * a.Y + 0.75 * pdfPoint.Y);
			PdfPoint pdfPoint3 = new PdfPoint(0.75 * pdfPoint.X + 0.25 * b.X, 0.75 * pdfPoint.Y + 0.25 * b.Y);
			if (Distance(list[list.Count - 1], pdfPoint2) > tolerance)
			{
				list.Add(pdfPoint2);
			}
			if (Distance(list[list.Count - 1], pdfPoint3) > tolerance)
			{
				list.Add(pdfPoint3);
			}
		}
		list.Add(points[points.Count - 1]);
		return list;
	}

	private static double Distance(PdfPoint a, PdfPoint b)
	{
		return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
	}
}
