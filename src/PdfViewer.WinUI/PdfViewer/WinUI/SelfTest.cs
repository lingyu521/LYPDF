using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfViewer.WinUI;

internal static class SelfTest
{
	public static int RunCoreBench(string[] args)
	{
		try
		{
			Console.OutputEncoding = Encoding.UTF8;
		}
		catch
		{
		}
		string text = ArgVal(args, 1) ?? "";
		double num = ArgNum(args, 2, 1.0);
		int num2 = (int)ArgNum(args, 3, 0.0);
		int num3 = (int)ArgNum(args, 4, 3.0);
		Console.WriteLine("=== LYPDF.WinUI --selftest：Core 渲染计时（与 WPF 侧同一份 PdfViewer.Core）===");
		if (!File.Exists(text))
		{
			Console.WriteLine("SELFTEST_FAIL 找不到样本：" + text);
			return 1;
		}
		Console.WriteLine($"pdf={Path.GetFileName(text)}  page={num2}  zoom={num:F2}  iters={num3}");
		Stopwatch stopwatch = Stopwatch.StartNew();
		using PdfDocument pdfDocument = new PdfDocument(text);
		stopwatch.Stop();
		var (value, value2) = pdfDocument.GetPageSize(num2);
		Console.WriteLine($"open            : {stopwatch.Elapsed.TotalMilliseconds,8:F1} ms   pageCount={pdfDocument.PageCount}  size={value:F0}x{value2:F0} pt");
		Stopwatch stopwatch2 = Stopwatch.StartNew();
		RenderedBitmap renderedBitmap = pdfDocument.Render(num2, num, 0);
		stopwatch2.Stop();
		double num4 = double.MaxValue;
		double num5 = 0.0;
		for (int i = 0; i < num3; i++)
		{
			Stopwatch stopwatch3 = Stopwatch.StartNew();
			RenderedBitmap renderedBitmap2 = pdfDocument.Render(num2, num, 0);
			stopwatch3.Stop();
			double totalMilliseconds = stopwatch3.Elapsed.TotalMilliseconds;
			num4 = Math.Min(num4, totalMilliseconds);
			num5 += totalMilliseconds;
			if (i == 0)
			{
				Console.WriteLine($"Render#1 warm   : {totalMilliseconds,8:F1} ms   {renderedBitmap2.Width}x{renderedBitmap2.Height}  ink={Ink(renderedBitmap2.Pixels):F2}%");
			}
			else
			{
				Console.WriteLine($"Render#{i + 1} warm   : {totalMilliseconds,8:F1} ms");
			}
		}
		Console.WriteLine($"Render#0 cold   : {stopwatch2.Elapsed.TotalMilliseconds,8:F1} ms   {renderedBitmap.Width}x{renderedBitmap.Height}  ink={Ink(renderedBitmap.Pixels):F2}%");
		Console.WriteLine($"warm 平均/最好  : {num5 / (double)num3:F1} / {num4:F1} ms");
		Console.WriteLine($"像素数          : {renderedBitmap.Width * renderedBitmap.Height:N0}（{(double)(renderedBitmap.Width * renderedBitmap.Height) * 4.0 / 1048576.0:F1} MiB BGRA）");
		if (renderedBitmap.Pixels.Length != renderedBitmap.Width * renderedBitmap.Height * 4)
		{
			Console.WriteLine("SELFTEST_FAIL 像素缓冲长度与 w*h*4 不符");
			return 1;
		}
		Console.WriteLine("SELFTEST_OK");
		return 0;
	}

	public static int RunUiBench(string[] args)
	{
		try
		{
			Console.OutputEncoding = Encoding.UTF8;
		}
		catch
		{
		}
		int num = (int)ArgNum(args, 1, 4493.0);
		int num2 = (int)ArgNum(args, 2, 3179.0);
		int num3 = (int)ArgNum(args, 3, 20.0);
		Console.WriteLine("=== LYPDF.WinUI --selftest-ui：WriteableBitmap 出屏通道计时（不创建窗口）===");
		Console.WriteLine($"buffer={num}x{num2}（{(double)(num * num2) * 4.0 / 1048576.0:F1} MiB）  iters={num3}");
		byte[] src = new byte[num * num2 * 4];
		Stopwatch stopwatch = Stopwatch.StartNew();
		WriteableBitmap wb = new WriteableBitmap(num, num2);
		stopwatch.Stop();
		Console.WriteLine($"WriteableBitmap 创建 : {stopwatch.Elapsed.TotalMilliseconds,8:F1} ms");
		double num4 = double.MaxValue;
		double num5 = 0.0;
		for (int i = 0; i < num3; i++)
		{
			Stopwatch stopwatch2 = Stopwatch.StartNew();
			PixelWriter.Copy(wb, src);
			stopwatch2.Stop();
			double totalMilliseconds = stopwatch2.Elapsed.TotalMilliseconds;
			num4 = Math.Min(num4, totalMilliseconds);
			num5 += totalMilliseconds;
		}
		double num6 = num5 / (double)num3;
		double num7 = (double)(num * num2) * 4.0 / 1048576.0;
		Console.WriteLine($"拷贝 平均/最好       : {num6:F2} / {num4:F2} ms   （{num7 / num6 * 1000.0:F0} MiB/s）");
		Console.WriteLine("结论口径：拷贝若 ≪ 渲染耗时，则 UI 层无需换 Win2D/SwapChainPanel；");
		Console.WriteLine("          若可比，则应改用裸指针直写或让引擎渲染进该缓冲（零拷贝）。");
		Console.WriteLine("UI_BENCH_OK");
		return 0;
	}

