using System;
using System.Collections.Generic;

namespace PdfViewer;

public static class ContentEraseRegion
{
	public static List<PdfPoint> Prepare(IEnumerable<PdfPoint> input)
	{
		List<PdfPoint> list = new List<PdfPoint>();
		foreach (PdfPoint item in input)
		{
			if (!double.IsFinite(item.X) || !double.IsFinite(item.Y) || Math.Abs(item.X) > 10000000.0 || Math.Abs(item.Y) > 10000000.0)
			{
				throw new FormatException("擦除范围坐标无效。");
			}
			if (list.Count == 0 || !list[^1].Equals(item))
				list.Add(item);
			if (list.Count > 2048)
			{
				throw new FormatException("擦除多边形顶点过多。");
			}
		}
		if (list.Count > 1)
		{
			PdfPoint pdfPoint = list[0];
			if (pdfPoint.Equals(list[list.Count - 1]))
			{
				list.RemoveAt(list.Count - 1);
			}
		}
		if (list.Count < 3)
		{
			throw new FormatException("擦除范围至少需要三个不同顶点。");
		}
		for (int i = 0; i < list.Count; i++)
		{
			for (int j = i + 1; j < list.Count; j++)
			{
				if (j != i + 1 && (i != 0 || j != list.Count - 1) && Intersects(list[i], list[(i + 1) % list.Count], list[j], list[(j + 1) % list.Count]))
				{
					throw new FormatException("擦除多边形不能自交或重叠。");
				}
			}
		}
		double num = 0.0;
		for (int k = 0; k < list.Count; k++)
		{
			num += list[k].X * list[(k + 1) % list.Count].Y - list[k].Y * list[(k + 1) % list.Count].X;
		}
		if (Math.Abs(num) < 1E-06)
		{
			throw new FormatException("擦除范围没有有效面积。");
		}
		return list;
		static double Cross(PdfPoint a, PdfPoint b, PdfPoint c)
		{
			return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
		}
		static bool Intersects(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d)
		{
			if (!On(a, b, c) && !On(a, b, d) && !On(c, d, a) && !On(c, d, b))
			{
				if (Math.Sign(Cross(a, b, c)) != Math.Sign(Cross(a, b, d)))
				{
					return Math.Sign(Cross(c, d, a)) != Math.Sign(Cross(c, d, b));
				}
				return false;
			}
			return true;
		}
		static bool On(PdfPoint a, PdfPoint b, PdfPoint p)
		{
			if (Math.Abs(Cross(a, b, p)) < 1E-08 && p.X >= Math.Min(a.X, b.X) - 1E-08 && p.X <= Math.Max(a.X, b.X) + 1E-08 && p.Y >= Math.Min(a.Y, b.Y) - 1E-08)
			{
				return p.Y <= Math.Max(a.Y, b.Y) + 1E-08;
			}
			return false;
		}
	}

	public static List<PdfPoint> Rectangle(PdfPoint a, PdfPoint b)
	{
		return new List<PdfPoint>
		{
			new PdfPoint(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)),
			new PdfPoint(Math.Max(a.X, b.X), Math.Min(a.Y, b.Y)),
			new PdfPoint(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)),
			new PdfPoint(Math.Min(a.X, b.X), Math.Max(a.Y, b.Y))
		};
	}
}
