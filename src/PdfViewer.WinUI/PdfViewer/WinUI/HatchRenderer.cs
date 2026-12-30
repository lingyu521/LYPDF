using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using Windows.UI;

namespace PdfViewer.WinUI;

internal static class HatchRenderer
{
	internal const int MaxRasterDim = 4096;

	internal const double MaxPxPerDip = 2.0;

	internal const int MaxVectorElements = 6000;

	private static bool unsupportedWarned;

	public static UIElement? Build(AnnotSpec s, double w, double h, double opacity, bool ellipseClip, double dpiScale)
	{
		if ((s.FillStyle == FillStyles.None && s.ExternalPattern == null) || !double.IsFinite(w) || !double.IsFinite(h) || w < 2.0 || h < 2.0)
		{
			return null;
		}
		HatchPattern hatchPattern = s.EffectiveHatchPattern;
		if (hatchPattern == null || hatchPattern.TileW <= 0f || hatchPattern.TileH <= 0f || hatchPattern.Elements.Count == 0)
		{
			return null;
		}
		double num = s.EffectiveFillScale * 1.3333333333333333;
		if (!double.IsFinite(num) || num <= 0.0)
		{
			return null;
		}
		if ((double)hatchPattern.TileW * num < 0.6)
		{
			return null;
		}
		bool clipPath = s.Type is "polygon" or "arc";
		if (!ellipseClip && !clipPath && HatchVector.EstimateGeomCount(hatchPattern, w, h, num) <= 6000)
		{
			try
			{
				var (result, num2) = HatchVector.Build(hatchPattern, s.HatchColor, 0u, opacity, num, s.FillLineWidth, (s.FillDotSize <= 0.0) ? 1.0 : s.FillDotSize, w, h, ellipseClip);
				if (num2 <= 6000)
				{
					return result;
				}
				Logger.Info($"[HATCH] pid={Environment.ProcessId} 图案 {s.FillStyle} 矢量元素数 {num2} > {6000} ⇒ 回落到位图");
			}
			catch (Exception ex)
			{
				Logger.Info($"[HATCH] pid={Environment.ProcessId} 图案 {s.FillStyle} 矢量路线异常 ⇒ 回落到位图：{ex.Message}");
			}
		}
		if (!double.IsFinite(dpiScale) || !(dpiScale > 0.0))
		{
			dpiScale = 1.0;
		}
		// The rasterizer needs a full pixel per tile on both axes, even at fit zoom.
		if (ellipseClip)
			dpiScale = Math.Max(dpiScale, 1.001 / (num * Math.Min(hatchPattern.TileW, hatchPattern.TileH)));
		double num3 = Math.Min(dpiScale, Math.Min(4096.0 / Math.Max(w, h), Math.Sqrt(4194304.0 / (w * h))));
		int num4 = (int)Math.Floor(w * num3);
		int num5 = (int)Math.Floor(h * num3);
		if (num4 < 1 || num5 < 1)
		{
			return null;
		}
		int num6 = Math.Max(num4, num5);
		if (num6 > 4096)
		{
			double num7 = 4096.0 / (double)num6;
			num3 *= num7;
			num4 = Math.Max(1, (int)Math.Round(w * num3));
			num5 = Math.Max(1, (int)Math.Round(h * num3));
		}
		double k = num * num3;
		double lwPx = HatchPatternOps.StrokeWidth(s.FillLineWidth, s.EffectiveFillScale) * 1.3333333333333333 * num3;
		double dot = ((s.FillDotSize <= 0.0) ? 1.0 : s.FillDotSize) * 1.3333333333333333 * num3;
		byte[] array = new byte[num4 * num5 * 4];
		// A primitive count cannot tell whether a line-only tile painted pixels.
		HatchRaster.DrawPattern(array, num4, num5, hatchPattern, k, lwPx, dot, ToColor(s.HatchColor), byte.MaxValue, false);
		if (ellipseClip) MainWindow.MaskOutsideEllipse(array, num4, num5);
		if (HatchRaster.HasUnsupportedElement(hatchPattern) && !unsupportedWarned)
		{
			unsupportedWarned = true;
			Logger.Info($"[HATCH] pid={Environment.ProcessId} 图案 {s.FillStyle} 含栅格化不支持的图元类型 ⇒ 该类图元不显示（矩形/多边形/线段/圆不受影响）");
		}
		if (clipPath && s.Pts.Count >= 3)
		{
			var boundary = s.Arc is { } arc
				? AnnotationArcGeometry.Sample(arc).Append(arc.Center).ToArray() : AnnotationCurveGeometry.Sample(s);
			double num8 = boundary.Min(p => p.X);
			double num9 = boundary.Min(p => p.Y);
			double pageWidth = boundary.Max(p => p.X) - num8;
			double pageHeight = boundary.Max(p => p.Y) - num9;
			PolygonFillGeometry.ClipBgra(array, num4, num5, boundary, num8, num9, pageWidth, pageHeight);
		}
		WriteableBitmap writeableBitmap = new WriteableBitmap(num4, num5);
		PixelWriter.Copy(writeableBitmap, array);
		// Clip again at display resolution so interpolation cannot bleed past a magnified edge.
		if (ellipseClip)
			return new Microsoft.UI.Xaml.Shapes.Ellipse
			{
				Width = w, Height = h, UseLayoutRounding = false, Opacity = opacity,
				Fill = new ImageBrush { ImageSource = writeableBitmap, Stretch = Stretch.Fill }
			};
		return new Image
		{
			Source = writeableBitmap,
			Width = w,
			Height = h,
			Stretch = Stretch.Fill,
			Opacity = opacity
		};
	}

	private static Color ToColor(uint argb)
	{
		return Color.FromArgb((byte)((argb >> 24) & 0xFF), (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
	}
}
