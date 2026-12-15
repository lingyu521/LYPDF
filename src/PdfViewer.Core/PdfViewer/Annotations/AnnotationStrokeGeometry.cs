using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace PdfViewer.Annotations;

public static class AnnotationStrokeGeometry
{
	public static List<PdfPoint> Wave(IReadOnlyList<PdfPoint> points, bool closed, double thickness, double startStraight = 0.0, double endStraight = 0.0)
	{
		List<PdfPoint> list = new List<PdfPoint>();
		if (points.Count < 2)
		{
			return points.ToList();
		}
		int num = (closed ? points.Count : (points.Count - 1));
		double num2 = Math.Max(2.0, thickness * 1.5);
		bool flag = closed && points.Count > 8;
		double num3 = (flag ? Enumerable.Range(0, points.Count).Sum((int i) => Math.Sqrt(Math.Pow(points[(i + 1) % points.Count].X - points[i].X, 2.0) + Math.Pow(points[(i + 1) % points.Count].Y - points[i].Y, 2.0))) : 0.0);
		double num4 = 0.0;
		int num5 = Math.Max(1, (int)Math.Round(num3 / 12.0));
		for (int num6 = 0; num6 < num; num6++)
		{
			PdfPoint pdfPoint = points[num6];
			PdfPoint pdfPoint2 = points[(num6 + 1) % points.Count];
			double num7 = pdfPoint2.X - pdfPoint.X;
			double num8 = pdfPoint2.Y - pdfPoint.Y;
			double num9 = Math.Sqrt(num7 * num7 + num8 * num8);
			if (num9 < 1E-06)
			{
				continue;
			}
			int num10 = Math.Max(1, (int)Math.Round(num9 / 12.0));
			double num11 = ((!closed && num6 == 0) ? Math.Min(num9 * 0.3, Math.Max(0.0, startStraight)) : 0.0);
			double num12 = ((!closed && num6 == num - 1) ? Math.Min(num9 * 0.3, Math.Max(0.0, endStraight)) : 0.0);
			double num13 = num9 - num11 - num12;
			if (num11 + num12 > 0.0)
			{
				num10 = Math.Max(1, (int)Math.Round(num13 / 12.0));
			}
			int num14 = Math.Min(16000, Math.Max(8, num10 * 12));
			for (int num15 = ((num6 != 0) ? 1 : 0); num15 <= num14; num15++)
			{
				double num16 = (double)num15 / (double)num14;
				double num17 = ((num15 == num14) ? 0.0 : (num2 * Math.Sin(Math.PI * 2.0 * (double)num10 * num16)));
				if (num11 + num12 > 0.0)
				{
					double num18 = num16 * num9 - num11;
					double val = Math.Min(1.0, Math.Min(num18, num13 - num18) / 3.0);
					num17 = ((num18 <= 0.0 || num18 >= num13) ? 0.0 : (num2 * Math.Sin(Math.PI * 2.0 * (double)num10 * num18 / num13) * Math.Pow(Math.Max(0.0, val), 2.0)));
				}
				if (flag)
				{
					num17 = ((num6 == num - 1 && num15 == num14) ? 0.0 : (num2 * Math.Sin(Math.PI * 2.0 * (double)num5 * (num4 + num16 * num9) / num3)));
				}
				list.Add(new PdfPoint(pdfPoint.X + num16 * num7 - num8 / num9 * num17, pdfPoint.Y + num16 * num8 + num7 / num9 * num17));
			}
			num4 += num9;
		}
		return list;
	}

	public static List<PdfPoint> WaveWithEndings(AnnotSpec spec, IReadOnlyList<PdfPoint> points, bool closed)
	{
		return Wave(points, closed, spec.Thickness, (spec.ArrowTail == ArrowStyles.None) ? 0.0 : Math.Max(12.0, spec.Thickness * 5.0), (spec.Arrow == ArrowStyles.None) ? 0.0 : Math.Max(12.0, spec.Thickness * 5.0));
	}

	internal static double ArrowLength(double thickness) => Math.Max(8.0, thickness * 3.5);

	public static List<PdfPoint> Arrow(IReadOnlyList<PdfPoint> points, ArrowStyles style, double thickness,
		double? length = null, bool open = false, double? halfWidth = null)
	{
		if (points.Count < 2 || style == ArrowStyles.None)
		{
			return new List<PdfPoint>();
		}
		if (halfWidth is double w && (!double.IsFinite(w) || Math.Abs(w) is < .001 or > 1000))
			halfWidth = null;
		PdfPoint end = points[points.Count - 1];
		int num = points.Count - 2;
		if ((uint)(style - 4) <= 1u)
		{
			double radius = halfWidth is double r ? Math.Abs(r) : Math.Max(3.0, thickness * 2.0);
			return (from i in Enumerable.Range(0, 48)
				select new PdfPoint(end.X + radius * Math.Cos((double)i * Math.PI / 24.0), end.Y + radius * Math.Sin((double)i * Math.PI / 24.0))).ToList();
		}
		while (num > 0 && points[num].Equals(end))
		{
			num--;
		}
		PdfPoint pdfPoint = points[num];
		double num2 = end.X - pdfPoint.X;
		double num3 = end.Y - pdfPoint.Y;
		double num4 = Math.Sqrt(num2 * num2 + num3 * num3);
		if (num4 < 1E-06)
		{
			return new List<PdfPoint>();
		}
		double num5 = length is double value && double.IsFinite(value) && value > 0 ? value : ArrowLength(thickness);
		double num6 = num2 / num4;
		double num7 = num3 / num4;
		double num8 = style switch
		{
			ArrowStyles.Filled45 => Math.Tan(Math.PI / 8.0), 
			ArrowStyles.Filled30 => Math.Tan(Math.PI / 12.0), 
			_ => 0.45, 
		};
		double wing = halfWidth ?? (num5 * num8);
		PdfPoint item = new PdfPoint(end.X - num6 * num5, end.Y - num7 * num5);
		PdfPoint item2 = new PdfPoint(item.X - num7 * wing, item.Y + num6 * wing);
		PdfPoint item3 = new PdfPoint(item.X + num7 * wing, item.Y - num6 * wing);
		if (open)
			return new List<PdfPoint> { item2, end, item3 };
		if (style != ArrowStyles.Half)
		{
			return new List<PdfPoint> { end, item2, item3 };
		}
		return new List<PdfPoint> { end, item2, item };
	}

	public static string PdfPath(IReadOnlyList<PdfPoint> points, bool closed)
	{
		if (points.Count == 0)
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = 0; i < points.Count; i++)
		{
			stringBuilder.Append(FormattableString.Invariant($"{points[i].X:F4} {points[i].Y:F4} {(i == 0 ? "m" : "l")} "));
		}
		if (closed)
		{
			stringBuilder.Append("h ");
		}
		return stringBuilder.ToString();
	}

	public static string ArrowPdfOps(IReadOnlyList<PdfPoint> points, ArrowStyles style, double thickness, uint color)
	{
		List<PdfPoint> list = Arrow(points, style, thickness);
		if (list.Count == 0)
		{
			return "";
		}
		string text = FormattableString.Invariant($"q {PdfContentOps.Rgb(color)} RG {PdfContentOps.Rgb(color)} rg {Math.Max(0.5, thickness):F4} w ");
		string text2 = PdfPath(list, closed: true);
		bool flag = ((style == ArrowStyles.Hollow || style == ArrowStyles.HollowCircle));
		return text + text2 + (flag ? "S Q " : "f Q ");
	}
}
