using System;

namespace PdfViewer.Annotations;

public static class RasterBudget
{
	public const int MaxPixels = 4194304;

	public static (int Width, int Height, double Scale) Resolve(double widthPt, double heightPt, double dpi = 300.0)
	{
		if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0.0 || heightPt <= 0.0)
		{
			throw new ArgumentOutOfRangeException("widthPt");
		}
		double val = Math.Min(dpi / 72.0, 8192.0 / Math.Max(widthPt, heightPt));
		val = Math.Min(val, Math.Sqrt(4194304.0 / (widthPt * heightPt)));
		int item = Math.Max(1, (int)Math.Floor(widthPt * val));
		int item2 = Math.Max(1, (int)Math.Floor(heightPt * val));
		return (Width: item, Height: item2, Scale: val);
	}
}
