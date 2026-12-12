using System;
using System.Collections.Generic;

namespace PdfViewer.Annotations;

public static class PolygonFillGeometry
{
	public static void ClipBgra(byte[] pixels, int width, int height, IReadOnlyList<PdfPoint> points, double left, double top, double pageWidth, double pageHeight)
	{
		if (width <= 0 || height <= 0 || pageWidth <= 0.0 || pageHeight <= 0.0)
		{
			return;
		}
		bool[] array = new bool[width];
		for (int i = 0; i < height; i++)
		{
			MaskRow(points, left, top + ((double)i + 0.5) * pageHeight / (double)height, (double)width / pageWidth, array);
			for (int j = 0; j < width; j++)
			{
				if (!array[j])
				{
					Array.Clear(pixels, (i * width + j) * 4, 4);
				}
			}
		}
	}

	public static void MaskRow(IReadOnlyList<PdfPoint> points, double originX, double y, double pixelsPerPoint, bool[] row)
	{
		Array.Clear(row);
		if (points.Count < 3)
		{
			return;
		}
		List<double> list = new List<double>();
		int num = 0;
		int index = points.Count - 1;
		while (num < points.Count)
		{
			PdfPoint pdfPoint = points[index];
			PdfPoint pdfPoint2 = points[num];
			if (pdfPoint.Y > y != pdfPoint2.Y > y)
			{
				list.Add(pdfPoint.X + (y - pdfPoint.Y) * (pdfPoint2.X - pdfPoint.X) / (pdfPoint2.Y - pdfPoint.Y));
			}
			index = num++;
		}
		list.Sort();
		for (int i = 0; i + 1 < list.Count; i += 2)
		{
			int num2 = (int)Math.Clamp(Math.Ceiling((list[i] - originX) * pixelsPerPoint - 0.5), 0.0, row.Length);
			int num3 = (int)Math.Clamp(Math.Ceiling((list[i + 1] - originX) * pixelsPerPoint - 0.5), 0.0, row.Length);
			Array.Fill(row, value: true, num2, Math.Max(0, num3 - num2));
		}
	}
}
