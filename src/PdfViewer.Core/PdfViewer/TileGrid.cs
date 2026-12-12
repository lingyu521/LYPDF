using System;
using System.Collections.Generic;

namespace PdfViewer;

public static class TileGrid
{
	public const double Tile = 1024.0;

	public static List<TileSpec> ComputeNeeded(double fullW, double fullH, double viewportW, double viewportH, double hOffset, double vOffset, double pageWpt, double pageHpt, double zoom, int rotation, int prefetchRings = 0, double bufferFrac = 0.5, double? tileSize = null)
	{
		List<TileSpec> list = new List<TileSpec>();
		if (fullW <= 0.0 || fullH <= 0.0 || zoom <= 0.0)
		{
			return list;
		}
		double num = ((tileSize.HasValue && tileSize.Value > 1.0) ? tileSize.Value : 1024.0);
		PdfRect pdfRect = RenderMath.ComputeVisibleRegionDip(fullW, fullH, viewportW, viewportH, hOffset, vOffset, bufferFrac);
		if (prefetchRings > 0)
		{
			double num2 = (double)prefetchRings * num;
			pdfRect = new PdfRect(pdfRect.X - num2, pdfRect.Y - num2, pdfRect.Width + 2.0 * num2, pdfRect.Height + 2.0 * num2);
		}
		int num3 = Math.Max(0, (int)Math.Floor(pdfRect.X / num));
		int num4 = Math.Max(0, (int)Math.Floor(pdfRect.Y / num));
		int val = (int)Math.Floor((fullW - 1.0) / num);
		int val2 = (int)Math.Floor((fullH - 1.0) / num);
		int num5 = Math.Min(val, (int)Math.Floor((pdfRect.X + pdfRect.Width - 1.0) / num));
		int num6 = Math.Min(val2, (int)Math.Floor((pdfRect.Y + pdfRect.Height - 1.0) / num));
		if (num5 < num3 || num6 < num4)
		{
			return list;
		}
		double num7 = zoom * 96.0 / 72.0;
		for (int i = num4; i <= num6; i++)
		{
			for (int j = num3; j <= num5; j++)
			{
				double num8 = (double)j * num;
				double num9 = (double)i * num;
				double num10 = Math.Min(num, fullW - num8);
				double num11 = Math.Min(num, fullH - num9);
				double pdfX = 0.0;
				double pdfY = 0.0;
				double pdfW = 0.0;
				double pdfH = 0.0;
				if (rotation == 0)
				{
					pdfX = num8 / num7;
					pdfY = pageHpt - (num9 + num11) / num7;
					pdfW = num10 / num7;
					pdfH = num11 / num7;
				}
				list.Add(new TileSpec(j, i, num8, num9, num10, num11, pdfX, pdfY, pdfW, pdfH));
			}
		}
		double vcx = hOffset + viewportW / 2.0;
		double vcy = vOffset + viewportH / 2.0;
		list.Sort((TileSpec a, TileSpec b) =>
		{
			double num12 = CenterDistSq(a, vcx, vcy);
			double value = CenterDistSq(b, vcx, vcy);
			return num12.CompareTo(value);
		});
		return list;
	}

	public static List<TileSpec> MergePriority(List<TileSpec> first, List<TileSpec> all)
	{
		HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
		List<TileSpec> list = new List<TileSpec>(all.Count);
		foreach (TileSpec item in first)
		{
			if (hashSet.Add((item.Col, item.Row)))
			{
				list.Add(item);
			}
		}
		foreach (TileSpec item2 in all)
		{
			if (hashSet.Add((item2.Col, item2.Row)))
			{
				list.Add(item2);
			}
		}
		return list;
	}

	private static double CenterDistSq(TileSpec t, double cx, double cy)
	{
		double num = t.DipX + t.DipW / 2.0;
		double num2 = t.DipY + t.DipH / 2.0;
		double num3 = num - cx;
		double num4 = num2 - cy;
		return num3 * num3 + num4 * num4;
	}
}
