using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PdfViewer;

public static class OverlayCompositor
{
	public enum AlignMode
	{
		Center,
		Fit,
		TopLeft
	}

	public enum DisplayMode
	{
		Blend = 0,
		Screen = 2
	}

	private sealed class LutEntry
	{
		public uint[] Table = Array.Empty<uint>();

		public string Key = "";
	}

	private static LutEntry? _lutCache;

	public static byte[] Tint(byte[] src, byte tr, byte tg, byte tb)
	{
		int num = src.Length;
		byte[] array = new byte[num];
		for (int i = 0; i < num; i += 4)
		{
			double num2 = (0.299 * (double)(int)src[i + 2] + 0.587 * (double)(int)src[i + 1] + 0.114 * (double)(int)src[i]) / 255.0;
			double num3 = 1.0 - num2;
			array[i] = (byte)Clamp((double)(int)tb * num3 + 255.0 * num2);
			array[i + 1] = (byte)Clamp((double)(int)tg * num3 + 255.0 * num2);
			array[i + 2] = (byte)Clamp((double)(int)tr * num3 + 255.0 * num2);
			array[i + 3] = byte.MaxValue;
		}
		return array;
	}

	public static byte[] ComposeMultiply(byte[] a, byte[] b)
	{
		int num = Math.Min(a.Length, b.Length);
		byte[] array = new byte[num];
		for (int i = 0; i < num; i += 4)
		{
			array[i] = (byte)(a[i] * b[i] / 255);
			array[i + 1] = (byte)(a[i + 1] * b[i + 1] / 255);
			array[i + 2] = (byte)(a[i + 2] * b[i + 2] / 255);
			array[i + 3] = byte.MaxValue;
		}
		return array;
	}

	public static byte[] ExtractInk(byte[] src, int w, int h)
	{
		int num = Math.Min(w * h, src.Length / 4);
		byte[] array = new byte[w * h];
		int num2 = 0;
		int num3 = 0;
		while (num2 < num)
		{
			double num4 = (0.299 * (double)(int)src[num3 + 2] + 0.587 * (double)(int)src[num3 + 1] + 0.114 * (double)(int)src[num3]) / 255.0;
			array[num2] = (byte)Clamp(255.0 * (1.0 - num4));
			num2++;
			num3 += 4;
		}
		return array;
	}

	public static byte[] Dilate(byte[] ink, int w, int h, int radius)
	{
		int num = w * h;
		if (radius <= 0 || w <= 0 || h <= 0 || ink.Length < num)
		{
			return (byte[])ink.Clone();
		}
		float[] array = new float[radius + 1];
		for (int i = 0; i <= radius; i++)
		{
			array[i] = (float)(radius + 1 - i) / (float)(radius + 1);
		}
		byte[] array2 = new byte[num];
		for (int j = 0; j < h; j++)
		{
			int num2 = j * w;
			for (int k = 0; k < w; k++)
			{
				int num3 = ink[num2 + k];
				if (num3 == 0)
				{
					continue;
				}
				int num4 = k - radius;
				if (num4 < 0)
				{
					num4 = 0;
				}
				int num5 = k + radius;
				if (num5 > w - 1)
				{
					num5 = w - 1;
				}
				for (int l = num4; l <= num5; l++)
				{
					byte b = (byte)((float)num3 * array[(l >= k) ? (l - k) : (k - l)] + 0.5f);
					if (b > array2[num2 + l])
					{
						array2[num2 + l] = b;
					}
				}
			}
		}
		byte[] array3 = new byte[num];
		for (int m = 0; m < h; m++)
		{
			int num6 = m * w;
			for (int n = 0; n < w; n++)
			{
				int num7 = array2[num6 + n];
				if (num7 == 0)
				{
					continue;
				}
				int num8 = m - radius;
				if (num8 < 0)
				{
					num8 = 0;
				}
				int num9 = m + radius;
				if (num9 > h - 1)
				{
					num9 = h - 1;
				}
				for (int num10 = num8; num10 <= num9; num10++)
				{
					byte b2 = (byte)((float)num7 * array[(num10 >= m) ? (num10 - m) : (m - num10)] + 0.5f);
					int num11 = num10 * w + n;
					if (b2 > array3[num11])
					{
						array3[num11] = b2;
					}
				}
			}
		}
		return array3;
	}

