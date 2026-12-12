using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Ocr;

public static class DrawingFrameRegistration
{
	public static PdfPoint? FindCorner(OcrBitmap bitmap, PdfRect displayWindow, double minimumVerticalFraction = 0.65)
	{
		int w = bitmap.Width;
		int height = bitmap.Height;
		bool flag = w < 30 || height < 30 || bitmap.Bgra.LongLength != (long)w * (long)height * 4;
		if (!flag)
		{
			bool flag2 = ((minimumVerticalFraction < 0.2 || minimumVerticalFraction > 1.0));
			flag = flag2;
		}
		if (flag)
		{
			return null;
		}
		int num = -1;
		int num2 = -1;
		int num3 = w - 2;
		while ((double)num3 >= (double)w * 0.65)
		{
			if (!((double)Run(vertical: true, num3, height) < (double)height * minimumVerticalFraction))
			{
				List<int> list = new List<int>();
				int num4 = -10;
				for (int i = 12; i < height - 1; i++)
				{
					if (!Dark(num3, i) || !Dark(num3, i - 5) || !Dark(num3, i - 10))
					{
						continue;
					}
					int num5 = 0;
					int num6 = (int)((double)w * 0.35);
					for (int j = num3 - num6; j <= num3; j++)
					{
						if (Dark(j, i))
						{
							num5++;
						}
					}
					if (!((double)num5 < (double)num6 * 0.93))
					{
						if (i - num4 > 3)
						{
							list.Add(i);
						}
						else if (list.Count > 0)
						{
							list[list.Count - 1] = i;
						}
						num4 = i;
					}
				}
				if (list.Count >= 3)
				{
					if (!((double)list[list.Count - 1] < (double)height * 0.65))
					{
						num = num3;
						num2 = list[list.Count - 1];
						break;
					}
				}
			}
			num3--;
		}
		if (num < 0 || num2 < 0)
		{
			return null;
		}
		bool flag3 = false;
		for (int k = -2; k <= 2; k++)
		{
			for (int l = -2; l <= 2; l++)
			{
				if (num + l >= 0 && num + l < w && num2 + k >= 0 && num2 + k < height && Dark(num + l, num2 + k))
				{
					flag3 = true;
				}
			}
		}
		if (!flag3)
		{
			return null;
		}
		return new PdfPoint(displayWindow.X + (double)num * displayWindow.Width / (double)w, displayWindow.Y + (double)num2 * displayWindow.Height / (double)height);
		bool Dark(int x, int y)
		{
			int num7 = (y * w + x) * 4;
			if (bitmap.Bgra[num7] < 225 && bitmap.Bgra[num7 + 1] < 225)
			{
				return bitmap.Bgra[num7 + 2] < 225;
			}
			return false;
		}
		int Run(bool vertical, int fixedAt, int length)
		{
			int num7 = 0;
			int num8 = 0;
			int num9 = -10;
			for (int m = 0; m < length; m++)
			{
				if (vertical ? Dark(fixedAt, m) : Dark(m, fixedAt))
				{
					if (m - num9 > 3)
					{
						num8 = m;
					}
					num9 = m;
					num7 = Math.Max(num7, m - num8 + 1);
				}
			}
			return num7;
		}
	}

	public static PdfRect SearchWindow(RegionBookmarkPage page)
	{
		double num = Math.Min(450.0, page.DisplayWidth);
		double num2 = Math.Min(260.0, page.DisplayHeight);
		return new PdfRect(page.DisplayWidth - num, page.DisplayHeight - num2, num, num2);
	}

	public static bool TryCorrect(PdfRect mapped, RegionBookmarkPage reference, RegionBookmarkPage target, PdfPoint referenceCorner, PdfPoint targetCorner, bool scaleWithPage, out PdfRect corrected)
	{
		if (!reference.IsValid || !target.IsValid || !new double[4] { referenceCorner.X, referenceCorner.Y, targetCorner.X, targetCorner.Y }.All(double.IsFinite))
		{
			corrected = default;
			return false;
		}
		double num = (scaleWithPage ? (target.DisplayWidth / reference.DisplayWidth) : 1.0);
		double num2 = (scaleWithPage ? (target.DisplayHeight / reference.DisplayHeight) : 1.0);
		double num3 = targetCorner.X - (target.DisplayWidth + (referenceCorner.X - reference.DisplayWidth) * num);
		double num4 = targetCorner.Y - (target.DisplayHeight + (referenceCorner.Y - reference.DisplayHeight) * num2);
		PdfRect pdfRect = RegionBookmarkLayout.ToDisplay(mapped, target);
		corrected = default;
		double num5 = Math.Min(72.0, Math.Min(target.DisplayWidth, target.DisplayHeight) * 0.1);
		if (Math.Abs(num3) > num5 || Math.Abs(num4) > num5 || pdfRect.X + num3 < 0.0 || pdfRect.Y + num4 < 0.0 || pdfRect.X + pdfRect.Width + num3 > target.DisplayWidth || pdfRect.Y + pdfRect.Height + num4 > target.DisplayHeight)
		{
			return false;
		}
		corrected = RegionBookmarkLayout.FromDisplay(new PdfRect(pdfRect.X + num3, pdfRect.Y + num4, pdfRect.Width, pdfRect.Height), target);
		return true;
	}
}
