using System;
using System.IO;

namespace PdfViewer.Ocr;

public static class OcrLineCrop
{
	public static (OcrBitmap Bitmap, int X, int Y) Trim(OcrBitmap source)
	{
		int width = source.Width;
		int height = source.Height;
		if (width < 1 || height < 1 || (long)width * (long)height > 8000000 || source.Bgra.LongLength != (long)width * (long)height * 4)
		{
			throw new InvalidDataException("Invalid single-line raster budget.");
		}
		int num = width;
		int num2 = height;
		int num3 = -1;
		int num4 = -1;
		for (int i = 0; i < height; i++)
		{
			for (int j = 0; j < width; j++)
			{
				int num5 = (i * width + j) * 4;
				if (source.Bgra[num5] < 200 && source.Bgra[num5 + 1] < 200 && source.Bgra[num5 + 2] < 200)
				{
					num = Math.Min(num, j);
					num3 = Math.Max(num3, j);
					num2 = Math.Min(num2, i);
					num4 = Math.Max(num4, i);
				}
			}
		}
		if (num3 < num)
		{
			return (Bitmap: source, X: 0, Y: 0);
		}
		int num6 = Math.Max(3, (num4 - num2 + 1) / 8);
		num = Math.Max(0, num - num6);
		num2 = Math.Max(0, num2 - num6);
		num3 = Math.Min(width - 1, num3 + num6);
		num4 = Math.Min(height - 1, num4 + num6);
		int num7 = num3 - num + 1;
		int num8 = num4 - num2 + 1;
		byte[] array = new byte[num7 * num8 * 4];
		for (int k = 0; k < num8; k++)
		{
			Buffer.BlockCopy(source.Bgra, ((num2 + k) * width + num) * 4, array, k * num7 * 4, num7 * 4);
		}
		return (Bitmap: new OcrBitmap(array, num7, num8), X: num, Y: num2);
	}
}
