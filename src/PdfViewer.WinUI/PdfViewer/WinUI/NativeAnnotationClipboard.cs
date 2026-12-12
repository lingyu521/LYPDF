using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using PdfViewer.Localization;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PdfViewer.WinUI;

internal static class NativeAnnotationClipboard
{
	private const int MaxBytes = 134217728;
	private const int MaxPngBytes = (int)PdfEmbeddedImages.MaxDecodedBytes + 4 * 1024 * 1024;

	private static readonly uint Format = RegisterClipboardFormat("LYPDF.Annotations.v1");

	private static readonly uint PngFormat = RegisterClipboardFormat("PNG");

	private const uint BitmapFormat = 2u;

	private const uint DibFormat = 8u;

	private const uint FileDropFormat = 15u;

	private const uint DibV5Format = 17u;

	public static bool HasContent
	{
		get
		{
			if (Format != 0)
			{
				return IsClipboardFormatAvailable(Format);
			}
			return false;
		}
	}

	internal static bool HasPng => PngFormat != 0 && IsClipboardFormatAvailable(PngFormat);

	// Context menus need only a format hint. Reading the WinRT data package here
	// can leave an OLE proxy waiting for its owner during process shutdown.
	// PasteClipboardImageAsync still validates the actual image or single file.
	internal static bool HasImageCandidate => HasPng
		|| IsClipboardFormatAvailable(BitmapFormat)
		|| IsClipboardFormatAvailable(DibFormat)
		|| IsClipboardFormatAvailable(DibV5Format)
		|| IsClipboardFormatAvailable(FileDropFormat);

	internal static async Task<bool> WriteEmbeddedImageAsync(nint owner, PdfEmbeddedImagePixels image,
		double dpiX, double dpiY, Func<bool> isCurrent)
	{
		ValidateDpi(dpiX, dpiY);
		var formats = await Task.Run(async () =>
		{
			byte[] png = await EncodePngAsync(image.Bgra, image.Width, image.Height, dpiX, dpiY);
			if ((long)image.Width * image.Height <= 4_194_304)
				return new (uint, byte[])[]
				{
					(PngFormat, png),
					(DibV5Format, BuildDibV5(image.Bgra, image.Width, image.Height, dpiX, dpiY)),
					(DibFormat, BuildDib(image.Bgra, image.Width, image.Height, dpiX, dpiY))
				};
			return new[] { (PngFormat, png) };
		});
		return isCurrent() && await WriteFormatsAsync(owner, formats, isCurrent);
	}

	internal static async Task<IRandomAccessStream?> OpenPngAsync(nint owner)
	{
		byte[]? bytes = await ReadBytesAsync(owner, PngFormat, MaxPngBytes);
		if (bytes == null)
			return null;
		var stream = new InMemoryRandomAccessStream();
		try
		{
			using var writer = new DataWriter(stream);
			writer.WriteBytes(bytes);
			await writer.StoreAsync();
			writer.DetachStream();
			stream.Seek(0);
			return stream;
		}
		catch
		{
			stream.Dispose();
			throw;
		}
	}

	private static async Task OpenAsync(nint owner)
	{
		for (int attempt = 0; attempt < 4; attempt++)
		{
			if (OpenClipboard(owner))
			{
				return;
			}
			if (attempt < 3)
			{
				await Task.Delay(25);
			}
		}
		throw new Win32Exception(Marshal.GetLastWin32Error(), UiText.L("剪贴板正被其他程序使用，请稍后重试。"));
	}

	public static async Task WriteAsync(nint owner, string json)
	{
		await WriteFormatsAsync(owner, new (uint, byte[])[1] { (Format, AnnotationBytes(json)) });
	}

	internal static async Task<bool> WriteSnapshotAsync(nint owner, string json, byte[] bgra, int width, int height, Func<bool>? isCurrent = null, double dpiX = 150.0, double dpiY = 150.0, int quarterTurns = 0)
	{
		ValidateImage(bgra, width, height);
		ValidateDpi(dpiX, dpiY);
		(uint, byte[])[] data = await Task.Run(async () =>
		{
			byte[] annotation = AnnotationBytes(json);
			(byte[] Pixels, int Width, int Height) image = RotateImage(bgra, width, height, quarterTurns);
			double xDpi = ((quarterTurns % 2 == 0) ? dpiX : dpiY);
			double yDpi = ((quarterTurns % 2 == 0) ? dpiY : dpiX);
			byte[] item = await EncodePngAsync(image.Pixels, image.Width, image.Height, xDpi, yDpi);
			return new (uint, byte[])[4]
			{
				(Format, annotation),
				(PngFormat, item),
				(17u, BuildDibV5(image.Pixels, image.Width, image.Height, xDpi, yDpi)),
				(8u, BuildDib(image.Pixels, image.Width, image.Height, xDpi, yDpi))
			};
		});
		if (isCurrent != null && !isCurrent())
		{
			return false;
		}
		return await WriteFormatsAsync(owner, data, isCurrent);
	}

