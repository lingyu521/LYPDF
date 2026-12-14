using System;
using System.Numerics;

namespace PdfViewer;

public static class RegionColorSelection
{
	public const double BoundaryTolerance = 0.0001;

	internal static bool TryMapToPdf(PdfRect region, PdfiumNative.FS_RECTF bounds, out PdfRect selection)
	{
		selection = default;
		if (!float.IsFinite(bounds.left) || !float.IsFinite(bounds.top) ||
			!float.IsFinite(bounds.right) || !float.IsFinite(bounds.bottom) ||
			bounds.right <= bounds.left || bounds.top <= bounds.bottom)
			return false;

		// PDF object coordinates point up. The selection is already independent of rotation.
		double left = bounds.left + region.X;
		double bottom = bounds.top - region.Y - region.Height;
		if (!double.IsFinite(left) || !double.IsFinite(bottom) ||
			!double.IsFinite(left + region.Width) || !double.IsFinite(bottom + region.Height) ||
			region.Width <= 0 || region.Height <= 0)
			return false;

		selection = new PdfRect(left, bottom, region.Width, region.Height);
		return true;
	}

	public static bool Matches(PdfRect bounds, Matrix3x2 ancestor, PdfRect selection, RegionColorMode mode)
	{
		if (!Enum.IsDefined(mode))
		{
			throw new ArgumentException("区域颜色选择模式无效。", "mode");
		}
		Span<double> span = stackalloc double[18]
		{
			bounds.X,
			bounds.Y,
			bounds.Width,
			bounds.Height,
			selection.X,
			selection.Y,
			selection.Width,
			selection.Height,
			bounds.X + bounds.Width,
			bounds.Y + bounds.Height,
			selection.X + selection.Width,
			selection.Y + selection.Height,
			ancestor.M11,
			ancestor.M12,
			ancestor.M21,
			ancestor.M22,
			ancestor.M31,
			ancestor.M32
		};
		for (int i = 0; i < span.Length; i++)
		{
			if (!double.IsFinite(span[i]))
			{
				throw new ArgumentException("区域颜色选择几何无效。");
			}
		}
		if (bounds.Width < 0.0 || bounds.Height < 0.0 || selection.Width <= 0.0 || selection.Height <= 0.0)
		{
			throw new ArgumentException("区域颜色选择几何无效。");
		}
		Span<PdfPoint> span2 = stackalloc PdfPoint[4]
		{
			new PdfPoint(bounds.X, bounds.Y),
			new PdfPoint(bounds.X + bounds.Width, bounds.Y),
			new PdfPoint(bounds.X, bounds.Y + bounds.Height),
			new PdfPoint(bounds.X + bounds.Width, bounds.Y + bounds.Height)
		};
		double num = double.PositiveInfinity;
		double num2 = double.NegativeInfinity;
		double num3 = double.PositiveInfinity;
		double num4 = double.NegativeInfinity;
		Span<PdfPoint> span3 = span2;
		for (int i = 0; i < span3.Length; i++)
		{
			PdfPoint pdfPoint = span3[i];
			double num5 = pdfPoint.X * (double)ancestor.M11 + pdfPoint.Y * (double)ancestor.M21 + (double)ancestor.M31;
			double num6 = pdfPoint.X * (double)ancestor.M12 + pdfPoint.Y * (double)ancestor.M22 + (double)ancestor.M32;
			if (!double.IsFinite(num5) || !double.IsFinite(num6))
			{
				throw new ArgumentException("区域颜色选择几何无效。");
			}
			num = Math.Min(num, num5);
			num2 = Math.Max(num2, num5);
			num3 = Math.Min(num3, num6);
			num4 = Math.Max(num4, num6);
		}
		if (mode == RegionColorMode.TouchingObjects)
		{
			if (num <= selection.X + selection.Width && num2 >= selection.X && num3 <= selection.Y + selection.Height)
			{
				return num4 >= selection.Y;
			}
			return false;
		}
		if (num >= selection.X - 0.0001 && num2 <= selection.X + selection.Width + 0.0001 && num3 >= selection.Y - 0.0001)
		{
			return num4 <= selection.Y + selection.Height + 0.0001;
		}
		return false;
	}
}
