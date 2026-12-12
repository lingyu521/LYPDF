using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class MultiplyFillPixels
{
	public const int MaxFragmentDimension = 2048;

	public static byte[]? Compose(AnnotSpec shape, byte[] backdrop, int backdropWidth, int backdropHeight, int sourceX, int sourceY, int width, int height, MultiplyPixelMap map, double opacity, MultiplyPatternPixels? pattern = null)
	{
		if (width <= 0 || height <= 0 || width > 2048 || height > 2048 || sourceX < 0 || sourceY < 0 || sourceX > backdropWidth - width || sourceY > backdropHeight - height || backdrop.LongLength != (long)backdropWidth * (long)backdropHeight * 4)
		{
			throw new ArgumentException("Invalid bounded multiply fragment.");
		}
		double num = map.StepXX * map.StepYY - map.StepXY * map.StepYX;
		if (!double.IsFinite(num) || Math.Abs(num) < 1E-20 || !double.IsFinite(map.OriginX + map.OriginY))
		{
			throw new ArgumentException("Invalid page-pixel transform.");
		}
		if (shape.Pts.Count < 2 || !double.IsFinite(opacity))
		{
			return null;
		}
		var boundary = shape.Arc is { } arc
			? AnnotationArcGeometry.Sample(arc).Append(arc.Center).ToArray() : AnnotationCurveGeometry.Sample(shape);
		double num2 = boundary.Min(p => p.X);
		double num3 = boundary.Min(p => p.Y);
		double num4 = boundary.Max(p => p.X);
		double num5 = boundary.Max(p => p.Y);
		if (!(num4 > num2) || !(num5 > num3) || !double.IsFinite(num2 + num3 + num4 + num5))
		{
			return null;
		}
		double num6 = Math.Clamp(shape.FillOpacity, 0.0, 1.0) * Math.Clamp(opacity, 0.0, 1.0);
		if (!double.IsFinite(num6) || num6 <= 0.0)
		{
			return null;
		}
		if (pattern != null && (pattern.Width <= 0 || pattern.Height <= 0 || pattern.Width > 2048 || pattern.Height > 2048 || pattern.Pixels.LongLength != (long)pattern.Width * (long)pattern.Height * 4 || !double.IsFinite(pattern.PixelsPerPoint) || pattern.PixelsPerPoint <= 0.0))
		{
			throw new ArgumentException("Invalid bounded multiply pattern.");
		}
		byte[] array = new byte[checked(width * height * 4)];
		bool flag = false;
		bool flag2 = shape.Type is "polygon" or "arc";
		bool flag3 = shape.Type == "ellipse";
		List<PdfPoint> points = (flag2 ? boundary.Select(map.ToPixel).ToList() : null);
		bool[] array2 = (flag2 ? new bool[width] : null);
		double num7 = (num2 + num4) / 2.0;
		double num8 = (num3 + num5) / 2.0;
		double num9 = (num4 - num2) / 2.0;
		double num10 = (num5 - num3) / 2.0;
		for (int num11 = 0; num11 < height; num11++)
		{
			if (array2 != null)
			{
				PolygonFillGeometry.MaskRow(points, 0.0, (double)num11 + 0.5, 1.0, array2);
			}
			for (int num12 = 0; num12 < width; num12++)
			{
				if (array2 != null && !array2[num12])
				{
					continue;
				}
				PdfPoint pdfPoint = map.At(num12, num11);
				if (pdfPoint.X < num2 || pdfPoint.X > num4 || pdfPoint.Y < num3 || pdfPoint.Y > num5)
				{
					continue;
				}
				if (flag3)
				{
					double num13 = (pdfPoint.X - num7) / num9;
					double num14 = (pdfPoint.Y - num8) / num10;
					if (num13 * num13 + num14 * num14 > 1.0)
					{
						continue;
					}
				}
				byte fill = PdfContentOps.B(shape.FillColor);
				byte fill2 = PdfContentOps.G(shape.FillColor);
				byte fill3 = PdfContentOps.R(shape.FillColor);
				byte b = PdfContentOps.A(shape.FillColor);
				if (pattern != null)
				{
					int num15 = (int)Math.Floor((pdfPoint.X - pattern.Left) * pattern.PixelsPerPoint);
					int num16 = (int)Math.Floor((pdfPoint.Y - pattern.Top) * pattern.PixelsPerPoint);
					if (num15 < 0 || num16 < 0 || num15 >= pattern.Width || num16 >= pattern.Height)
					{
						continue;
					}
					int num17 = (num16 * pattern.Width + num15) * 4;
					fill = pattern.Pixels[num17];
					fill2 = pattern.Pixels[num17 + 1];
					fill3 = pattern.Pixels[num17 + 2];
					b = pattern.Pixels[num17 + 3];
				}
				byte b2 = (byte)Math.Clamp((int)Math.Round(num6 * (double)(int)b), 0, 255);
				if (b2 != 0)
				{
					int num18 = (num11 * width + num12) * 4;
					int num19 = ((sourceY + num11) * backdropWidth + sourceX + num12) * 4;
					array[num18] = Premultiply(backdrop[num19], fill, b2);
					array[num18 + 1] = Premultiply(backdrop[num19 + 1], fill2, b2);
					array[num18 + 2] = Premultiply(backdrop[num19 + 2], fill3, b2);
					array[num18 + 3] = b2;
					flag = true;
				}
			}
		}
		if (!flag)
		{
			return null;
		}
		return array;
	}

	private static byte Premultiply(byte backdrop, byte fill, byte alpha)
	{
		return (byte)Math.Clamp((int)Math.Round((double)(backdrop * fill * alpha) / 65025.0), 0, alpha);
	}
}
