namespace PdfViewer.Services;

public static class BgraOps
{
	public static (byte[] Pixels, int W, int H) RotateBgra(byte[] px, int w, int h, int quarterCcw)
	{
		int num = (quarterCcw % 4 + 4) % 4;
		switch (num)
		{
		case 0:
			return (Pixels: px, W: w, H: h);
		case 2:
		{
			byte[] array2 = new byte[px.Length];
			for (int k = 0; k < h; k++)
			{
				for (int l = 0; l < w; l++)
				{
					int num5 = (k * w + l) * 4;
					int num6 = ((h - 1 - k) * w + (w - 1 - l)) * 4;
					array2[num6] = px[num5];
					array2[num6 + 1] = px[num5 + 1];
					array2[num6 + 2] = px[num5 + 2];
					array2[num6 + 3] = px[num5 + 3];
				}
			}
			return (Pixels: array2, W: w, H: h);
		}
		default:
		{
			byte[] array = new byte[px.Length];
			for (int i = 0; i < h; i++)
			{
				for (int j = 0; j < w; j++)
				{
					int num2 = (i * w + j) * 4;
					int num3 = ((num == 1) ? i : (h - 1 - i));
					int num4 = (((num == 1) ? (w - 1 - j) : j) * h + num3) * 4;
					array[num4] = px[num2];
					array[num4 + 1] = px[num2 + 1];
					array[num4 + 2] = px[num2 + 2];
					array[num4 + 3] = px[num2 + 3];
				}
			}
			return (Pixels: array, W: h, H: w);
		}
		}
	}
}