	private static uint[] BuildComposeLut(byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode)
	{
		string text = string.Concat((ReadOnlySpan<string?>)[
			((int)mode).ToString(), "|",
			trA.ToString(), ",", tgA.ToString(), ",",
			tbA.ToString(), "|", trB.ToString(), ",",
			tgB.ToString(), ",", tbB.ToString()
		]);
		LutEntry lutEntry = Volatile.Read(in _lutCache);
		if (lutEntry != null && string.Equals(text, lutEntry.Key, StringComparison.Ordinal))
		{
			return lutEntry.Table;
		}
		uint[] array = new uint[65536];
		for (int i = 0; i < 256; i++)
		{
			for (int j = 0; j < 256; j++)
			{
				double num2 = (double)i / 255.0;
				double num3 = (double)j / 255.0;
				double v;
				double v2;
				double v3;
				switch (mode)
				{
				case DisplayMode.Screen:
				{
					double num14 = num2 * num3;
					double num15 = num2 * (1.0 - num3);
					double num16 = num3 * (1.0 - num2);
					double num17 = (1.0 - num2) * (1.0 - num3);
					v = 255.0 * num17 + (double)(int)trA * num15 + (double)(int)trB * num16 + ((double)(trA + trB) - (double)(trA * trB) / 255.0) * num14;
					v2 = 255.0 * num17 + (double)(int)tgA * num15 + (double)(int)tgB * num16 + ((double)(tgA + tgB) - (double)(tgA * tgB) / 255.0) * num14;
					v3 = 255.0 * num17 + (double)(int)tbA * num15 + (double)(int)tbB * num16 + ((double)(tbA + tbB) - (double)(tbA * tbB) / 255.0) * num14;
					break;
				}
				default:
				{
					double num4 = (double)(int)trA * num2 + 255.0 * (1.0 - num2);
					double num5 = (double)(int)tgA * num2 + 255.0 * (1.0 - num2);
					double num6 = (double)(int)tbA * num2 + 255.0 * (1.0 - num2);
					double num7 = (double)(int)trB * num3 + 255.0 * (1.0 - num3);
					double num8 = (double)(int)tgB * num3 + 255.0 * (1.0 - num3);
					double num9 = (double)(int)tbB * num3 + 255.0 * (1.0 - num3);
					v = num4 * num7 / 255.0;
					v2 = num5 * num8 / 255.0;
					v3 = num6 * num9 / 255.0;
					break;
				}
				}
				array[(i << 8) | j] = (uint)((byte)Clamp(v3) | ((byte)Clamp(v2) << 8) | ((byte)Clamp(v) << 16) | -16777216);
			}
		}
		Volatile.Write(ref _lutCache, new LutEntry
		{
			Table = array,
			Key = text
		});
		return array;
	}

	public static byte[] Compose(byte[] inkA, byte[] inkB, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode)
	{
		int num = Math.Min(inkA.Length, inkB.Length);
		byte[] array = new byte[num * 4];
		uint[] array2 = BuildComposeLut(trA, tgA, tbA, trB, tgB, tbB, mode);
		int num2 = 0;
		int num3 = 0;
		while (num2 < num)
		{
			uint num4 = array2[(inkA[num2] << 8) | inkB[num2]];
			array[num3] = (byte)num4;
			array[num3 + 1] = (byte)(num4 >> 8);
			array[num3 + 2] = (byte)(num4 >> 16);
			array[num3 + 3] = byte.MaxValue;
			num2++;
			num3 += 4;
		}
		return array;
	}

	public static byte[] PlaceInk(byte[] ink, int w, int h, int W, int H, int offX, int offY)
	{
		byte[] array = new byte[W * H];
		int num = Math.Min(w, W - offX);
		int num2 = Math.Min(h, H - offY);
		if (offX < 0 || offY < 0 || num <= 0 || num2 <= 0)
		{
			return array;
		}
		for (int i = 0; i < num2; i++)
		{
			Buffer.BlockCopy(ink, i * w, array, (i + offY) * W + offX, num);
		}
		return array;
	}

	public static byte[]? ComposeLayers(RenderedBitmap ra, RenderedBitmap rb, AlignMode align, int radiusPx, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode, out int w, out int h)
	{
		w = 0;
		h = 0;
		if (ra.Pixels == null || rb.Pixels == null)
		{
			return null;
		}
		w = Math.Max(ra.Width, rb.Width);
		h = Math.Max(ra.Height, rb.Height);
		int offX = AlignOffset(w, ra.Width, align);
		int offY = AlignOffset(h, ra.Height, align);
		int offX2 = AlignOffset(w, rb.Width, align);
		int offY2 = AlignOffset(h, rb.Height, align);
		byte[] array = PlaceInk(ExtractInk(ra.Pixels, ra.Width, ra.Height), ra.Width, ra.Height, w, h, offX, offY);
		byte[] array2 = PlaceInk(ExtractInk(rb.Pixels, rb.Width, rb.Height), rb.Width, rb.Height, w, h, offX2, offY2);
		if (radiusPx > 0)
		{
			array = Dilate(array, w, h, radiusPx);
			array2 = Dilate(array2, w, h, radiusPx);
		}
		return Compose(array, array2, trA, tgA, tbA, trB, tgB, tbB, mode);
	}

	public static byte[]? ComposeLayersInk(byte[]? inkA, int wA, int hA, byte[]? inkB, int wB, int hB, AlignMode align, int radiusPx, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode, out int w, out int h)
	{
		w = 0;
		h = 0;
		if (inkA == null || inkB == null)
		{
			return null;
		}
		w = Math.Max(wA, wB);
		h = Math.Max(hA, hB);
		int offX = AlignOffset(w, wA, align);
		int offY = AlignOffset(h, hA, align);
		int offX2 = AlignOffset(w, wB, align);
		int offY2 = AlignOffset(h, hB, align);
		byte[] array = PlaceInk(inkA, wA, hA, w, h, offX, offY);
		byte[] array2 = PlaceInk(inkB, wB, hB, w, h, offX2, offY2);
		if (radiusPx > 0)
		{
			array = Dilate(array, w, h, radiusPx);
			array2 = Dilate(array2, w, h, radiusPx);
		}
		return Compose(array, array2, trA, tgA, tbA, trB, tgB, tbB, mode);
	}

