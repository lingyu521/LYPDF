using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PdfViewer.Annotations;

public static class HatchPatternOps
{
	public const double FineWidth = 0.30;
	public const double StandardWidth = 0.8;

	// Scale stroke and tile together. Raster backends handle subpixel coverage.
	public static double StrokeWidth(double width, double scale)
	{
		return Math.Max(0.001, width * scale);
	}

	public static string RenderAlignedExpandedOps(HatchPattern p, uint foreground, double scale, double lineWidth, double dotSize, double width, double height)
	{
		double num = (double)p.TileW * scale;
		double num2 = (double)p.TileH * scale;
		double num3 = height - num2;
		StringBuilder stringBuilder = new StringBuilder();
		int num4 = (int)Math.Floor((0.0 - num3) / num2) - 1;
		int num5 = (int)Math.Ceiling((height - num3) / num2) + 1;
		for (int i = num4; i <= num5; i++)
		{
			for (int j = -1; (double)j <= Math.Ceiling(width / num) + 1.0; j++)
			{
				foreach (HatchElement element in p.Elements)
				{
					AppendElementAt(stringBuilder, PdfContentOps.Rgb(foreground), PdfContentOps.F, element, p, scale, StrokeWidth(lineWidth, scale), dotSize, (double)j * num, (double)i * num2 + num3, 0.0, 0.0, rot90: false);
					if (stringBuilder.Length > 8388608)
					{
						throw new IOException("Expanded pattern appearance exceeds its vector budget.");
					}
				}
			}
		}
		return stringBuilder.ToString();
	}

