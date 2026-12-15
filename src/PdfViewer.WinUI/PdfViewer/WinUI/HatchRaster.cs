using System;
using System.Collections.Generic;
using Windows.UI;

namespace PdfViewer.WinUI;

internal static class HatchRaster
{
	public static int DrawPattern(byte[] buf, int pw, int ph, HatchPattern p, double k, double lwPx, double dot, Color fg, byte fa, bool ellipse, double offsetX = 0.0, double offsetY = 0.0, double fullWidth = 0.0, double fullHeight = 0.0)
	{
		if (buf == null || pw <= 0 || ph <= 0 || p == null)
		{
			return 0;
		}
		if (p.TileW <= 0f || p.TileH <= 0f || p.Elements.Count == 0)
		{
			return 0;
		}
		double num = (double)p.TileW * k;
		double num2 = (double)p.TileH * k;
		if (!double.IsFinite(num) || !double.IsFinite(num2) || num < 1.0 || num2 < 1.0)
		{
			return 0;
		}
		double num3 = ((fullWidth == 0.0) ? ((double)pw) : fullWidth);
		double num4 = ((fullHeight == 0.0) ? ((double)ph) : fullHeight);
		if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY) || !double.IsFinite(num3) || !double.IsFinite(num4) || num3 <= 0.0 || num4 <= 0.0)
		{
			return 0;
		}
		double num5 = Math.Ceiling(num3 / num);
		double num6 = Math.Ceiling(num4 / num2);
		if (num5 > 9007199254740990.0 || num6 > 9007199254740990.0)
		{
			return 0;
		}
		long num7 = 0L;
		long num8 = 0L;
		long num9 = (long)num5;
		long num10 = (long)num6;
		if (offsetX != 0.0 || offsetY != 0.0 || num3 != (double)pw || num4 != (double)ph)
		{
			(double, double, double, double) tuple = PatternBounds(p, k, lwPx, dot, num, num2);
			if (!double.IsFinite(tuple.Item1) || !double.IsFinite(tuple.Item2) || !double.IsFinite(tuple.Item3) || !double.IsFinite(tuple.Item4))
			{
				return 0;
			}
			num7 = (long)Math.Clamp(Math.Floor((offsetX - tuple.Item3) / num), 0.0, num5);
			num8 = (long)Math.Clamp(Math.Floor((offsetY - tuple.Item4) / num2), 0.0, num6);
			num9 = (long)Math.Clamp(Math.Ceiling((offsetX + (double)pw - tuple.Item1) / num), 0.0, num5);
			num10 = (long)Math.Clamp(Math.Ceiling((offsetY + (double)ph - tuple.Item2) / num2), 0.0, num6);
		}
		double cx = num3 / 2.0 - offsetX;
		double cy = num4 / 2.0 - offsetY;
		double rx = num3 / 2.0;
		double ry = num4 / 2.0;
		int num11 = 0;
		for (long num12 = num8; num12 <= num10; num12++)
		{
			for (long num13 = num7; num13 <= num9; num13++)
			{
				double num14 = (double)num13 * num - offsetX;
				double num15 = (double)num12 * num2 - offsetY;
				foreach (HatchElement element in p.Elements)
				{
					if (!(element is HatchLine hatchLine))
					{
						if (!(element is HatchCircle hatchCircle))
						{
							if (!(element is HatchEllipse hatchEllipse))
							{
								if (!(element is HatchPolygon hatchPolygon))
								{
									if (element is HatchBezier hatchBezier)
									{
										double num16 = hatchBezier.X0;
										double num17 = hatchBezier.Y0;
										double num18 = hatchBezier.C1x;
										double num19 = hatchBezier.C1y;
										double num20 = hatchBezier.C2x;
										double num21 = hatchBezier.C2y;
										double num22 = hatchBezier.X3;
										double num23 = hatchBezier.Y3;
										double x = num14 + num16 * k;
										double y = num15 + ((double)p.TileH - num17) * k;
										for (int i = 1; i <= 16; i++)
										{
											double num24 = (double)i / 16.0;
											double num25 = 1.0 - num24;
											double num26 = num25 * num25 * num25 * num16 + 3.0 * num25 * num25 * num24 * num18 + 3.0 * num25 * num24 * num24 * num20 + num24 * num24 * num24 * num22;
											double num27 = num25 * num25 * num25 * num17 + 3.0 * num25 * num25 * num24 * num19 + 3.0 * num25 * num24 * num24 * num21 + num24 * num24 * num24 * num23;
											double num28 = num14 + num26 * k;
											double num29 = num15 + ((double)p.TileH - num27) * k;
											DrawSegmentPx(buf, pw, ph, x, y, num28, num29, lwPx, fg, fa);
											x = num28;
											y = num29;
										}
									}
								}
								else if (hatchPolygon.Pts.Length >= 6)
								{
									List<(double, double)> list = new List<(double, double)>(hatchPolygon.Pts.Length / 2);
									for (int j = 0; j + 1 < hatchPolygon.Pts.Length; j += 2)
									{
										list.Add((num14 + (double)hatchPolygon.Pts[j] * k, num15 + (double)(p.TileH - hatchPolygon.Pts[j + 1]) * k));
									}
									FillPolygonPx(buf, pw, ph, list, fg, fa);
								}
							}
							else
							{
								double rx2 = (double)hatchEllipse.Rx * k;
								double ry2 = (double)hatchEllipse.Ry * k;
								double cx2 = num14 + (double)hatchEllipse.Cx * k;
								double cy2 = num15 + (double)(p.TileH - hatchEllipse.Cy) * k;
								if (hatchEllipse.Fill)
								{
									FillEllipsePx(buf, pw, ph, cx2, cy2, rx2, ry2, fg, fa);
								}
								if (hatchEllipse.Stroke)
								{
									StrokeEllipsePx(buf, pw, ph, cx2, cy2, rx2, ry2, lwPx, fg, fa);
								}
							}
						}
						else
						{
							double r = (double)hatchCircle.R * dot;
							double num30 = num14 + (double)hatchCircle.Cx * k;
							double num31 = num15 + (double)(p.TileH - hatchCircle.Cy) * k;
							if (!ellipse || InsideEllipse(num30, num31, cx, cy, rx, ry))
							{
								FillCirclePx(buf, pw, ph, num30, num31, r, fg, fa);
								num11++;
							}
						}
						continue;
					}
					double x2 = num14 + (double)hatchLine.X1 * k;
					double y2 = num15 + (double)(p.TileH - hatchLine.Y1) * k;
					double x3 = num14 + (double)hatchLine.X2 * k;
					double y3 = num15 + (double)(p.TileH - hatchLine.Y2) * k;
					if (ellipse)
					{
						(double, double, double, double)? tuple2 = ClipToEllipse(x2, y2, x3, y3, cx, cy, rx, ry);
						if (!tuple2.HasValue)
						{
							continue;
						}
						(x2, y2, x3, y3) = tuple2.Value;
					}
					DrawSegmentPx(buf, pw, ph, x2, y2, x3, y3, lwPx, fg, fa);
				}
			}
		}
		return num11;
	}

	private static (double MinX, double MinY, double MaxX, double MaxY) PatternBounds(HatchPattern pattern, double k, double lineWidth, double dot, double tileW, double tileH)
	{
		double minX = 0.0;
		double minY = 0.0;
		double num = Math.Max(0.5, lineWidth / 2.0) + 1.0;
		foreach (HatchElement element in pattern.Elements)
		{
			if (!(element is HatchLine hatchLine))
			{
				if (!(element is HatchCircle hatchCircle))
				{
					if (!(element is HatchEllipse hatchEllipse))
					{
						if (!(element is HatchPolygon hatchPolygon))
						{
							if (element is HatchBezier hatchBezier)
							{
								Point(hatchBezier.X0, hatchBezier.Y0, num);
								Point(hatchBezier.C1x, hatchBezier.C1y, num);
								Point(hatchBezier.C2x, hatchBezier.C2y, num);
								Point(hatchBezier.X3, hatchBezier.Y3, num);
							}
						}
						else
						{
							for (int i = 0; i + 1 < hatchPolygon.Pts.Length; i += 2)
							{
								Point(hatchPolygon.Pts[i], hatchPolygon.Pts[i + 1], 1.0);
							}
						}
					}
					else
					{
						double num2 = (hatchEllipse.Stroke ? num : 1.0);
						Include((double)hatchEllipse.Cx * k, (double)(pattern.TileH - hatchEllipse.Cy) * k, Math.Max(0.0, (double)hatchEllipse.Rx * k) + num2, Math.Max(0.0, (double)hatchEllipse.Ry * k) + num2);
					}
				}
				else
				{
					Point(hatchCircle.Cx, hatchCircle.Cy, Math.Max(0.0, (double)hatchCircle.R * dot) + 1.0);
				}
			}
			else
			{
				Point(hatchLine.X1, hatchLine.Y1, num);
				Point(hatchLine.X2, hatchLine.Y2, num);
			}
		}
		return (MinX: minX, MinY: minY, MaxX: tileW, MaxY: tileH);
		void Include(double x, double y, double rx = 0.0, double ry = 0.0)
		{
			minX = Math.Min(minX, x - rx);
			minY = Math.Min(minY, y - ry);
			tileW = Math.Max(tileW, x + rx);
			tileH = Math.Max(tileH, y + ry);
		}
		void Point(double x, double y, double margin = 0.0)
		{
			Include(x * k, ((double)pattern.TileH - y) * k, margin, margin);
		}
	}

	public static bool HasUnsupportedElement(HatchPattern p)
	{
		if (p == null)
		{
			return false;
		}
		foreach (HatchElement element in p.Elements)
		{
			if ((!(element is HatchLine) && !(element is HatchCircle) && !(element is HatchEllipse) && !(element is HatchPolygon) && !(element is HatchBezier)))
			{
				return true;
			}
		}
		return false;
	}

	private static void BlendPixel(byte[] buf, int pw, int ph, int x, int y, Color c, byte a)
	{
		if (x < 0 || y < 0 || x >= pw || y >= ph || a == 0)
		{
			return;
		}
		int num = (y * pw + x) * 4;
		if (a == byte.MaxValue)
		{
			buf[num] = c.B;
			buf[num + 1] = c.G;
			buf[num + 2] = c.R;
			buf[num + 3] = byte.MaxValue;
			return;
		}
		double num2 = (double)(int)a / 255.0;
		double num3 = (double)(int)buf[num + 3] / 255.0;
		double num4 = num2 + num3 * (1.0 - num2);
		if (!(num4 <= 0.0))
		{
			buf[num] = (byte)Math.Round(((double)(int)c.B * num2 + (double)(int)buf[num] * num3 * (1.0 - num2)) / num4);
			buf[num + 1] = (byte)Math.Round(((double)(int)c.G * num2 + (double)(int)buf[num + 1] * num3 * (1.0 - num2)) / num4);
			buf[num + 2] = (byte)Math.Round(((double)(int)c.R * num2 + (double)(int)buf[num + 2] * num3 * (1.0 - num2)) / num4);
			buf[num + 3] = (byte)Math.Round(num4 * 255.0);
		}
	}

	public static void DrawSegmentPx(byte[] buf, int pw, int ph, double x1, double y1, double x2, double y2, double width, Color c, byte a)
	{
		double num = Math.Max(0.0, width / 2.0);
		int val = (int)Math.Floor(Math.Min(x1, x2) - num - 1.0);
		int val2 = (int)Math.Ceiling(Math.Max(x1, x2) + num + 1.0);
		int val3 = (int)Math.Floor(Math.Min(y1, y2) - num - 1.0);
		int val4 = (int)Math.Ceiling(Math.Max(y1, y2) + num + 1.0);
		val = Math.Max(0, val);
		val3 = Math.Max(0, val3);
		val2 = Math.Min(pw - 1, val2);
		val4 = Math.Min(ph - 1, val4);
		double num2 = x2 - x1;
		double num3 = y2 - y1;
		double num4 = num2 * num2 + num3 * num3;
		double num5 = (num + 0.5) * (num + 0.5);
		for (int i = val3; i <= val4; i++)
		{
			for (int j = val; j <= val2; j++)
			{
				double num6 = (double)j + 0.5 - x1;
				double num7 = (double)i + 0.5 - y1;
				double num8;
				if (num4 <= 1E-12)
				{
					num8 = num6 * num6 + num7 * num7;
				}
				else
				{
					double num9 = (num6 * num2 + num7 * num3) / num4;
					if (num9 < 0.0)
					{
						num9 = 0.0;
					}
					else
					{
						num9 = ((num9 > 1.0) ? 1.0 : num9);
					}
					double num10 = num6 - num9 * num2;
					double num11 = num7 - num9 * num3;
					num8 = num10 * num10 + num11 * num11;
				}
				if (num8 < num5)
				{
					// Integrate coverage across the pixel even when the stroke is below one pixel.
					double coverage = Math.Min(width, Math.Min(1, num + 0.5 - Math.Sqrt(num8)));
					if (coverage > 0) BlendPixel(buf, pw, ph, j, i, c, (byte)Math.Round(a * coverage));
				}
			}
		}
	}

	public static void FillCirclePx(byte[] buf, int pw, int ph, double cx, double cy, double r, Color c, byte a)
	{
		if (r <= 0.0)
		{
			return;
		}
		int num = Math.Max(0, (int)Math.Floor(cx - r - 1.0));
		int num2 = Math.Min(pw - 1, (int)Math.Ceiling(cx + r + 1.0));
		int num3 = Math.Max(0, (int)Math.Floor(cy - r - 1.0));
		int num4 = Math.Min(ph - 1, (int)Math.Ceiling(cy + r + 1.0));
		for (int i = num3; i <= num4; i++)
		{
			for (int j = num; j <= num2; j++)
			{
				double num5 = (double)j + 0.5 - cx;
				double num6 = (double)i + 0.5 - cy;
				double num7 = Math.Sqrt(num5 * num5 + num6 * num6);
				double num8 = r - num7 + 0.5;
				if (!(num8 <= 0.0))
				{
					byte b = ((num8 >= 1.0) ? a : ((byte)Math.Round((double)(int)a * num8)));
					if (b != 0)
					{
						BlendPixel(buf, pw, ph, j, i, c, b);
					}
				}
			}
		}
	}

	public static void FillEllipsePx(byte[] buf, int pw, int ph, double cx, double cy, double rx, double ry, Color c, byte a)
	{
		if (rx <= 0.0 || ry <= 0.0)
		{
			return;
		}
		int num = Math.Max(0, (int)Math.Floor(cx - rx));
		int num2 = Math.Min(pw - 1, (int)Math.Ceiling(cx + rx));
		int num3 = Math.Max(0, (int)Math.Floor(cy - ry));
		int num4 = Math.Min(ph - 1, (int)Math.Ceiling(cy + ry));
		for (int i = num3; i <= num4; i++)
		{
			for (int j = num; j <= num2; j++)
			{
				double num5 = ((double)j + 0.5 - cx) / rx;
				double num6 = ((double)i + 0.5 - cy) / ry;
				if (num5 * num5 + num6 * num6 <= 1.0)
				{
					BlendPixel(buf, pw, ph, j, i, c, a);
				}
			}
		}
	}

	public static void StrokeEllipsePx(byte[] buf, int pw, int ph, double cx, double cy, double rx, double ry, double width, Color c, byte a)
	{
		if (rx <= 0.0 || ry <= 0.0)
		{
			return;
		}
		double num = Math.Max(0.0, width / 2.0);
		int num2 = Math.Max(0, (int)Math.Floor(cx - rx - num - 1.0));
		int num3 = Math.Min(pw - 1, (int)Math.Ceiling(cx + rx + num + 1.0));
		int num4 = Math.Max(0, (int)Math.Floor(cy - ry - num - 1.0));
		int num5 = Math.Min(ph - 1, (int)Math.Ceiling(cy + ry + num + 1.0));
		for (int i = num4; i <= num5; i++)
		{
			for (int j = num2; j <= num3; j++)
			{
				double num10 = (double)j + 0.5 - cx;
				double num11 = (double)i + 0.5 - cy;
				double nx = num10 / rx, ny = num11 / ry;
				double radius = Math.Sqrt(nx * nx + ny * ny);
				double distance = radius > 1e-9 ? Math.Abs(radius - 1) * Math.Sqrt(num10 * num10 + num11 * num11) / radius : Math.Min(rx, ry);
				double coverage = Math.Min(width, Math.Min(1, num + .5 - distance));
				if (coverage > 0) BlendPixel(buf, pw, ph, j, i, c, (byte)Math.Round(a * coverage));
			}
		}
	}

	public static void FillPolygonPx(byte[] buf, int pw, int ph, List<(double X, double Y)> pts, Color c, byte a)
	{
		if (pts == null || pts.Count < 3)
		{
			return;
		}
		double num = double.MaxValue;
		double num2 = double.MinValue;
		foreach (var pt in pts)
		{
			if (pt.Y < num)
			{
				num = pt.Y;
			}
			if (pt.Y > num2)
			{
				num2 = pt.Y;
			}
		}
		int num3 = Math.Max(0, (int)Math.Floor(num));
		int num4 = Math.Min(ph - 1, (int)Math.Ceiling(num2));
		List<double> list = new List<double>(pts.Count);
		for (int i = num3; i <= num4; i++)
		{
			double num5 = (double)i + 0.5;
			list.Clear();
			int num6 = 0;
			int index = pts.Count - 1;
			while (num6 < pts.Count)
			{
				double item = pts[index].Y;
				double item2 = pts[num6].Y;
				if ((item <= num5 && item2 > num5) || (item2 <= num5 && item > num5))
				{
					double num7 = (num5 - item) / (item2 - item);
					list.Add(pts[index].X + num7 * (pts[num6].X - pts[index].X));
				}
				index = num6++;
			}
			if (list.Count < 2)
			{
				continue;
			}
			list.Sort();
			for (int j = 0; j + 1 < list.Count; j += 2)
			{
				int num8 = Math.Max(0, (int)Math.Ceiling(list[j] - 0.5));
				int num9 = Math.Min(pw - 1, (int)Math.Floor(list[j + 1] - 0.5));
				for (int k = num8; k <= num9; k++)
				{
					BlendPixel(buf, pw, ph, k, i, c, a);
				}
			}
		}
	}

	public static (double X1, double Y1, double X2, double Y2)? ClipToEllipse(double x1, double y1, double x2, double y2, double cx, double cy, double rx, double ry)
	{
		if (rx <= 0.0 || ry <= 0.0)
		{
			return null;
		}
		double num = x2 - x1;
		double num2 = y2 - y1;
		double num3 = (x1 - cx) / rx;
		double num4 = (y1 - cy) / ry;
		double num5 = num / rx;
		double num6 = num2 / ry;
		double num7 = num5 * num5 + num6 * num6;
		if (num7 < 1E-12)
		{
			return null;
		}
		double num8 = 2.0 * (num3 * num5 + num4 * num6);
		double num9 = num3 * num3 + num4 * num4 - 1.0;
		double num10 = num8 * num8 - 4.0 * num7 * num9;
		if (num10 <= 0.0)
		{
			return null;
		}
		double num11 = Math.Sqrt(num10);
		double num12 = Math.Max(0.0, (0.0 - num8 - num11) / (2.0 * num7));
		double num13 = Math.Min(1.0, (0.0 - num8 + num11) / (2.0 * num7));
		if (num13 <= num12)
		{
			return null;
		}
		return (x1 + num * num12, y1 + num2 * num12, x1 + num * num13, y1 + num2 * num13);
	}

	public static bool InsideEllipse(double x, double y, double cx, double cy, double rx, double ry)
	{
		if (rx <= 0.0 || ry <= 0.0)
		{
			return false;
		}
		double num = (x - cx) / rx;
		double num2 = (y - cy) / ry;
		return num * num + num2 * num2 <= 1.0;
	}
}