	public static int RunEndToEnd(string[] args)
	{
		try
		{
			Console.OutputEncoding = Encoding.UTF8;
		}
		catch
		{
		}
		string text = ArgVal(args, 1) ?? "";
		double num = ArgNum(args, 2, 1.0);
		int num2 = (int)ArgNum(args, 3, 0.0);
		Console.WriteLine("=== LYPDF.WinUI --selftest-e2e：渲染 → 出屏 → 回读 全链路 ===");
		if (!File.Exists(text))
		{
			Console.WriteLine("E2E_FAIL 找不到样本：" + text);
			return 1;
		}
		Console.WriteLine($"pdf={Path.GetFileName(text)}  page={num2}  zoom={num:F2}");
		using PdfDocument pdfDocument = new PdfDocument(text);
		Stopwatch stopwatch = Stopwatch.StartNew();
		RenderedBitmap renderedBitmap = pdfDocument.Render(num2, num, 0);
		stopwatch.Stop();
		Stopwatch stopwatch2 = Stopwatch.StartNew();
		WriteableBitmap wb = new WriteableBitmap(renderedBitmap.Width, renderedBitmap.Height);
		PixelWriter.Copy(wb, renderedBitmap.Pixels);
		stopwatch2.Stop();
		byte[] array = new byte[renderedBitmap.Pixels.Length];
		Stopwatch stopwatch3 = Stopwatch.StartNew();
		PixelWriter.ReadBack(wb, array);
		stopwatch3.Stop();
		int num3 = 0;
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i] != renderedBitmap.Pixels[i])
			{
				num3++;
			}
		}
		double num4 = Ink(renderedBitmap.Pixels);
		Console.WriteLine($"渲染            : {stopwatch.Elapsed.TotalMilliseconds,8:F1} ms   {renderedBitmap.Width}x{renderedBitmap.Height}");
		Console.WriteLine($"出屏写入        : {stopwatch2.Elapsed.TotalMilliseconds,8:F1} ms   {(double)(renderedBitmap.Width * renderedBitmap.Height) * 4.0 / 1048576.0:F1} MiB");
		Console.WriteLine($"回读            : {stopwatch3.Elapsed.TotalMilliseconds,8:F1} ms");
		Console.WriteLine($"回读墨量占比    : {num4:F2}%（> 0.1% 才算真的渲染出内容）");
		Console.WriteLine($"回读 vs 源差异  : {num3} 字节（必须 0 = 拷贝逐字节无损）");
		if (num3 != 0)
		{
			Console.WriteLine($"E2E_FAIL 出屏缓冲与渲染结果不一致（{num3} 字节）");
			return 1;
		}
		if (num4 <= 0.1)
		{
			Console.WriteLine("E2E_FAIL 画面几乎全白，渲染或拷贝可能失效");
			return 1;
		}
		Console.WriteLine("E2E_OK  Core 渲染 → WinUI 3 出屏 全链路逐字节一致");
		return 0;
	}

	private static double Ink(byte[] bgra)
	{
		int num = bgra.Length / 4;
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			int num3 = i * 4;
			if (bgra[num3] < 240 || bgra[num3 + 1] < 240 || bgra[num3 + 2] < 240)
			{
				num2++;
			}
		}
		if (num != 0)
		{
			return (double)num2 * 100.0 / (double)num;
		}
		return 0.0;
	}

	private static string? ArgVal(string[] a, int i)
	{
		if (i >= a.Length)
		{
			return null;
		}
		return a[i];
	}

	private static double ArgNum(string[] a, int i, double dflt)
	{
		if (i >= a.Length || !double.TryParse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			return dflt;
		}
		return result;
	}
}
