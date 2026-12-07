using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfViewer.Ocr;

namespace PdfViewer.Drawings;

public static class DrawingGridSignature
{
	public static (double[] Horizontal, double[] Vertical) Read(OcrBitmap bitmap, PdfRect physicalMm)
	{
		int w = bitmap.Width;
		int h = bitmap.Height;
		if (w < 10 || h < 10 || (long)w * (long)h > 8000000 || bitmap.Bgra.LongLength != (long)w * (long)h * 4)
		{
			throw new InvalidDataException("Title block raster exceeds the grid budget.");
		}
		return (Horizontal: Bands(vertical: false), Vertical: Bands(vertical: true));
		double[] Bands(bool vertical)
		{
			int size = (vertical ? w : h);
			int num = (vertical ? h : w);
			List<double> list = new List<double>();
			int num2 = -1;
			int num3 = -1;
			for (int i = 0; i < size; i++)
			{
				int num4 = 0;
				int num5 = 0;
				int num6 = 0;
				int num7 = -10;
				for (int j = 0; j < num; j++)
				{
					if (vertical ? Ink(i, j) : Ink(j, i))
					{
						num4++;
						if (j - num7 > 2)
						{
							num6 = j;
						}
						num7 = j;
						num5 = Math.Max(num5, j - num6 + 1);
					}
				}
				if (!(vertical ? ((double)num5 < (double)num * Math.Max(8.0, physicalMm.Height * 0.12) / physicalMm.Height) : ((double)num4 < (double)num * 0.72)))
				{
					if (num2 >= 0 && i - num3 > 3)
					{
						list.Add((double)(num2 + num3) / 2.0);
						num2 = -1;
					}
					if (num2 < 0)
					{
						num2 = i;
					}
					num3 = i;
				}
			}
			if (num2 >= 0)
			{
				list.Add((double)(num2 + num3) / 2.0);
			}
			if (list.Count > 128)
			{
				throw new InvalidDataException("Too many title-block grid lines.");
			}
			double extent = (vertical ? physicalMm.Width : physicalMm.Height);
			return (from p in list
				select p / (double)size * extent into p
				where p > 2.0 && p < extent - 2.0
				select p).ToArray();
		}
		bool Ink(int x, int y)
		{
			int num = (y * w + x) * 4;
			if (bitmap.Bgra[num] < 190 && bitmap.Bgra[num + 1] < 190)
			{
				return bitmap.Bgra[num + 2] < 190;
			}
			return false;
		}
	}

	public static bool Matches(double[] expected, double[] actual, double toleranceMm = 1.1)
	{
		if (expected.Length == 0 || expected.Length != actual.Length)
		{
			return false;
		}
		return expected.Order().Zip(actual.Order()).All(((double First, double Second) pair) => Math.Abs(pair.First - pair.Second) <= toleranceMm);
	}
}
