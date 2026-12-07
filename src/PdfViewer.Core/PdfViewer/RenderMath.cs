using System;

namespace PdfViewer;

public static class RenderMath
{
	public const double MinZoom = 0.05;

	public const double MaxZoom = 64.0;

	public const double WholePageBudget = 2048.0;

	public static double Clamp01(double v, double lo, double hi)
	{
		return Math.Max(lo, Math.Min(hi, v));
	}

	public static double ClampZoom(double z)
	{
		return Math.Max(0.05, Math.Min(64.0, z));
	}

	public static bool ShouldUseRegion(double baseWpt, double zoom, int rotation)
	{
		return baseWpt * zoom > 2048.0;
	}

	public static double RenderTier(double zoom)
	{
		if (!(zoom <= 1.0))
		{
			return Math.Ceiling(zoom);
		}
		return 1.0;
	}

	public static double TierScale(double zoom, double tier)
	{
		if (!(tier > 1E-06))
		{
			return 1.0;
		}
		return zoom / tier;
	}

	public static PdfRect ComputeVisibleRegionDip(double fullW, double fullH, double viewportW, double viewportH, double hOffset, double vOffset, double bufferFrac = 0.5)
	{
		if (viewportW < 2.0 || viewportH < 2.0 || fullW < 2.0 || fullH < 2.0)
		{
			return new PdfRect(0.0, 0.0, Math.Max(1.0, fullW), Math.Max(1.0, fullH));
		}
		double num = ((bufferFrac > 0.0) ? Math.Min(fullW, viewportW * bufferFrac) : 0.0);
		double num2 = ((bufferFrac > 0.0) ? Math.Min(fullH, viewportH * bufferFrac) : 0.0);
		double num3 = Clamp01(hOffset - num, 0.0, fullW);
		double num4 = Clamp01(vOffset - num2, 0.0, fullH);
		double num5 = Clamp01(hOffset + viewportW + num, 0.0, fullW);
		double num6 = Clamp01(vOffset + viewportH + num2, 0.0, fullH);
		return new PdfRect(num3, num4, Math.Max(1.0, num5 - num3), Math.Max(1.0, num6 - num4));
	}
}
