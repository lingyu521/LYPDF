using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfViewer.WinUI;

internal static class PixelWriter
{
	public static void Copy(WriteableBitmap wb, byte[] src)
	{
		using Stream stream = wb.PixelBuffer.AsStream();
		stream.Write(src, 0, src.Length);
	}

	public static void CopyStraightAlpha(WriteableBitmap wb, byte[] src)
	{
		if (src.Length != checked(wb.PixelWidth * wb.PixelHeight * 4))
		{
			throw new ArgumentException("Pixel buffer dimensions do not match the bitmap.", "src");
		}
		byte[] array = ArrayPool<byte>.Shared.Rent(Math.Min(65536, src.Length));
		try
		{
			using Stream stream = wb.PixelBuffer.AsStream();
			for (int i = 0; i < src.Length; i += 65536)
			{
				int num = Math.Min(65536, src.Length - i);
				src.AsSpan(i, num).CopyTo(array);
				for (int j = 0; j < num; j += 4)
				{
					int num2 = array[j + 3];
					if (num2 != 255)
					{
						array[j] = (byte)((array[j] * num2 + 127) / 255);
						array[j + 1] = (byte)((array[j + 1] * num2 + 127) / 255);
						array[j + 2] = (byte)((array[j + 2] * num2 + 127) / 255);
					}
				}
				stream.Write(array, 0, num);
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array, clearArray: true);
		}
	}

	public static void ReadBack(WriteableBitmap wb, byte[] dst)
	{
		using Stream stream = wb.PixelBuffer.AsStream();
		stream.ReadExactly(dst, 0, dst.Length);
	}
}
