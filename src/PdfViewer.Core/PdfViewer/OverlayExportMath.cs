using System;

namespace PdfViewer;

public static class OverlayExportMath
{
	public const double BaseDpi = 96.0;

	public const double MaxLongSidePx = 8000.0;

	public static (double Width, double Height) Canvas((double Width, double Height) a, (double Width, double Height) b, OverlayCompositor.AlignMode align, int rotation = 0)
	{
		double num = ((align == OverlayCompositor.AlignMode.Fit) ? Math.Min(a.Width / b.Width, a.Height / b.Height) : 1.0);
		double num2 = Math.Max(a.Width, b.Width * num);
		double num3 = Math.Max(a.Height, b.Height * num);
		if (Math.Abs(rotation) % 180 != 90)
		{
			return (Width: num2, Height: num3);
		}
		return (Width: num3, Height: num2);
	}

	public static double ZoomForDpi(int dpi)
	{
		return (double)dpi / 96.0;
	}

	public static double MaxZoomFor(double longSidePt)
	{
		if (!(longSidePt > 0.0))
		{
			return 1.0;
		}
		return 576000.0 / (96.0 * longSidePt);
	}

	public static double LongSidePx(double longSidePt, double zoom)
	{
		return longSidePt / 72.0 * 96.0 * zoom;
	}

	public static (double Zoom, double EffectiveDpi) Resolve(int dpi, double longSidePt)
	{
		double num = ZoomForDpi(dpi);
		double num2 = MaxZoomFor(longSidePt);
		if (num > num2)
		{
			num = num2;
		}
		return (Zoom: num, EffectiveDpi: num * 96.0);
	}
}
