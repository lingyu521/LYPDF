using System;

namespace PdfViewer;

public static class OverlayTiles
{
	public const double Tile = 1024.0;

	public const double PdfiumMaxDim = 8192.0;

	public const double TileThresholdPx = 2048.0;

	public static double CsOf(double zoom)
	{
		return zoom * 96.0 / 72.0;
	}

	public static bool NeedTiles(double pageWpt, double pageHpt, double zoom, int rotation, double thresholdPx = 2048.0)
	{
		bool flag = (rotation % 360 + 360) % 360 / 90 % 2 == 1;
		double num = (flag ? pageHpt : pageWpt);
		double num2 = (flag ? pageWpt : pageHpt);
		if (num <= 0.0 || num2 <= 0.0 || zoom <= 0.0)
		{
			return false;
		}
		return Math.Max(num, num2) / 72.0 * 96.0 * zoom > thresholdPx;
	}

	public static (double W, double H) CanvasDip((double W, double H) sizeA, double zoomA, (double W, double H) sizeB, double zoomB, int rotation = 0)
	{
		double num = CsOf(zoomA);
		double num2 = CsOf(zoomB);
		double num3 = Math.Max(sizeA.W * num, sizeB.W * num2);
		double num4 = Math.Max(sizeA.H * num, sizeB.H * num2);
		if ((rotation % 360 + 360) % 360 / 90 % 2 != 1)
		{
			return (W: num3, H: num4);
		}
		return (W: num4, H: num3);
	}

	public static OverlayLayerRect MapToLayer(double dipX, double dipY, double dipW, double dipH, double offX, double offY, double layerDipW, double layerDipH, double padDip)
	{
		double num = dipX - offX;
		double num2 = dipY - offY;
		double num3 = num - padDip;
		double num4 = num2 - padDip;
		double num5 = dipW + 2.0 * padDip;
		double num6 = dipH + 2.0 * padDip;
		double num7 = Math.Max(0.0, num3);
		double num8 = Math.Max(0.0, num4);
		double num9 = Math.Min(layerDipW, num3 + num5);
		double num10 = Math.Min(layerDipH, num4 + num6);
		if (num9 - num7 <= 1E-06 || num10 - num8 <= 1E-06)
		{
			return OverlayLayerRect.None;
		}
		return new OverlayLayerRect(num7, num8, num9 - num7, num10 - num8, num - num7, num2 - num8, empty: false);
	}

	public static (double X, double Y, double W, double H) LayerDipToPdf(OverlayLayerRect r, double layerHpt, double cs)
	{
		if (r.Empty || cs <= 0.0)
		{
			return (X: 0.0, Y: 0.0, W: 0.0, H: 0.0);
		}
		double item = r.X / cs;
		double item2 = r.W / cs;
		double item3 = r.H / cs;
		double item4 = layerHpt - (r.Y + r.H) / cs;
		return (X: item, Y: item4, W: item2, H: item3);
	}

	public static bool MapToLayerPx(double dipX, double dipY, double dipW, double dipH, double offX, double offY, double layerWpt, double layerHpt, double rdpi, double dpiScale, int padPx, out double srcX, out double srcY, out double srcW, out double srcH, out int padLpx, out int padTpx)
	{
		srcX = (srcY = (srcW = (srcH = 0.0)));
		padLpx = (padTpx = 0);
		if (rdpi <= 0.0 || dpiScale <= 0.0 || layerWpt <= 0.0 || layerHpt <= 0.0)
		{
			return false;
		}
		int num = (int)Math.Round((dipX - offX) * dpiScale);
		int num2 = (int)Math.Round((dipY - offY) * dpiScale);
		int num3 = (int)Math.Round(dipW * dpiScale);
		int num4 = (int)Math.Round(dipH * dpiScale);
		if (num3 <= 0 || num4 <= 0)
		{
			return false;
		}
		int val = (int)Math.Ceiling(layerWpt / 72.0 * rdpi);
		int val2 = (int)Math.Ceiling(layerHpt / 72.0 * rdpi);
		int num5 = Math.Max(0, num - padPx);
		int num6 = Math.Max(0, num2 - padPx);
		int num7 = Math.Min(val, num + num3 + padPx);
		int num8 = Math.Min(val2, num2 + num4 + padPx);
		if (num7 <= num5 || num8 <= num6)
		{
			return false;
		}
		double num9 = 72.0 / rdpi;
		srcX = ((double)num5 + 1E-06) * num9;
		srcW = Math.Max(num9, ((double)(num7 - num5) - 1E-06) * num9);
		srcH = Math.Max(num9, ((double)(num8 - num6) - 1E-06) * num9);
		srcY = layerHpt - (double)num8 * num9;
		padLpx = num - num5;
		padTpx = num2 - num6;
		return true;
	}

	public static byte[] PrepareInk(byte[]? px, int extW, int extH, int padL, int padT, int outW, int outH, int radiusPx)
	{
		if (px == null || extW <= 0 || extH <= 0 || outW <= 0 || outH <= 0)
		{
			return new byte[Math.Max(0, outW) * Math.Max(0, outH)];
		}
		if (px.Length < extW * extH * 4)
		{
			return new byte[outW * outH];
		}
		return DilateCrop(OverlayCompositor.ExtractInk(px, extW, extH), extW, extH, padL, padT, outW, outH, radiusPx);
	}

	public static byte[] DilateCrop(byte[]? extInk, int extW, int extH, int padL, int padT, int outW, int outH, int radiusPx)
	{
		byte[] array = new byte[Math.Max(0, outW) * Math.Max(0, outH)];
		if (extInk == null || extW <= 0 || extH <= 0 || outW <= 0 || outH <= 0)
		{
			return array;
		}
		byte[] src = ((radiusPx > 0) ? OverlayCompositor.Dilate(extInk, extW, extH, radiusPx) : extInk);
		int num = Math.Max(0, padL);
		int num2 = Math.Max(0, padT);
		int num3 = Math.Max(0, -padL);
		int num4 = Math.Max(0, -padT);
		int num5 = Math.Min(outW - num3, extW - num);
		int num6 = Math.Min(outH - num4, extH - num2);
		if (num5 <= 0 || num6 <= 0)
		{
			return array;
		}
		for (int i = 0; i < num6; i++)
		{
			Buffer.BlockCopy(src, (num2 + i) * extW + num, array, (num4 + i) * outW + num3, num5);
		}
		return array;
	}
}