	public static int AlignOffset(int total, int size, AlignMode align)
	{
		if (align != AlignMode.TopLeft)
		{
			return Math.Max(0, (total - size) / 2);
		}
		return 0;
	}

	public static byte[]? ComposeLayersCached(Func<RenderedBitmap> renderA, Func<RenderedBitmap> renderB, AlignMode align, int radiusPx, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode, OverlayInkCache? cache, string? cacheKey, out int w, out int h)
	{
		w = 0;
		h = 0;
		if (cache != null && cacheKey != null && cache.TryGet(cacheKey, out byte[] a, out byte[] b, out int w2, out int h2))
		{
			w = w2;
			h = h2;
			return Compose(a, b, trA, tgA, tbA, trB, tgB, tbB, mode);
		}
		RenderedBitmap renderedBitmap = renderA();
		RenderedBitmap renderedBitmap2 = renderB();
		if (renderedBitmap.Pixels == null || renderedBitmap2.Pixels == null)
		{
			return null;
		}
		w = Math.Max(renderedBitmap.Width, renderedBitmap2.Width);
		h = Math.Max(renderedBitmap.Height, renderedBitmap2.Height);
		int offX = AlignOffset(w, renderedBitmap.Width, align);
		int offY = AlignOffset(h, renderedBitmap.Height, align);
		int offX2 = AlignOffset(w, renderedBitmap2.Width, align);
		int offY2 = AlignOffset(h, renderedBitmap2.Height, align);
		byte[] array = PlaceInk(ExtractInk(renderedBitmap.Pixels, renderedBitmap.Width, renderedBitmap.Height), renderedBitmap.Width, renderedBitmap.Height, w, h, offX, offY);
		byte[] array2 = PlaceInk(ExtractInk(renderedBitmap2.Pixels, renderedBitmap2.Width, renderedBitmap2.Height), renderedBitmap2.Width, renderedBitmap2.Height, w, h, offX2, offY2);
		if (radiusPx > 0)
		{
			array = Dilate(array, w, h, radiusPx);
			array2 = Dilate(array2, w, h, radiusPx);
		}
		cache?.Set(cacheKey, array, array2, w, h);
		return Compose(array, array2, trA, tgA, tbA, trB, tgB, tbB, mode);
	}

	public static byte[]? ComposeLayersInkCached(Func<(byte[]? Ink, int W, int H)> renderA, Func<(byte[]? Ink, int W, int H)> renderB, AlignMode align, int radiusPx, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB, DisplayMode mode, OverlayInkCache? cache, string? cacheKey, out int w, out int h)
	{
		w = 0;
		h = 0;
		if (cache != null && cacheKey != null && cache.TryGet(cacheKey, out byte[] a, out byte[] b, out int w2, out int h2))
		{
			w = w2;
			h = h2;
			return Compose(a, b, trA, tgA, tbA, trB, tgB, tbB, mode);
		}
		(byte[], int, int) tuple = renderA();
		(byte[], int, int) tuple2 = renderB();
		if (tuple.Item1 == null || tuple2.Item1 == null)
		{
			return null;
		}
		w = Math.Max(tuple.Item2, tuple2.Item2);
		h = Math.Max(tuple.Item3, tuple2.Item3);
		int offX = AlignOffset(w, tuple.Item2, align);
		int offY = AlignOffset(h, tuple.Item3, align);
		int offX2 = AlignOffset(w, tuple2.Item2, align);
		int offY2 = AlignOffset(h, tuple2.Item3, align);
		byte[] array = PlaceInk(tuple.Item1, tuple.Item2, tuple.Item3, w, h, offX, offY);
		byte[] array2 = PlaceInk(tuple2.Item1, tuple2.Item2, tuple2.Item3, w, h, offX2, offY2);
		if (radiusPx > 0)
		{
			array = Dilate(array, w, h, radiusPx);
			array2 = Dilate(array2, w, h, radiusPx);
		}
		cache?.Set(cacheKey, array, array2, w, h);
		return Compose(array, array2, trA, tgA, tbA, trB, tgB, tbB, mode);
	}

	public static int ToleranceToPixels(double mm, double baseDpi, double zoom)
	{
		int num = (int)Math.Round(mm * baseDpi * zoom / 25.4);
		if (num >= 0)
		{
			if (num <= 8)
			{
				return num;
			}
			return 8;
		}
		return 0;
	}

	private static double Clamp(double v)
	{
		if (!(v < 0.0))
		{
			if (!(v > 255.0))
			{
				return v;
			}
			return 255.0;
		}
		return 0.0;
	}
}
