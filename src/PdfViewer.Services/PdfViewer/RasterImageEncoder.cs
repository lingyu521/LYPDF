using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace PdfViewer;

public static class RasterImageEncoder
{
	[ComImport]
	[Guid("00000103-a8f2-4877-ba0a-fd2b6645fb94")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IWICBitmapEncoder
	{
		void Initialize(IStream stream, uint cache);

		void GetContainerFormat(out Guid value);

		void GetEncoderInfo(out nint value);

		void SetColorContexts(uint count, nint value);

		void SetPalette(nint value);

		void SetThumbnail(nint value);

		void SetPreview(nint value);

		void CreateNewFrame(out IWICBitmapFrameEncode frame, out nint options);

		void Commit();

		void GetMetadataQueryWriter(out nint value);
	}

	[ComImport]
	[Guid("00000105-a8f2-4877-ba0a-fd2b6645fb94")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IWICBitmapFrameEncode
	{
		void Initialize(nint options);

		void SetSize(uint width, uint height);

		void SetResolution(double x, double y);

		void SetPixelFormat(ref Guid format);

		void SetColorContexts(uint count, nint value);

		void SetPalette(nint value);

		void SetThumbnail(nint value);

		void WritePixels(uint rows, uint stride, uint bytes, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] pixels);

		void WriteSource(nint value, nint rectangle);

		void Commit();

		void GetMetadataQueryWriter(out nint value);
	}

	public static void Write(string path, PdfDocument source, IReadOnlyList<RasterPagePlan> pages, bool joined, RasterFormat format, RasterColor color, int dpi, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null, bool includeLineWeights = true, Action<int, int>? blockProgress = null, RasterRenderSource? preparedSource = null)
	{
		(int, int) tuple = RasterExport.ImageSize(pages, joined, format);
		if (!joined && pages.Count != 1)
		{
			throw new ArgumentException("逐页编码每次只接受一页。");
		}
		if (preparedSource != null && (preparedSource.Source != source || preparedSource.IncludeLineWeights != includeLineWeights))
		{
			throw new ArgumentException("Raster render source mismatch.");
		}
		using RasterRenderSource rasterRenderSource = ((preparedSource == null) ? new RasterRenderSource(source, includeLineWeights) : null);
		RasterRenderSource rasterRenderSource2 = preparedSource ?? rasterRenderSource;
		source = rasterRenderSource2.Document;
		string fullPath = Path.GetFullPath(path);
		string text = fullPath + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
		IWICBitmapEncoder iWICBitmapEncoder = null;
		IWICBitmapFrameEncode frame = null;
		IStream stream = null;
		nint options = IntPtr.Zero;
		try
		{
			Marshal.ThrowExceptionForHR(SHCreateStreamOnFileEx(text, 4114u, 128u, create: true, IntPtr.Zero, out stream));
			iWICBitmapEncoder = (IWICBitmapEncoder)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(format switch
			{
				RasterFormat.Png => "27949969-876a-41d7-9447-568f6a35a4dc", 
				RasterFormat.Jpg => "1a34f5c1-4a5a-46dc-b644-1f4567e7a676", 
				RasterFormat.Bmp => "69be8bb4-d66d-47c8-865a-ed1589433782", 
				_ => "0131be10-2001-4c5f-a9b0-cc88fab64ce8", 
			}), throwOnError: true));
			iWICBitmapEncoder.Initialize(stream, 2u);
			iWICBitmapEncoder.CreateNewFrame(out frame, out options);
			frame.Initialize(options);
			frame.SetSize((uint)tuple.Item1, (uint)tuple.Item2);
			frame.SetResolution(dpi, dpi);
			Guid format2 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90c");
			frame.SetPixelFormat(ref format2);
			if (format2 != new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90c"))
			{
				throw new IOException("系统图像编码器未接受 BGR 像素格式。");
			}
			int num = 0;
			int num2 = 0;
			int arg = pages.Sum((RasterPagePlan p) => checked(p.Height + 63) / 64);
			progress?.Invoke(0, pages.Count);
			blockProgress?.Invoke(0, arg);
			foreach (RasterPagePlan page in pages)
			{
				cancellation.ThrowIfCancellationRequested();
				nint num3 = rasterRenderSource2.OpenPage(page.Page, cancellation);
				if (num3 == IntPtr.Zero)
				{
					throw new IOException("无法载入导出页面。");
				}
				try
				{
					for (int num4 = 0; num4 < page.Height; num4 += 64)
					{
						cancellation.ThrowIfCancellationRequested();
						int num5 = Math.Min(64, page.Height - num4);
						int num6;
						byte[] array;
						checked
						{
							num6 = tuple.Item1 * 3;
							array = new byte[num6 * num5];
							Array.Fill(array, byte.MaxValue);
						}
						int num7 = (tuple.Item1 - page.Width) / 2;
						for (int num8 = 0; num8 < page.Width; num8 += 2048)
						{
							cancellation.ThrowIfCancellationRequested();
							int num9 = Math.Min(2048, page.Width - num8);
							byte[] array2 = RasterExport.RenderBlock(num3, page, num8, num4, num9, num5, color, 0, source);
							for (int num10 = 0; num10 < num5; num10++)
							{
								for (int num11 = 0; num11 < num9; num11++)
								{
									int num12 = (num10 * num9 + num11) * 4;
									int num13 = num10 * num6 + (num8 + num7 + num11) * 3;
									array[num13] = array2[num12];
									array[num13 + 1] = array2[num12 + 1];
									array[num13 + 2] = array2[num12 + 2];
								}
							}
						}
						frame.WritePixels((uint)num5, (uint)num6, (uint)array.Length, array);
						blockProgress?.Invoke(++num2, arg);
					}
				}
				finally
				{
					source.ClosePage(num3);
				}
				progress?.Invoke(++num, pages.Count);
			}
			frame.Commit();
			iWICBitmapEncoder.Commit();
			stream.Commit(0);
			Marshal.ReleaseComObject(frame);
			frame = null;
			Marshal.ReleaseComObject(iWICBitmapEncoder);
			iWICBitmapEncoder = null;
			Marshal.ReleaseComObject(stream);
			stream = null;
			cancellation.ThrowIfCancellationRequested();
			File.Move(text, fullPath, overwrite: false);
		}
		finally
		{
			if (options != IntPtr.Zero)
			{
				Marshal.Release(options);
			}
			if (frame != null)
			{
				Marshal.ReleaseComObject(frame);
			}
			if (iWICBitmapEncoder != null)
			{
				Marshal.ReleaseComObject(iWICBitmapEncoder);
			}
			if (stream != null)
			{
				Marshal.ReleaseComObject(stream);
			}
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	[DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
	private static extern int SHCreateStreamOnFileEx(string path, uint mode, uint attributes, [MarshalAs(UnmanagedType.Bool)] bool create, nint template, out IStream stream);
}
