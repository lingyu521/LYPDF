using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;

namespace PdfViewer.WinUI;

[WinRTRuntimeClassName("Windows.Foundation.IClosable")]
[WinRTExposedType(typeof(PdfViewer_WinUI_WindowsPdfPrinterWinRTTypeDetails))]
internal sealed class WindowsPdfPrinter : IDisposable
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct PRINTER_INFO_4
	{
		internal nint Name;

		internal nint Server;

		internal uint Attributes;
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct DOCINFO
	{
		internal int Size;

		internal string Name;

		internal string? Output;

		internal string? DataType;

		internal uint Type;
	}

	private delegate bool AbortProc(nint dc, int error);

	private struct FormBitmapHeader
	{
		public uint Size;

		public int Width;

		public int Height;

		public ushort Planes;

		public ushort Bits;

		public uint Compression;

		public uint ImageBytes;

		public int XResolution;

		public int YResolution;

		public uint Colors;

		public uint Important;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	private struct FormBlend
	{
		public byte Operation;

		public byte Flags;

		public byte ConstantAlpha;

		public byte AlphaFormat;
	}

	private nint _mode;

	internal string Name { get; }

	internal nint Dc { get; private set; }

	internal PrintPaper Paper { get; private set; }

	internal double DpiX { get; private set; }

	internal double DpiY { get; private set; }

	internal WindowsPdfPrinter(string name)
	{
		Name = name;
		if (!OpenPrinter(name, out var printer, IntPtr.Zero))
		{
			throw Error(UiText.L("无法打开打印机"));
		}
		try
		{
			int num = DocumentProperties(IntPtr.Zero, printer, name, IntPtr.Zero, IntPtr.Zero, 0);
			if (num <= 0)
			{
				throw Error(UiText.L("打印机未提供纸张设置"));
			}
			_mode = Marshal.AllocHGlobal(num);
			if (DocumentProperties(IntPtr.Zero, printer, name, _mode, IntPtr.Zero, 2) != 1)
			{
				throw Error(UiText.L("无法读取打印机设置"));
			}
			ResetDc();
		}
		catch
		{
			Dispose();
			throw;
		}
		finally
		{
			ClosePrinter(printer);
		}
	}

	internal static string[] Names()
	{
		EnumPrinters(6u, null, 4u, IntPtr.Zero, 0u, out var needed, out var returned);
		if (needed == 0)
		{
			return Array.Empty<string>();
		}
		nint num = Marshal.AllocHGlobal(checked((int)needed));
		try
		{
			if (!EnumPrinters(6u, null, 4u, num, needed, out returned, out var returned2))
			{
				throw Error(UiText.L("无法枚举打印机"));
			}
			List<string> list = new List<string>();
			int num2 = Marshal.SizeOf<PRINTER_INFO_4>();
			for (int i = 0; i < returned2; i++)
			{
				string text = Marshal.PtrToStringUni(Marshal.PtrToStructure<PRINTER_INFO_4>(num + i * num2).Name);
				if (text != null)
				{
					list.Add(text);
				}
			}
			return list.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
		}
		finally
		{
			Marshal.FreeHGlobal(num);
		}
	}

	internal static string? DefaultName()
	{
		uint size = 0u;
		GetDefaultPrinter(null, ref size);
		if (size == 0)
		{
			return null;
		}
		StringBuilder stringBuilder = new StringBuilder((int)size);
		if (!GetDefaultPrinter(stringBuilder, ref size))
		{
			return null;
		}
		return stringBuilder.ToString();
	}

	internal bool Properties(nint owner)
	{
		if (!OpenPrinter(Name, out var printer, IntPtr.Zero))
		{
			throw Error(UiText.L("无法打开打印机属性"));
		}
		try
		{
			if (DocumentProperties(owner, printer, Name, _mode, _mode, 14) != 1)
			{
				return false;
			}
			ResetDc();
			return true;
		}
		finally
		{
			ClosePrinter(printer);
		}
	}

	private void ResetDc()
	{
		Marshal.WriteInt32(_mode, 72, Marshal.ReadInt32(_mode, 72) | 0x100);
		Marshal.WriteInt16(_mode, 86, 1);
		nint num = CreateDC("WINSPOOL", Name, null, _mode);
		if (num == IntPtr.Zero)
		{
			throw Error(UiText.L("无法创建打印设备"));
		}
		if (Dc != IntPtr.Zero)
		{
			DeleteDC(Dc);
		}
		Dc = num;
		DpiX = GetDeviceCaps(Dc, 88);
		DpiY = GetDeviceCaps(Dc, 90);
		if (DpiX <= 0.0 || DpiY <= 0.0)
		{
			throw new IOException(UiText.L("打印机分辨率无效。"));
		}
		Paper = new PrintPaper((double)(GetDeviceCaps(Dc, 110) * 72) / DpiX, (double)(GetDeviceCaps(Dc, 111) * 72) / DpiY, (double)(GetDeviceCaps(Dc, 112) * 72) / DpiX, (double)(GetDeviceCaps(Dc, 113) * 72) / DpiY, (double)(GetDeviceCaps(Dc, 8) * 72) / DpiX, (double)(GetDeviceCaps(Dc, 10) * 72) / DpiY);
	}

	internal static RenderedBitmap Preview(PdfDocument doc, int page, bool annotations, bool gray, int rotation = 0)
	{
		(double, double) pageSize = doc.GetPageSize(page);
		double num = 1000.0 / Math.Max(pageSize.Item1, pageSize.Item2);
		bool flag = rotation % 2 != 0;
		double num2;
		if (!flag)
		{
			(num2, _) = pageSize;
		}
		else
		{
			num2 = pageSize.Item2;
		}
		int num3 = Math.Max(1, (int)Math.Round(num2 * num));
		double num4;
		if (flag)
		{
			(num4, _) = pageSize;
		}
		else
		{
			num4 = pageSize.Item2;
		}
		int num5 = Math.Max(1, (int)Math.Round(num4 * num));
		nint num6 = PdfiumNative.FPDF_LoadPage(doc.DocPtr, page);
		if (num6 == IntPtr.Zero)
		{
			throw new IOException(UiText.L("无法载入打印页。"));
		}
		nint num7 = IntPtr.Zero;
		try
		{
			num7 = PdfiumNative.FPDFBitmap_CreateEx(num3, num5, 4, IntPtr.Zero, 0);
			if (num7 == IntPtr.Zero)
			{
				throw new IOException(UiText.L("无法创建打印预览。"));
			}
			PdfiumNative.FPDFBitmap_FillRect(num7, 0, 0, num3, num5, uint.MaxValue);
			PdfiumNative.FPDF_RenderPageBitmap(num7, num6, 0, 0, num3, num5, rotation, (int)(0x800u | (annotations ? 1u : 0u)) | (gray ? 8 : 0));
			doc.DrawFormFields(num6, num7, 0, 0, num3, num5, rotation, 0x800 | (gray ? 8 : 0));
			int num8 = PdfiumNative.FPDFBitmap_GetStride(num7);
			byte[] array = new byte[num3 * num5 * 4];
			nint num9 = PdfiumNative.FPDFBitmap_GetBuffer(num7);
			for (int i = 0; i < num5; i++)
			{
				Marshal.Copy(num9 + i * num8, array, i * num3 * 4, num3 * 4);
			}
			if (gray)
			{
				RasterExport.ConvertColor(array, RasterColor.Grayscale);
			}
			return new RenderedBitmap(num3, num5, 96.0, 96.0, array);
		}
		finally
		{
			if (num7 != IntPtr.Zero)
			{
				PdfiumNative.FPDFBitmap_Destroy(num7);
			}
			doc.ClosePage(num6);
		}
	}

	internal async Task PrintAsync(PdfDocument snapshot, int[] pages, bool fit, double percent, bool rotate, bool center, bool annotations, bool gray, int copies, bool collate, string title, string? output, CancellationToken cancellation, Action<int, int> progress)
	{
		await Task.Run(async () =>
		{
			AbortProc abort = (nint _, int _) => !cancellation.IsCancellationRequested;
			if (SetAbortProc(Dc, abort) <= 0)
			{
				throw Error(UiText.L("无法设置打印取消回调"));
			}
			DOCINFO info = new DOCINFO
			{
				Size = Marshal.SizeOf<DOCINFO>(),
				Name = title,
				Output = output
			};
			bool started = false;
			try
			{
				cancellation.ThrowIfCancellationRequested();
				if (StartDoc(Dc, ref info) <= 0)
				{
					throw Error(UiText.L("打印机拒绝了打印任务"));
				}
				started = true;
				IEnumerable<int> enumerable = (collate ? Enumerable.Range(0, copies).SelectMany((int _) => pages) : pages.SelectMany((int p) => Enumerable.Repeat(p, copies)));
				int done = 0;
				int total = checked(pages.Length * copies);
				foreach (int index in enumerable)
				{
					cancellation.ThrowIfCancellationRequested();
					await PdfiumGate.Instance.WaitAsync(cancellation);
					try
					{
						cancellation.ThrowIfCancellationRequested();
						if (snapshot.IsDisposed)
						{
							throw new IOException(UiText.L("打印快照已关闭。"));
						}
						(double, double) pageSize = snapshot.GetPageSize(index);
						PrintPlacement printPlacement = PdfPrintLayout.Place(pageSize.Item1, pageSize.Item2, Paper, fit, percent, rotate, center);
						nint num = PdfiumNative.FPDF_LoadPage(snapshot.DocPtr, index);
						if (num == IntPtr.Zero)
						{
							throw new IOException(UiText.LF($"无法载入第 {index + 1} 页。"));
						}
						try
						{
							if (StartPage(Dc) <= 0)
							{
								throw Error(UiText.L("无法开始打印页面"));
							}
							int x = (int)Math.Round((printPlacement.X - Paper.Left) * DpiX / 72.0);
							int y = (int)Math.Round((printPlacement.Y - Paper.Top) * DpiY / 72.0);
							int width = Math.Max(1, (int)Math.Round(printPlacement.Width * DpiX / 72.0));
							int height = Math.Max(1, (int)Math.Round(printPlacement.Height * DpiY / 72.0));
							DrawPrintPage(snapshot, num, Dc, x, y, width, height, printPlacement.Rotation, annotations, gray, cancellation);
							cancellation.ThrowIfCancellationRequested();
							if (EndPage(Dc) <= 0)
							{
								throw Error(UiText.L("打印页面提交失败"));
							}
						}
						finally
						{
							snapshot.ClosePage(num);
						}
					}
					finally
					{
						PdfiumGate.Instance.Release();
					}
					Action<int, int> action = progress;
					int num2 = done + 1;
					done = num2;
					action(num2, total);
				}
				cancellation.ThrowIfCancellationRequested();
				if (EndDoc(Dc) <= 0)
				{
					throw Error(UiText.L("打印任务提交失败"));
				}
				started = false;
			}
			finally
			{
				if (started)
				{
					AbortDoc(Dc);
				}
				GC.KeepAlive(abort);
			}
		}, cancellation);
	}

	public void Dispose()
	{
		if (Dc != IntPtr.Zero)
		{
			DeleteDC(Dc);
			Dc = IntPtr.Zero;
		}
		if (_mode != IntPtr.Zero)
		{
			Marshal.FreeHGlobal(_mode);
			_mode = IntPtr.Zero;
		}
	}

	private static Exception Error(string message)
	{
		return new Win32Exception(Marshal.GetLastWin32Error(), message);
	}

	[DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool EnumPrinters(uint flags, string? name, uint level, nint buffer, uint size, out uint needed, out uint returned);

	[DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool GetDefaultPrinter(StringBuilder? name, ref uint size);

	[DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool OpenPrinter(string name, out nint printer, nint defaults);

	[DllImport("winspool.drv")]
	private static extern bool ClosePrinter(nint printer);

	[DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern int DocumentProperties(nint owner, nint printer, string name, nint output, nint input, int mode);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern nint CreateDC(string driver, string name, string? output, nint mode);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteDC(nint dc);

	[DllImport("gdi32.dll")]
	private static extern int GetDeviceCaps(nint dc, int index);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern int StartDoc(nint dc, ref DOCINFO info);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern int StartPage(nint dc);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern int EndPage(nint dc);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern int EndDoc(nint dc);

	[DllImport("gdi32.dll")]
	private static extern int AbortDoc(nint dc);

	[DllImport("gdi32.dll")]
	private static extern int SetAbortProc(nint dc, AbortProc proc);

	// Same rendering entry for a printer DC and the offline DIB regression.
	internal static void DrawPrintPage(PdfDocument source, nint page, nint dc, int x, int y, int width, int height,
		int rotation, bool annotations, bool gray, CancellationToken cancellation)
	{
		cancellation.ThrowIfCancellationRequested();
		PdfiumNative.FPDF_RenderPage(dc, page, x, y, width, height, rotation, 0x800 | (annotations ? 1 : 0) | (gray ? 8 : 0));
		DrawFormFieldsForPrinting(source, page, dc, x, y, width, height, rotation, gray, cancellation);
	}

	internal static int DrawFormFieldsForPrinting(PdfDocument source, nint page, nint dc, int x, int y, int width, int height, int rotation, bool gray, CancellationToken cancellation = default(CancellationToken))
	{
		if (!source.HasSignatures)
		{
			return 0;
		}
		HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
		int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
		for (int i = 0; i < count; i++)
		{
			nint num = PdfiumNative.FPDFPage_GetAnnot(page, i);
			if (num == IntPtr.Zero)
			{
				continue;
			}
			try
			{
				if (PdfiumNative.FPDFAnnot_GetSubtype(num) != 20 ||
					(PdfiumNative.FPDFAnnot_GetFlags(num) & 7) != 4 ||
					PdfiumNative.FPDFAnnot_GetRect(num, out var rect) == 0)
				{
					continue;
				}
				List<(int, int)> list = new List<(int, int)>();
				(float, float)[] array = new (float, float)[4]
				{
					(rect.left, rect.bottom),
					(rect.left, rect.top),
					(rect.right, rect.bottom),
					(rect.right, rect.top)
				};
				for (int j = 0; j < array.Length; j++)
				{
					(float, float) tuple = array[j];
					if (PdfiumNative.FPDF_PageToDevice(page, 0, 0, width, height, rotation, tuple.Item1, tuple.Item2, out var deviceX, out var deviceY) != 0)
					{
						list.Add((deviceX, deviceY));
					}
				}
				if (list.Count != 4)
				{
					throw new IOException(UiText.L("无法创建打印预览。"));
				}
				int num2 = Math.Clamp(list.Min(((int X, int Y) p) => p.X) - 2, 0, width);
				int num3 = Math.Clamp(list.Max(((int X, int Y) p) => p.X) + 2, 0, width);
				int num4 = Math.Clamp(list.Min(((int X, int Y) p) => p.Y) - 2, 0, height);
				int num5 = Math.Clamp(list.Max(((int X, int Y) p) => p.Y) + 2, 0, height);
				for (int num6 = num4 / 256 * 256; num6 < num5; num6 += 256)
				{
					for (int num7 = num2 / 1024 * 1024; num7 < num3; num7 += 1024)
					{
						hashSet.Add((num7, num6));
					}
				}
			}
			finally
			{
				PdfiumNative.FPDFPage_CloseAnnot(num);
			}
		}
		int num8 = 0;
		foreach (var item in hashSet.OrderBy(((int X, int Y) t) => t.Y).ThenBy(((int X, int Y) t) => t.X))
		{
			cancellation.ThrowIfCancellationRequested();
			int num9 = Math.Min(1024, width - item.Item1);
			int num10 = Math.Min(256, height - item.Item2);
			nint num11 = PdfiumNative.FPDFBitmap_CreateEx(num9, num10, 4, IntPtr.Zero, 0);
			if (num11 == IntPtr.Zero)
			{
				throw new IOException(UiText.L("无法创建打印预览。"));
			}
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(num11, 0, 0, num9, num10, 0u);
				source.DrawFormFields(page, num11, -item.Item1, -item.Item2, width, height, rotation, 0x800 | (gray ? 8 : 0));
				byte[] array2 = new byte[num9 * num10 * 4];
				int num12 = PdfiumNative.FPDFBitmap_GetStride(num11);
				nint num13 = PdfiumNative.FPDFBitmap_GetBuffer(num11);
				for (int num14 = 0; num14 < num10; num14++)
				{
					Marshal.Copy(num13 + num14 * num12, array2, num14 * num9 * 4, num9 * 4);
				}
				if (array2.Where((byte _, int index) => index % 4 == 3).Any((byte alpha) => alpha != 0))
				{
					if (gray)
					{
						RasterExport.ConvertColor(array2, RasterColor.Grayscale);
					}
					for (int num15 = 0; num15 < array2.Length; num15 += 4)
					{
						int num16 = array2[num15 + 3];
						array2[num15] = (byte)((array2[num15] * num16 + 127) / 255);
						array2[num15 + 1] = (byte)((array2[num15 + 1] * num16 + 127) / 255);
						array2[num15 + 2] = (byte)((array2[num15 + 2] * num16 + 127) / 255);
					}
					BlendPrintFormTile(dc, x + item.Item1, y + item.Item2, num9, num10, array2);
					num8++;
				}
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(num11);
			}
		}
		return num8;
	}

	private static void BlendPrintFormTile(nint target, int x, int y, int width, int height, byte[] pixels)
	{
		nint num = FormCreateCompatibleDC(target);
		if (num == IntPtr.Zero)
		{
			throw Error(UiText.L("无法创建打印预览。"));
		}
		nint num2 = IntPtr.Zero;
		nint num3 = IntPtr.Zero;
		try
		{
			FormBitmapHeader info = new FormBitmapHeader
			{
				Size = 40u,
				Width = width,
				Height = -height,
				Planes = 1,
				Bits = 32
			};
			num2 = FormCreateDIBSection(target, ref info, 0u, out var bits, IntPtr.Zero, 0u);
			if (num2 == IntPtr.Zero || bits == IntPtr.Zero)
			{
				throw Error(UiText.L("无法创建打印预览。"));
			}
			num3 = FormSelectObject(num, num2);
			Marshal.Copy(pixels, 0, bits, pixels.Length);
			if (!FormAlphaBlend(target, x, y, width, height, num, 0, 0, width, height, new FormBlend
			{
				ConstantAlpha = byte.MaxValue,
				AlphaFormat = 1
			}))
			{
				throw Error(UiText.L("无法创建打印预览。"));
			}
		}
		finally
		{
			if (num3 != IntPtr.Zero)
			{
				FormSelectObject(num, num3);
			}
			if (num2 != IntPtr.Zero)
			{
				FormDeleteObject(num2);
			}
			DeleteDC(num);
		}
	}

	[DllImport("gdi32.dll", EntryPoint = "CreateCompatibleDC", SetLastError = true)]
	private static extern nint FormCreateCompatibleDC(nint dc);

	[DllImport("gdi32.dll", EntryPoint = "CreateDIBSection", SetLastError = true)]
	private static extern nint FormCreateDIBSection(nint dc, ref FormBitmapHeader info, uint usage, out nint bits, nint section, uint offset);

	[DllImport("gdi32.dll", EntryPoint = "SelectObject")]
	private static extern nint FormSelectObject(nint dc, nint obj);

	[DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
	private static extern bool FormDeleteObject(nint obj);

	[DllImport("msimg32.dll", EntryPoint = "AlphaBlend", SetLastError = true)]
	private static extern bool FormAlphaBlend(nint target, int x, int y, int width, int height, nint source, int sx, int sy, int sw, int sh, FormBlend blend);
}