	private static byte[] AnnotationBytes(string json)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(json + "\0");
		if (Format == 0 || bytes.Length > 134217728)
		{
			throw new InvalidDataException(UiText.L("批注剪贴板格式或大小无效。"));
		}
		return bytes;
	}

	private static async Task<bool> WriteFormatsAsync(nint owner, (uint Format, byte[] Bytes)[] data, Func<bool>? isCurrent = null)
	{
		(uint, byte[])[] array = data;
		for (int i = 0; i < array.Length; i++)
		{
			(uint, byte[]) tuple = array[i];
			if (tuple.Item1 == 0 || tuple.Item2.Length == 0 || tuple.Item2.Length > (tuple.Item1 == PngFormat ? MaxPngBytes : MaxBytes))
			{
				throw new InvalidDataException(UiText.L("批注剪贴板格式或大小无效。"));
			}
		}
		nint[] handles = new nint[data.Length];
		try
		{
			await Task.Run(() =>
			{
				for (int j = 0; j < data.Length; j++)
				{
					byte[] item = data[j].Bytes;
					nint num3 = GlobalAlloc(66u, (nuint)item.Length);
					if (num3 == IntPtr.Zero)
					{
						throw new OutOfMemoryException(UiText.L("无法分配批注剪贴板内存。"));
					}
					handles[j] = num3;
					nint num4 = GlobalLock(num3);
					if (num4 == IntPtr.Zero)
					{
						throw new Win32Exception(Marshal.GetLastWin32Error());
					}
					try
					{
						Marshal.Copy(item, 0, num4, item.Length);
					}
					finally
					{
						GlobalUnlock(num3);
					}
				}
			});
			if (isCurrent != null && !isCurrent())
			{
				return false;
			}
			await OpenAsync(owner);
			try
			{
				if (isCurrent != null && !isCurrent())
				{
					return false;
				}
				if (!EmptyClipboard())
				{
					throw new Win32Exception(Marshal.GetLastWin32Error(), UiText.L("写入批注剪贴板失败。"));
				}
				for (int num = 0; num < data.Length; num++)
				{
					if (SetClipboardData(data[num].Format, handles[num]) == IntPtr.Zero)
					{
						throw new Win32Exception(Marshal.GetLastWin32Error(), UiText.L("写入批注剪贴板失败。"));
					}
					handles[num] = IntPtr.Zero;
				}
				return true;
			}
			finally
			{
				CloseClipboard();
			}
		}
		finally
		{
			nint[] array2 = handles;
			foreach (nint num2 in array2)
			{
				if (num2 != IntPtr.Zero)
				{
					GlobalFree(num2);
				}
			}
		}
	}

	internal static async Task<byte[]> EncodePngAsync(byte[] bgra, int width, int height, double dpiX, double dpiY)
	{
		using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
		BitmapEncoder bitmapEncoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
		bitmapEncoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)width, (uint)height, dpiX, dpiY, bgra);
		await bitmapEncoder.FlushAsync();
		stream.Seek(0uL);
		using DataReader reader = new DataReader(stream);
		await reader.LoadAsync((uint)stream.Size);
		byte[] array = new byte[checked((int)stream.Size)];
		reader.ReadBytes(array);
		return array;
	}

	private static void ValidateImage(byte[] bgra, int width, int height)
	{
		if (width <= 0 || height <= 0 || (long)width * (long)height > 4194304 || (long)width * (long)height * 4 != bgra.Length)
		{
			throw new InvalidDataException(UiText.L("快照图像尺寸或数据无效。"));
		}
	}

	internal static (byte[] Pixels, int Width, int Height) RotateImage(byte[] bgra, int width, int height, int quarterTurns)
	{
		ValidateImage(bgra, width, height);
		int num = (quarterTurns % 4 + 4) % 4;
		if (num == 0)
		{
			return (Pixels: bgra, Width: width, Height: height);
		}
		int num2 = ((num % 2 == 0) ? width : height);
		int item = ((num % 2 == 0) ? height : width);
		byte[] array = new byte[bgra.Length];
		for (int i = 0; i < height; i++)
		{
			for (int j = 0; j < width; j++)
			{
				int num3 = num switch
				{
					1 => height - 1 - i, 
					2 => width - 1 - j, 
					_ => i, 
				};
				int num4 = num switch
				{
					1 => j, 
					2 => height - 1 - i, 
					_ => width - 1 - j, 
				};
				int num5 = (i * width + j) * 4;
				int num6 = (num4 * num2 + num3) * 4;
				array[num6] = bgra[num5];
				array[num6 + 1] = bgra[num5 + 1];
				array[num6 + 2] = bgra[num5 + 2];
				array[num6 + 3] = bgra[num5 + 3];
			}
		}
		return (Pixels: array, Width: num2, Height: item);
	}

	internal static byte[] BuildDibV5(byte[] bgra, int width, int height, double dpiX = 150.0, double dpiY = 150.0)
	{
		ValidateImage(bgra, width, height);
		byte[] array;
		int num;
		checked
		{
			array = new byte[124 + bgra.Length];
			DibHeader(array, 124, width, height, bgra.Length, dpiX, dpiY);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(16), 3u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(40), 16711680u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(44), 65280u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(48), 255u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(52), 4278190080u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(56), 1934772034u);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(108), 4u);
			num = width * 4;
		}
		for (int i = 0; i < height; i++)
		{
			System.Buffer.BlockCopy(bgra, i * num, array, 124 + (height - 1 - i) * num, num);
		}
		return array;
	}

	internal static byte[] BuildDib(byte[] bgra, int width, int height, double dpiX = 150.0, double dpiY = 150.0)
	{
		ValidateImage(bgra, width, height);
		byte[] array;
		int num;
		checked
		{
			array = new byte[40 + bgra.Length];
			DibHeader(array, 40, width, height, bgra.Length, dpiX, dpiY);
			num = width * 4;
		}
		for (int i = 0; i < height; i++)
		{
			for (int j = 0; j < num; j += 4)
			{
				int num2 = i * num + j;
				int num3 = 40 + (height - 1 - i) * num + j;
				int num4 = bgra[num2 + 3];
				for (int k = 0; k < 3; k++)
				{
					array[num3 + k] = (byte)((bgra[num2 + k] * num4 + 255 * (255 - num4) + 127) / 255);
				}
				array[num3 + 3] = byte.MaxValue;
			}
		}
		return array;
	}

	private static void ValidateDpi(double dpiX, double dpiY)
	{
		if (!double.IsFinite(dpiX) || !double.IsFinite(dpiY) || dpiX <= 0.0 || dpiY <= 0.0 || dpiX > 1000000.0 || dpiY > 1000000.0)
		{
			throw new ArgumentOutOfRangeException("dpiX");
		}
	}

	private static void DibHeader(byte[] bytes, int headerSize, int width, int height, int pixelBytes, double dpiX, double dpiY)
	{
		ValidateDpi(dpiX, dpiY);
		BinaryPrimitives.WriteInt32LittleEndian(bytes, headerSize);
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), width);
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), height);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 1);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), 32);
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), pixelBytes);
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), Math.Max(1, (int)Math.Round(dpiX / 0.0254)));
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), Math.Max(1, (int)Math.Round(dpiY / 0.0254)));
	}

	public static async Task<string> ReadAsync(nint owner)
	{
		byte[] bytes = await ReadBytesAsync(owner, Format, MaxBytes)
			?? throw new InvalidDataException(UiText.L("剪贴板中没有 LYPDF 可编辑批注。"));
		string text = (bytes.Length > 1 && bytes[1] == 0 ? Encoding.Unicode : Encoding.UTF8).GetString(bytes);
		int end = text.IndexOf('\0');
		return end < 0 ? text : text[..end];
	}

	private static async Task<byte[]?> ReadBytesAsync(nint owner, uint format, int maxBytes)
	{
		await OpenAsync(owner);
		try
		{
			nint clipboardData = GetClipboardData(format);
			if (clipboardData == IntPtr.Zero)
				return null;
			ulong num = ((UIntPtr)GlobalSize(clipboardData)).ToUInt64();
			if (num == 0L || num > (ulong)maxBytes)
			{
				throw new InvalidDataException(UiText.L("批注剪贴板数据为空或过大。"));
			}
			nint num2 = GlobalLock(clipboardData);
			if (num2 == IntPtr.Zero)
			{
				throw new Win32Exception(Marshal.GetLastWin32Error());
			}
			try
			{
				byte[] array = new byte[(uint)num];
				Marshal.Copy(num2, array, 0, array.Length);
				return array;
			}
			finally
			{
				GlobalUnlock(clipboardData);
			}
		}
		finally
		{
			CloseClipboard();
		}
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern uint RegisterClipboardFormat(string name);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool OpenClipboard(nint owner);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CloseClipboard();

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool EmptyClipboard();

	[DllImport("user32.dll", SetLastError = true)]
	private static extern nint SetClipboardData(uint format, nint memory);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern nint GetClipboardData(uint format);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool IsClipboardFormatAvailable(uint format);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern nint GlobalAlloc(uint flags, nuint size);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern nint GlobalLock(nint memory);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GlobalUnlock(nint memory);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern nuint GlobalSize(nint memory);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern nint GlobalFree(nint memory);
}
