using System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using Windows.Foundation;
using Windows.UI;

namespace PdfViewer.WinUI;

internal static class HatchVector
{
	internal static (Canvas canvas, int geomCount) Build(HatchPattern p, uint fg, uint bg, double opacity, double k, double lineWidth, double dotSize, double w, double h, bool ellipseClip)
	{
		Canvas canvas = new Canvas();
		SolidColorBrush solidColorBrush = new SolidColorBrush(ToColor(fg))
		{
			Opacity = opacity
		};
		double strokeThickness = HatchPatternOps.StrokeWidth(lineWidth, k);
		double num = (double)p.TileW * k;
		double num2 = (double)p.TileH * k;
		double num3 = Math.Max(num, num2) * 2.0 + lineWidth * k * 2.0;
		GeometryGroup geometryGroup = new GeometryGroup();
		GeometryGroup geometryGroup2 = new GeometryGroup();
		int num4 = 0;
		if (PdfContentOps.A(bg) > 0)
		{
			Geometry data = (ellipseClip ? ((Geometry)new EllipseGeometry
			{
				Center = new Point(w / 2.0, h / 2.0),
				RadiusX = w / 2.0,
				RadiusY = h / 2.0
			}) : ((Geometry)new RectangleGeometry
			{
				Rect = new Rect(0.0, 0.0, w, h)
			}));
			canvas.Children.Add(new Path
			{
				Data = data,
				Fill = new SolidColorBrush(ToColor(bg))
				{
					Opacity = opacity
				}
			});
		}
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				double num5 = (double)hatchLine.X1 * k;
				double num6 = (double)(p.TileH - hatchLine.Y1) * k;
				double num7 = (double)hatchLine.X2 * k;
				double num8 = (double)(p.TileH - hatchLine.Y2) * k;
				bool num9 = Math.Abs(num8 - num6) < 0.0001 && Math.Abs(num7 - num5) >= num - 0.0001;
				bool flag = Math.Abs(num7 - num5) < 0.0001 && Math.Abs(num8 - num6) >= num2 - 0.0001;
				bool flag2 = Math.Abs(num7 - num5) >= num - 0.0001 && Math.Abs(num8 - num6) >= num2 - 0.0001;
				if (num9)
				{
					double num10 = num6;
					int num11 = (int)Math.Floor((0.0 - num10) / num2);
					int num12 = (int)Math.Ceiling((h - num10) / num2);
					for (int i = num11; i <= num12; i++)
					{
						double y = num10 + (double)i * num2;
						geometryGroup.Children.Add(new LineGeometry
						{
							StartPoint = new Point(0.0 - num3, y),
							EndPoint = new Point(w + num3, y)
						});
						num4++;
					}
					continue;
				}
				if (flag)
				{
					double num13 = num5;
					int num14 = (int)Math.Floor((0.0 - num13) / num);
					int num15 = (int)Math.Ceiling((w - num13) / num);
					for (int j = num14; j <= num15; j++)
					{
						double x = num13 + (double)j * num;
						geometryGroup.Children.Add(new LineGeometry
						{
							StartPoint = new Point(x, 0.0 - num3),
							EndPoint = new Point(x, h + num3)
						});
						num4++;
					}
					continue;
				}
				if (flag2)
				{
					double num16 = (num8 - num6) / (num7 - num5);
					double num17 = num6 - num16 * num5;
					double num18 = ((num16 > 0.0) ? (0.0 - w) : 0.0);
					double num19 = ((num16 > 0.0) ? h : (h + w));
					int num20 = (int)Math.Floor((num18 - num17) / num);
					int num21 = (int)Math.Ceiling((num19 - num17) / num);
					for (int l = num20; l <= num21; l++)
					{
						double num22 = num17 + (double)l * num;
						double num23 = 0.0 - num3;
						double num24 = w + num3;
						double y2 = num16 * num23 + num22;
						double y3 = num16 * num24 + num22;
						geometryGroup.Children.Add(new LineGeometry
						{
							StartPoint = new Point(num23, y2),
							EndPoint = new Point(num24, y3)
						});
						num4++;
					}
					continue;
				}
				for (double num25 = 0.0 - num2; num25 < h + num2; num25 += num2)
				{
					for (double num26 = 0.0 - num; num26 < w + num; num26 += num)
					{
						geometryGroup.Children.Add(new LineGeometry
						{
							StartPoint = new Point(num26 + num5, num25 + num6),
							EndPoint = new Point(num26 + num7, num25 + num8)
						});
						num4++;
					}
				}
				continue;
			}
			for (double num27 = 0.0 - num2; num27 < h + num2; num27 += num2)
			{
				for (double num28 = 0.0 - num; num28 < w + num; num28 += num)
				{
					num4 += AppendGeometry(geometryGroup2, geometryGroup, element, p, k, dotSize, num28, num27);
				}
			}
		}
		int num29 = 0;
		if (geometryGroup.Children.Count > 0)
		{
			canvas.Children.Add(new Path
			{
				Data = geometryGroup,
				Stroke = solidColorBrush,
				StrokeThickness = strokeThickness
			});
			num29++;
		}
		if (geometryGroup2.Children.Count > 0)
		{
			canvas.Children.Add(new Path
			{
				Data = geometryGroup2,
				Fill = solidColorBrush
			});
			num29++;
		}
		canvas.Clip = new RectangleGeometry
		{
			Rect = new Rect(0.0, 0.0, w, h)
		};
		return (canvas: canvas, geomCount: num4);
	}

	internal static int EstimateGeomCount(HatchPattern p, double w, double h, double k)
	{
		double num = (double)p.TileW * k;
		double num2 = (double)p.TileH * k;
		if (num < 1E-06 || num2 < 1E-06)
		{
			return int.MaxValue;
		}
		long num3 = (long)Math.Ceiling((w + num) / num) + 1;
		long num4 = (long)Math.Ceiling((h + num2) / num2) + 1;
		long num5 = 0L;
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				double num6 = (double)hatchLine.X1 * k;
				double num7 = (double)(p.TileH - hatchLine.Y1) * k;
				double num8 = (double)hatchLine.X2 * k;
				double num9 = (double)(p.TileH - hatchLine.Y2) * k;
				bool num10 = Math.Abs(num9 - num7) < 0.0001 && Math.Abs(num8 - num6) >= num - 0.0001;
				bool flag = Math.Abs(num8 - num6) < 0.0001 && Math.Abs(num9 - num7) >= num2 - 0.0001;
				bool flag2 = Math.Abs(num8 - num6) >= num - 0.0001 && Math.Abs(num9 - num7) >= num2 - 0.0001;
				if (num10)
				{
					num5 += (long)Math.Ceiling(h / num2) + 2;
				}
				else if (flag)
				{
					num5 += (long)Math.Ceiling(w / num) + 2;
				}
				else
				{
					num5 = ((!flag2) ? (num5 + num3 * num4) : (num5 + ((long)Math.Ceiling((w + h) / num) + 2)));
				}
			}
			else
			{
				num5 += num3 * num4;
			}
			if (num5 > 1073741823)
			{
				return int.MaxValue;
			}
		}
		return (int)Math.Min(num5, 2147483647L);
	}

	private static int AppendGeometry(GeometryGroup fillGroup, GeometryGroup strokeGroup, HatchElement el, HatchPattern p, double k, double dotSize, double ox, double oy)
	{
		if (!(el is HatchCircle hatchCircle))
		{
			if (!(el is HatchEllipse hatchEllipse))
			{
				if (!(el is HatchPolygon hatchPolygon))
				{
					if (el is HatchBezier hatchBezier)
					{
						PathFigure pathFigure = new PathFigure
						{
							IsClosed = false,
							IsFilled = false
						};
						pathFigure.StartPoint = new Point(ox + (double)hatchBezier.X0 * k, oy + (double)(p.TileH - hatchBezier.Y0) * k);
						pathFigure.Segments.Add(new BezierSegment
						{
							Point1 = new Point(ox + (double)hatchBezier.C1x * k, oy + (double)(p.TileH - hatchBezier.C1y) * k),
							Point2 = new Point(ox + (double)hatchBezier.C2x * k, oy + (double)(p.TileH - hatchBezier.C2y) * k),
							Point3 = new Point(ox + (double)hatchBezier.X3 * k, oy + (double)(p.TileH - hatchBezier.Y3) * k)
						});
						PathGeometry pathGeometry = new PathGeometry();
						pathGeometry.Figures.Add(pathFigure);
						strokeGroup.Children.Add(pathGeometry);
						return 1;
					}
					return 0;
				}
				if (hatchPolygon.Pts.Length < 4)
				{
					return 0;
				}
				PathFigure pathFigure2 = new PathFigure
				{
					IsClosed = true,
					IsFilled = true
				};
				pathFigure2.StartPoint = new Point(ox + (double)hatchPolygon.Pts[0] * k, oy + (double)(p.TileH - hatchPolygon.Pts[1]) * k);
				for (int i = 2; i + 1 < hatchPolygon.Pts.Length; i += 2)
				{
					pathFigure2.Segments.Add(new LineSegment
					{
						Point = new Point(ox + (double)hatchPolygon.Pts[i] * k, oy + (double)(p.TileH - hatchPolygon.Pts[i + 1]) * k)
					});
				}
				PathGeometry pathGeometry2 = new PathGeometry();
				pathGeometry2.Figures.Add(pathFigure2);
				fillGroup.Children.Add(pathGeometry2);
				return 1;
			}
			double radiusX = (double)hatchEllipse.Rx * k;
			double radiusY = (double)hatchEllipse.Ry * k;
			Point center = new Point(ox + (double)hatchEllipse.Cx * k, oy + (double)(p.TileH - hatchEllipse.Cy) * k);
			int num = 0;
			if (hatchEllipse.Fill)
			{
				fillGroup.Children.Add(new EllipseGeometry
				{
					Center = center,
					RadiusX = radiusX,
					RadiusY = radiusY
				});
				num++;
			}
			if (hatchEllipse.Stroke)
			{
				strokeGroup.Children.Add(new EllipseGeometry
				{
					Center = center,
					RadiusX = radiusX,
					RadiusY = radiusY
				});
				num++;
			}
			return num;
		}
		double num2 = (double)hatchCircle.R * dotSize * 1.3333333333333333;
		fillGroup.Children.Add(new EllipseGeometry
		{
			Center = new Point(ox + (double)hatchCircle.Cx * k, oy + (double)(p.TileH - hatchCircle.Cy) * k),
			RadiusX = num2,
			RadiusY = num2
		});
		return 1;
	}

	private static Color ToColor(uint argb)
	{
		return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
	}
}
