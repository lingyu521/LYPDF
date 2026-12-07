using System;

namespace PdfViewer;

public static class ViewportZoomMath
{
	public const double BaseDpi = 96.0;

	public const double PtPerInch = 72.0;

	public const double DipPerInch = 96.0;

	public const double DipPerPt = 1.3333333333333333;

	public static double PtToDip(double pt)
	{
		return pt * 1.3333333333333333;
	}

	public static double DipToPt(double dip)
	{
		return dip / 1.3333333333333333;
	}

	public static double AnchorPreservingOffset(double offsetBefore, double anchorInViewport, double zoomRatio, double contentSizeNew, double viewportSize)
	{
		double value = (offsetBefore + anchorInViewport) * zoomRatio - anchorInViewport;
		double max = Math.Max(0.0, contentSizeNew - viewportSize);
		return Math.Clamp(value, 0.0, max);
	}

	public static (double OffsetX, double OffsetY) AnchorPreservingOffsets(double offsetXBefore, double offsetYBefore, double anchorXInViewport, double anchorYInViewport, double zoomRatio, double contentWidthNew, double contentHeightNew, double viewportWidth, double viewportHeight)
	{
		return (OffsetX: AnchorPreservingOffset(offsetXBefore, anchorXInViewport, zoomRatio, contentWidthNew, viewportWidth), OffsetY: AnchorPreservingOffset(offsetYBefore, anchorYInViewport, zoomRatio, contentHeightNew, viewportHeight));
	}

	public static double FitZoom(double pageWidthPt, double pageHeightPt, double viewportWidth, double viewportHeight, bool wholePage, double paddingDip = 0.0, double min = 0.05, double max = 16.0)
	{
		if (!TryFitZoom(pageWidthPt, pageHeightPt, viewportWidth, viewportHeight, wholePage, paddingDip, min, max, out var zoom))
		{
			return min;
		}
		return zoom;
	}

	public static bool TryFitZoom(double pageWidthPt, double pageHeightPt, double viewportWidth, double viewportHeight, bool wholePage, double paddingDip, double min, double max, out double zoom)
	{
		zoom = min;
		if (pageWidthPt <= 0.0 || pageHeightPt <= 0.0)
		{
			return false;
		}
		double num = viewportWidth - paddingDip * 2.0;
		double num2 = viewportHeight - paddingDip * 2.0;
		if (num <= 0.0 || num2 <= 0.0)
		{
			return false;
		}
		double num3 = PtToDip(pageWidthPt);
		double num4 = PtToDip(pageHeightPt);
		if (num3 <= 0.0 || num4 <= 0.0)
		{
			return false;
		}
		double value = (wholePage ? Math.Min(num / num3, num2 / num4) : (num / num3));
		zoom = Math.Clamp(value, min, max);
		return true;
	}
}