	public static string RenderAlignedCellOps(HatchPattern p, uint foreground, double scale, double lineWidth, double dotSize, double shapeHeight)
	{
		double num = (double)p.TileW * scale;
		double num2 = (double)p.TileH * scale;
		if (!(num > 0.0) || !(num2 > 0.0) || !double.IsFinite(shapeHeight))
		{
			throw new ArgumentException("Invalid pattern geometry.");
		}
		double num3 = (shapeHeight % num2 + num2) % num2;
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = -1; i <= 1; i++)
		{
			for (int j = -1; j <= 1; j++)
			{
				foreach (HatchElement element in p.Elements)
				{
					AppendElementAt(stringBuilder, PdfContentOps.Rgb(foreground), PdfContentOps.F, element, p, scale, StrokeWidth(lineWidth, scale), dotSize, (double)j * num, (double)i * num2 + num3, 0.0, 0.0, rot90: false);
				}
			}
		}
		return stringBuilder.ToString();
	}

	public static string RenderPatternOps(HatchPattern p, uint fc, uint bgColor, double scale, double lineWidth, double dotSize, double minX, double minY, double maxX, double maxY, double originX, double originY, bool rot90)
	{
		string text = PdfContentOps.Rgb(fc);
		StringBuilder stringBuilder = new StringBuilder();
		double num = StrokeWidth(lineWidth, scale);
		double num2 = (double)p.TileW * scale;
		double num3 = (double)p.TileH * scale;
		if (rot90)
		{
			double num4 = num3;
			num3 = num2;
			num2 = num4;
		}
		double num5 = Math.Max(num2, num3) * 2.0 + num * 2.0;
		if (PdfContentOps.A(bgColor) > 0)
		{
			double value = (double)(int)PdfContentOps.A(bgColor) / 255.0;
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(21, 6, stringBuilder2);
			handler.AppendLiteral("q ");
			handler.AppendFormatted(value, "F2");
			handler.AppendLiteral(" ca ");
			handler.AppendFormatted(PdfContentOps.Rgb(bgColor));
			handler.AppendLiteral(" rg ");
			handler.AppendFormatted(f(minX - originX));
			handler.AppendLiteral(" ");
			handler.AppendFormatted(f(minY - originY));
			handler.AppendLiteral(" ");
			handler.AppendFormatted(f(maxX - minX));
			handler.AppendLiteral(" ");
			handler.AppendFormatted(f(maxY - minY));
			handler.AppendLiteral(" re f Q ");
			stringBuilder2.Append(ref handler);
		}
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				double num6;
				double num7;
				double num8;
				double num9;
				if (rot90)
				{
					num6 = p.TileH - hatchLine.Y1;
					num7 = hatchLine.X1;
					num8 = p.TileH - hatchLine.Y2;
					num9 = hatchLine.X2;
				}
				else
				{
					num6 = hatchLine.X1;
					num7 = hatchLine.Y1;
					num8 = hatchLine.X2;
					num9 = hatchLine.Y2;
				}
				num6 *= scale;
				num7 *= scale;
				num8 *= scale;
				num9 *= scale;
				bool num10 = Math.Abs(num9 - num7) < 0.0001 && Math.Abs(num8 - num6) >= num2 - 0.0001;
				bool flag = Math.Abs(num8 - num6) < 0.0001 && Math.Abs(num9 - num7) >= num3 - 0.0001;
				bool flag2 = Math.Abs(num8 - num6) >= num2 - 0.0001 && Math.Abs(num9 - num7) >= num3 - 0.0001;
				if (num10)
				{
					double num11 = num7;
					int num12 = (int)Math.Floor((minY - num11) / num3);
					int num13 = (int)Math.Ceiling((maxY - num11) / num3);
					for (int i = num12; i <= num13; i++)
					{
						double v = num11 + (double)i * num3 - originY;
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(num)} w {f(minX - num5 - originX)} {f(v)} m {f(maxX + num5 - originX)} {f(v)} l S "));
					}
					continue;
				}
				if (flag)
				{
					double num14 = num6;
					int num15 = (int)Math.Floor((minX - num14) / num2);
					int num16 = (int)Math.Ceiling((maxX - num14) / num2);
					for (int j = num15; j <= num16; j++)
					{
						double v2 = num14 + (double)j * num2 - originX;
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(num)} w {f(v2)} {f(minY - num5 - originY)} m {f(v2)} {f(maxY + num5 - originY)} l S "));
					}
					continue;
				}
				if (flag2)
				{
					double num17 = (num9 - num7) / (num8 - num6);
					double num18 = num7 - num17 * num6;
					double num19 = ((num17 > 0.0) ? (minY - maxX) : (minY + minX));
					double num20 = ((num17 > 0.0) ? (maxY - minX) : (maxY + maxX));
					int num21 = (int)Math.Floor((num19 - num18) / num2);
					int num22 = (int)Math.Ceiling((num20 - num18) / num2);
					for (int k = num21; k <= num22; k++)
					{
						double num23 = num18 + (double)k * num2;
						double num24 = minX - num5;
						double num25 = maxX + num5;
						double num26 = num17 * num24 + num23;
						double num27 = num17 * num25 + num23;
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(num)} w {f(num24 - originX)} {f(num26 - originY)} m {f(num25 - originX)} {f(num27 - originY)} l S "));
					}
					continue;
				}
				for (double num28 = minY - num3; num28 < maxY + num3; num28 += num3)
				{
					for (double num29 = minX - num2; num29 < maxX + num2; num29 += num2)
					{
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(num)} w {f(num29 + num6 - originX)} {f(num28 + num7 - originY)} m {f(num29 + num8 - originX)} {f(num28 + num9 - originY)} l S "));
					}
				}
				continue;
			}
			for (double num30 = minY - num3; num30 < maxY + num3; num30 += num3)
			{
				for (double num31 = minX - num2; num31 < maxX + num2; num31 += num2)
				{
					AppendElementAt(stringBuilder, text, f, element, p, scale, num, dotSize, num31, num30, originX, originY, rot90);
				}
			}
		}
		return stringBuilder.ToString();
		static string f(double v3)
		{
			return PdfContentOps.F(v3);
		}
	}

	public static string RenderCellOps(HatchPattern p, uint fg, uint bg, double scale, double lineWidth, double dotSize)
	{
		string text = PdfContentOps.Rgb(fg);
		StringBuilder stringBuilder = new StringBuilder();
		double num = (double)p.TileW * scale;
		double num2 = (double)p.TileH * scale;
		double v = StrokeWidth(lineWidth, scale);
		double num3 = Math.Max(1.0, lineWidth) * scale;
		if (PdfContentOps.A(bg) > 0)
		{
			stringBuilder.Append(FormattableString.Invariant($"{PdfContentOps.Rgb(bg)} rg 0 0 {f(num)} {f(num2)} re f "));
		}
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				double num4 = (double)hatchLine.X1 * scale;
				double num5 = (double)hatchLine.Y1 * scale;
				double num6 = (double)hatchLine.X2 * scale;
				double num7 = (double)hatchLine.Y2 * scale;
				bool num8 = Math.Abs(num7 - num5) < 0.0001 && Math.Abs(num6 - num4) >= num - 0.0001;
				bool flag = Math.Abs(num6 - num4) < 0.0001 && Math.Abs(num7 - num5) >= num2 - 0.0001;
				bool flag2 = Math.Abs(num6 - num4) >= num - 0.0001 && Math.Abs(num7 - num5) >= num2 - 0.0001;
				if (num8)
				{
					num4 -= num3;
					num6 += num3;
				}
				else if (flag)
				{
					num5 -= num3;
					num7 += num3;
				}
				else if (flag2)
				{
					double num9 = (num7 - num5) / (num6 - num4);
					double num10 = num;
					if (num9 > 0.0)
					{
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(0.0 - num3)} {f(0.0 - num3)} m {f(num10 + num3)} {f(num10 + num3)} l S "));
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(0.0 - num3)} {f(num10 - num3)} m {f(num3)} {f(num10 + num3)} l S "));
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(num10 - num3)} {f(0.0 - num3)} m {f(num10 + num3)} {f(num3)} l S "));
					}
					else
					{
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(0.0 - num3)} {f(num10 + num3)} m {f(num10 + num3)} {f(0.0 - num3)} l S "));
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(0.0 - num3)} {f(num3)} m {f(num3)} {f(0.0 - num3)} l S "));
						stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(num10 - num3)} {f(num10 + num3)} m {f(num10 + num3)} {f(num10 - num3)} l S "));
					}
					continue;
				}
				stringBuilder.Append(FormattableString.Invariant($"{text} RG {f(v)} w {f(num4)} {f(num5)} m {f(num6)} {f(num7)} l S "));
			}
			else if (element is HatchCircle hatchCircle)
			{
				double num11 = (double)hatchCircle.R * dotSize;
				stringBuilder.Append(FormattableString.Invariant($"{text} rg {PdfContentOps.CirclePath((float)((double)hatchCircle.Cx * scale), (float)((double)hatchCircle.Cy * scale), (float)num11)} f "));
			}
		}
		return stringBuilder.ToString();
		static string f(double v2)
		{
			return PdfContentOps.F(v2);
		}
	}

	private static void AppendElementAt(StringBuilder sb, string rgb, Func<double, string> f, HatchElement el, HatchPattern p, double scale, double lw, double dotSize, double ox, double oy, double originX, double originY, bool rot90)
	{
		if (!(el is HatchLine hatchLine))
		{
			if (!(el is HatchCircle hatchCircle))
			{
				if (!(el is HatchEllipse hatchEllipse))
				{
					if (!(el is HatchPolygon hatchPolygon))
					{
						if (el is HatchBezier hatchBezier)
						{
							double num;
							double num2;
							double num3;
							double num4;
							double num5;
							double num6;
							double num7;
							double num8;
							if (rot90)
							{
								num = p.TileH - hatchBezier.Y0;
								num2 = hatchBezier.X0;
								num3 = p.TileH - hatchBezier.C1y;
								num4 = hatchBezier.C1x;
								num5 = p.TileH - hatchBezier.C2y;
								num6 = hatchBezier.C2x;
								num7 = p.TileH - hatchBezier.Y3;
								num8 = hatchBezier.X3;
							}
							else
							{
								num = hatchBezier.X0;
								num2 = hatchBezier.Y0;
								num3 = hatchBezier.C1x;
								num4 = hatchBezier.C1y;
								num5 = hatchBezier.C2x;
								num6 = hatchBezier.C2y;
								num7 = hatchBezier.X3;
								num8 = hatchBezier.Y3;
							}
							StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(19, 10, sb);
							handler.AppendFormatted(rgb);
							handler.AppendLiteral(" RG ");
							handler.AppendFormatted(f(lw));
							handler.AppendLiteral(" w ");
							handler.AppendFormatted(f(ox + num * scale - originX));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(oy + num2 * scale - originY));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(ox + num3 * scale - originX));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(oy + num4 * scale - originY));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(ox + num5 * scale - originX));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(oy + num6 * scale - originY));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(ox + num7 * scale - originX));
							handler.AppendLiteral(" ");
							handler.AppendFormatted(f(oy + num8 * scale - originY));
							handler.AppendLiteral(" c S ");
							sb.Append(ref handler);
						}
						return;
					}
					List<double> list = new List<double>();
					for (int i = 0; i + 1 < hatchPolygon.Pts.Length; i += 2)
					{
						double num9;
						double num10;
						if (rot90)
						{
							num9 = p.TileH - hatchPolygon.Pts[i + 1];
							num10 = hatchPolygon.Pts[i];
						}
						else
						{
							num9 = hatchPolygon.Pts[i];
							num10 = hatchPolygon.Pts[i + 1];
						}
						list.Add(ox + num9 * scale - originX);
						list.Add(oy + num10 * scale - originY);
					}
					if (list.Count >= 4)
					{
						sb.Append(FormattableString.Invariant($"{rgb} rg "));
						for (int j = 0; j + 1 < list.Count; j += 2)
						{
							sb.Append((j == 0) ? (f(list[j]) + " " + f(list[j + 1]) + " m ") : (f(list[j]) + " " + f(list[j + 1]) + " l "));
						}
						sb.Append("h f ");
					}
				}
				else
				{
					double num11;
					double num12;
					double num13;
					double num14;
					if (rot90)
					{
						num11 = p.TileH - hatchEllipse.Cy;
						num12 = hatchEllipse.Cx;
						num13 = hatchEllipse.Ry;
						num14 = hatchEllipse.Rx;
					}
					else
					{
						num11 = hatchEllipse.Cx;
						num12 = hatchEllipse.Cy;
						num13 = hatchEllipse.Rx;
						num14 = hatchEllipse.Ry;
					}
					double num15 = ox + num11 * scale - originX;
					double num16 = oy + num12 * scale - originY;
					string text = PdfContentOps.EllipseBezier((float)num15, (float)num16, (float)(num13 * scale), (float)(num14 * scale));
					if (hatchEllipse.Fill)
					{
						sb.Append(FormattableString.Invariant($"{rgb} rg {text} f "));
					}
					if (hatchEllipse.Stroke)
					{
						sb.Append(FormattableString.Invariant($"{rgb} RG {f(lw)} w {text} S "));
					}
				}
			}
			else
			{
				double num17;
				double num18;
				if (rot90)
				{
					num17 = p.TileH - hatchCircle.Cy;
					num18 = hatchCircle.Cx;
				}
				else
				{
					num17 = hatchCircle.Cx;
					num18 = hatchCircle.Cy;
				}
				double num19 = (double)hatchCircle.R * dotSize;
				sb.Append(FormattableString.Invariant($"{rgb} rg {PdfContentOps.CirclePath((float)(ox + num17 * scale - originX), (float)(oy + num18 * scale - originY), (float)num19)} f "));
			}
		}
		else
		{
			double num20 = (rot90 ? (p.TileH - hatchLine.Y1) : hatchLine.X1);
			double num21 = (rot90 ? hatchLine.X1 : hatchLine.Y1);
			double num22 = (rot90 ? (p.TileH - hatchLine.Y2) : hatchLine.X2);
			double num23 = (rot90 ? hatchLine.X2 : hatchLine.Y2);
			sb.Append(FormattableString.Invariant($"{rgb} RG {f(lw)} w {f(ox + num20 * scale - originX)} {f(oy + num21 * scale - originY)} m {f(ox + num22 * scale - originX)} {f(oy + num23 * scale - originY)} l S "));
		}
	}
}
