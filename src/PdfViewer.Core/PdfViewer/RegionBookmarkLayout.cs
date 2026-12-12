using System;
using System.Linq;

namespace PdfViewer;

public static class RegionBookmarkLayout
{
	private static PdfRect Transform(PdfRect rect, Func<double, double, (double X, double Y)> transform)
	{
		(double, double)[] source = new (double, double)[4]
		{
			transform(rect.X, rect.Y),
			transform(rect.X + rect.Width, rect.Y),
			transform(rect.X, rect.Y + rect.Height),
			transform(rect.X + rect.Width, rect.Y + rect.Height)
		};
		double num = source.Min(((double X, double Y) p) => p.X);
		double num2 = source.Min(((double X, double Y) p) => p.Y);
		return new PdfRect(num, num2, source.Max(((double X, double Y) p) => p.X) - num, source.Max(((double X, double Y) p) => p.Y) - num2);
	}

	public static PdfRect ToDisplay(PdfRect rect, RegionBookmarkPage page)
	{
		return Transform(rect, (double x, double y) => page.Turns switch
		{
			1 => (X: page.Height - y, Y: x), 
			2 => (X: page.Width - x, Y: page.Height - y), 
			3 => (X: y, Y: page.Width - x), 
			_ => (X: x, Y: y), 
		});
	}

	public static PdfRect FromDisplay(PdfRect rect, RegionBookmarkPage page)
	{
		return Transform(rect, (double x, double y) => page.Turns switch
		{
			1 => (X: y, Y: page.Height - x), 
			2 => (X: page.Width - x, Y: page.Height - y), 
			3 => (X: page.Width - y, Y: x), 
			_ => (X: x, Y: y), 
		});
	}

	public static bool TryMap(PdfRect region, RegionBookmarkPage reference, RegionBookmarkPage target, RegionBookmarkPlacement placement, out PdfRect mapped)
	{
		mapped = default;
		if (!reference.IsValid || !target.IsValid || !Enum.IsDefined(placement.Anchor) || !new double[4] { region.X, region.Y, region.Width, region.Height }.All(double.IsFinite) || region.Width <= 0.0 || region.Height <= 0.0)
		{
			return false;
		}
		PdfRect pdfRect = ToDisplay(region, reference);
		if (pdfRect.X < -0.1 || pdfRect.Y < -0.1 || pdfRect.X + pdfRect.Width > reference.DisplayWidth + 0.1 || pdfRect.Y + pdfRect.Height > reference.DisplayHeight + 0.1)
		{
			return false;
		}
		RegionBookmarkAnchor anchor = placement.Anchor;
		bool flag = ((anchor == RegionBookmarkAnchor.TopRight || anchor == RegionBookmarkAnchor.BottomRight));
		bool flag2 = flag;
		anchor = placement.Anchor;
		flag = (uint)(anchor - 2) <= 1u;
		bool flag3 = flag;
		double num = (placement.ScaleWithPage ? (target.DisplayWidth / reference.DisplayWidth) : 1.0);
		double num2 = (placement.ScaleWithPage ? (target.DisplayHeight / reference.DisplayHeight) : 1.0);
		double num3 = (flag2 ? target.DisplayWidth : 0.0) + (pdfRect.X - (flag2 ? reference.DisplayWidth : 0.0)) * num;
		double num4 = (flag3 ? target.DisplayHeight : 0.0) + (pdfRect.Y - (flag3 ? reference.DisplayHeight : 0.0)) * num2;
		double num5 = pdfRect.Width * num;
		double num6 = pdfRect.Height * num2;
		if (num3 < -0.1 || num4 < -0.1 || num3 + num5 > target.DisplayWidth + 0.1 || num4 + num6 > target.DisplayHeight + 0.1)
		{
			return false;
		}
		double num7 = Math.Clamp(num3, 0.0, target.DisplayWidth);
		double num8 = Math.Clamp(num4, 0.0, target.DisplayHeight);
		mapped = FromDisplay(new PdfRect(num7, num8, Math.Clamp(num3 + num5, 0.0, target.DisplayWidth) - num7, Math.Clamp(num4 + num6, 0.0, target.DisplayHeight) - num8), target);
		if (mapped.Width > 0.0)
		{
			return mapped.Height > 0.0;
		}
		return false;
	}
}
