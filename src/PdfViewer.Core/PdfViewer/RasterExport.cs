using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PdfViewer;

public static class RasterExport
{
	public static readonly int[] Dpis = new int[6] { 72, 96, 150, 200, 300, 600 };

	public static RasterPagePlan Plan(int page, double widthPt, double heightPt, int dpi, int scale)
	{
		bool flag = !Dpis.Contains(dpi);
		if (!flag)
		{
			bool flag2 = (((uint)(scale - 1) <= 1u || scale == 4));
			flag = !flag2;
		}
		if (flag || !double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0.0 || heightPt <= 0.0)
		{
			throw new ArgumentException("页面尺寸、DPI 或倍数无效。");
		}
		return checked(new RasterPagePlan(page, (int)Math.Ceiling(widthPt * (double)dpi * (double)scale / 72.0), (int)Math.Ceiling(heightPt * (double)dpi * (double)scale / 72.0), widthPt, heightPt));
	}

	public static (int Width, int Height) ImageSize(IReadOnlyList<RasterPagePlan> pages, bool joined, RasterFormat format)
	{
		if (pages.Count == 0)
		{
			throw new ArgumentException("请选择输出页面。");
		}
		int num = pages.Max((RasterPagePlan p) => p.Width);
		int num2 = (joined ? checked((int)((IEnumerable<RasterPagePlan>)pages).Sum((Func<RasterPagePlan, long>)((RasterPagePlan p) => p.Height))) : pages.Max((RasterPagePlan p) => p.Height));
		if (num <= 0 || num2 <= 0 || num > 1000000 || num2 > 1000000 || (long)num * (long)num2 > 1000000000)
		{
			throw new ArgumentException("输出图片过大（单图最多十亿像素、单边一百万像素），请降低 DPI/倍数或逐页输出。");
		}
		if (format == RasterFormat.Jpg && (num > 65535 || num2 > 65535))
		{
			throw new ArgumentException("JPG 单边不能超过 65535 像素，请改用 PNG 或逐页输出。");
		}
		return (Width: num, Height: num2);
	}

	public static void ConvertColor(Span<byte> bgra, RasterColor mode)
	{
		if (mode != RasterColor.Color)
		{
			for (int i = 0; i < bgra.Length; i += 4)
			{
				int num = bgra[i + 2] * 77 + bgra[i + 1] * 150 + bgra[i] * 29 + 128 >> 8;
				byte b = (byte)((mode == RasterColor.BlackWhite) ? ((num >= 128) ? 255u : 0u) : ((uint)num));
				bgra[i] = (bgra[i + 1] = (bgra[i + 2] = b));
			}
		}
	}

	public static byte[] RenderBlock(nint page, RasterPagePlan plan, int x, int y, int width, int height, RasterColor color, int rotation = 0, PdfDocument? source = null)
		=> RenderBlockCore(page, plan, x, y, width, height, color, rotation, source, null)!;

	// An interrupted preview is discarded before its pixels can be copied or published.
	// The caller holds the PDFium gate for the full lifetime of the progressive context.
	public static byte[]? RenderInteractivePreview(PdfDocument source, nint page, int width, int height,
		int rotation, Func<bool> shouldYield, bool showAnnotations = true)
		=> RenderBlockCore(page, new RasterPagePlan(0, width, height, 0, 0), 0, 0, width, height,
			RasterColor.Color, rotation, source, shouldYield, showAnnotations);

	private static byte[]? RenderBlockCore(nint page, RasterPagePlan plan, int x, int y, int width, int height,
		RasterColor color, int rotation, PdfDocument? source, Func<bool>? shouldYield, bool showAnnotations = true)
	{
		if (page == IntPtr.Zero || x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > plan.Width || y + height > plan.Height)
		{
			throw new ArgumentOutOfRangeException("width");
		}
		nint num = PdfiumNative.FPDFBitmap_CreateEx(width, height, 4, IntPtr.Zero, 0);
		if (num == IntPtr.Zero)
		{
			throw new IOException("无法分配导出分块位图。");
		}
		try
		{
			PdfiumNative.FPDFBitmap_FillRect(num, 0, 0, width, height, uint.MaxValue);
			int quarterTurns = rotation / 90;
			int flags = PdfiumNative.RenderFlags | (showAnnotations ? PdfiumNative.FPDF_RENDER_ANNOT : 0);
			if (shouldYield == null)
				PdfiumNative.FPDF_RenderPageBitmap(num, page, -x, -y, plan.Width, plan.Height, quarterTurns, flags);
			else if (!DrawInteractivePreview(num, page, plan.Width, plan.Height, quarterTurns, flags, shouldYield))
				return null;

			source?.DrawFormFields(page, num, -x, -y, plan.Width, plan.Height, quarterTurns, PdfiumNative.RenderFlags);
			if (shouldYield?.Invoke() == true)
				return null;
			int num2 = PdfiumNative.FPDFBitmap_GetStride(num);
			byte[] array = new byte[checked(width * height * 4)];
			nint num3 = PdfiumNative.FPDFBitmap_GetBuffer(num);
			for (int i = 0; i < height; i++)
			{
				Marshal.Copy(num3 + i * num2, array, i * width * 4, width * 4);
			}
			ConvertColor(array, color);
			return array;
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int ProgressivePauseCallback(ref PdfiumNative.ProgressiveRenderPause pause);

	private sealed class InteractivePause(Func<bool> shouldYield)
	{
		private bool _interrupted;
		internal bool ShouldYield() => _interrupted = _interrupted || shouldYield();
	}

	private static readonly ProgressivePauseCallback PreviewPause = static (ref PdfiumNative.ProgressiveRenderPause pause) =>
		((InteractivePause)GCHandle.FromIntPtr(pause.User).Target!).ShouldYield() ? 1 : 0;
	private static readonly nint PreviewPauseAddress = Marshal.GetFunctionPointerForDelegate(PreviewPause);

	private static bool DrawInteractivePreview(nint bitmap, nint page, int width, int height, int rotation,
		int flags, Func<bool> shouldYield)
	{
		const int toBeContinued = 1;
		const int done = 2;
		if (shouldYield())
			return false;

		var state = new InteractivePause(shouldYield);
		GCHandle handle = GCHandle.Alloc(state);
		try
		{
			var pause = new PdfiumNative.ProgressiveRenderPause
			{
				Version = 1,
				Callback = PreviewPauseAddress,
				User = GCHandle.ToIntPtr(handle)
			};
			try
			{
				int status = PdfiumNative.FPDF_RenderPageBitmap_Start(bitmap, page, 0, 0, width, height, rotation, flags, ref pause);
				while (status == toBeContinued && !state.ShouldYield())
					status = PdfiumNative.FPDF_RenderPage_Continue(page, ref pause);
				if (state.ShouldYield())
					return false;
				if (status != done)
					throw new IOException("无法绘制页面预览。");
				return true;
			}
			finally
			{
				PdfiumNative.FPDF_RenderPage_Close(page);
			}
		}
		finally
		{
			handle.Free();
		}
	}

	public static void WritePdf(Stream output, PdfDocument source, IReadOnlyList<RasterPagePlan> pages, RasterColor color, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null, bool includeLineWeights = true, Action<int, int>? blockProgress = null, RasterRenderSource? preparedSource = null)
	{
		if (!output.CanSeek || pages.Count == 0)
		{
			throw new ArgumentException("输出需要可定位流和至少一页。");
		}
		if (preparedSource != null && (preparedSource.Source != source || preparedSource.IncludeLineWeights != includeLineWeights))
		{
			throw new ArgumentException("Raster render source mismatch.");
		}
		using RasterRenderSource rasterRenderSource = ((preparedSource == null) ? new RasterRenderSource(source, includeLineWeights) : null);
		RasterRenderSource renderer = preparedSource ?? rasterRenderSource;
		WritePdfPages(output, pages.Select((RasterPagePlan plan) => new RasterPdfSourcePage(renderer, plan)).ToArray(), color, cancellation, progress, blockProgress);
	}

	internal static void WritePdfPages(Stream output, IReadOnlyList<RasterPdfSourcePage> pages, RasterColor color, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null, Action<int, int>? blockProgress = null)
	{
		if (!output.CanSeek || !output.CanWrite || pages.Count == 0)
		{
			throw new ArgumentException("输出需要可定位流和至少一页。");
		}
		foreach (RasterPdfSourcePage page in pages)
		{
			if (!double.IsFinite(page.Plan.WidthPt) || !double.IsFinite(page.Plan.HeightPt) || page.Plan.WidthPt <= 0.0 || page.Plan.HeightPt <= 0.0)
			{
				throw new ArgumentException("页面尺寸、DPI 或倍数无效。");
			}
			ImageSize([page.Plan], joined: false, RasterFormat.Png);
		}
		cancellation.ThrowIfCancellationRequested();
		List<long> offsets = new List<long> { 0L };
		List<int> list = new List<int>();
		int num = Reserve();
		int num2 = Reserve();
		Text("%PDF-1.7\n%LYPDF image-only export\n");
		int num3 = 0;
		int num4 = 0;
		int arg;
		checked
		{
			arg = pages.Where((RasterPdfSourcePage item) => item.Renderer != null).Sum((RasterPdfSourcePage item) => unchecked(checked(item.Plan.Width + 1023) / 1024) * unchecked(checked(item.Plan.Height + 1023) / 1024));
			progress?.Invoke(0, pages.Count);
			blockProgress?.Invoke(0, arg);
		}
		foreach (RasterPdfSourcePage page2 in pages)
		{
			RasterPagePlan plan = page2.Plan;
			cancellation.ThrowIfCancellationRequested();
			int num5 = Reserve();
			int num6 = Reserve();
			list.Add(num5);
			StringBuilder stringBuilder = new StringBuilder();
			StringBuilder stringBuilder2 = new StringBuilder();
			int value = 0;
			RasterRenderSource renderer = page2.Renderer;
			PdfDocument pdfDocument = renderer?.Document;
			nint num7 = renderer?.OpenPage(plan.Page, cancellation) ?? IntPtr.Zero;
			if (renderer != null && num7 == IntPtr.Zero)
			{
				throw new IOException("无法载入输出页面。");
			}
			try
			{
				int num8 = 0;
				while (renderer != null && num8 < plan.Height)
				{
					for (int num9 = 0; num9 < plan.Width; num9 += 1024)
					{
						cancellation.ThrowIfCancellationRequested();
						int num10 = Math.Min(1024, plan.Width - num9);
						int num11 = Math.Min(1024, plan.Height - num8);
						int num12 = Reserve();
						int num13 = Reserve();
						byte[] array = RenderBlock(num7, plan, num9, num8, num10, num11, color, page2.Rotation, pdfDocument);
						Begin(num12);
						bool flag = color != RasterColor.Color;
						Text($"<< /Type /XObject /Subtype /Image /Width {num10} /Height {num11} /ColorSpace /{(flag ? "DeviceGray" : "DeviceRGB")} /BitsPerComponent 8 /Filter /FlateDecode /Length {num13} 0 R >>\nstream\n");
						long position = output.Position;
						using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
						{
							byte[] array2 = new byte[num10 * (flag ? 1 : 3)];
							for (int num14 = 0; num14 < num11; num14++)
							{
								cancellation.ThrowIfCancellationRequested();
								for (int num15 = 0; num15 < num10; num15++)
								{
									int num16 = (num14 * num10 + num15) * 4;
									if (flag)
									{
										array2[num15] = array[num16];
										continue;
									}
									array2[num15 * 3] = array[num16 + 2];
									array2[num15 * 3 + 1] = array[num16 + 1];
									array2[num15 * 3 + 2] = array[num16];
								}
								zLibStream.Write(array2);
							}
						}
						long num17 = output.Position - position;
						Text("\nendstream\nendobj\n");
						Obj(num13, num17.ToString(CultureInfo.InvariantCulture));
						StringBuilder stringBuilder3 = stringBuilder;
						StringBuilder stringBuilder4 = stringBuilder3;
						StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(9, 2, stringBuilder3);
						handler.AppendLiteral("/Im");
						handler.AppendFormatted(value);
						handler.AppendLiteral(" ");
						handler.AppendFormatted(num12);
						handler.AppendLiteral(" 0 R ");
						stringBuilder4.Append(ref handler);
						double num18 = plan.WidthPt / (double)plan.Width;
						double num19 = plan.HeightPt / (double)plan.Height;
						stringBuilder3 = stringBuilder2;
						StringBuilder stringBuilder5 = stringBuilder3;
						handler = new StringBuilder.AppendInterpolatedStringHandler(22, 5, stringBuilder3);
						handler.AppendLiteral("q ");
						handler.AppendFormatted(N((double)num10 * num18));
						handler.AppendLiteral(" 0 0 ");
						handler.AppendFormatted(N((double)num11 * num19));
						handler.AppendLiteral(" ");
						handler.AppendFormatted(N((double)num9 * num18));
						handler.AppendLiteral(" ");
						handler.AppendFormatted(N(plan.HeightPt - (double)(num8 + num11) * num19));
						handler.AppendLiteral(" cm /Im");
						handler.AppendFormatted(value++);
						handler.AppendLiteral(" Do Q\n");
						stringBuilder5.Append(ref handler);
						blockProgress?.Invoke(++num4, arg);
						cancellation.ThrowIfCancellationRequested();
					}
					num8 += 1024;
				}
			}
			finally
			{
				if (num7 != IntPtr.Zero)
				{
					pdfDocument.ClosePage(num7);
				}
			}
			Obj(num5, $"<< /Type /Page /Parent {num2} 0 R /MediaBox [0 0 {N(plan.WidthPt)} {N(plan.HeightPt)}] /Resources << /XObject << {stringBuilder} >> >> /Contents {num6} 0 R >>");
			Obj(num6, $"<< /Length {Encoding.ASCII.GetByteCount(stringBuilder2.ToString())} >>\nstream\n{stringBuilder2}endstream");
			progress?.Invoke(++num3, pages.Count);
			cancellation.ThrowIfCancellationRequested();
		}
		Obj(num, $"<< /Type /Catalog /Pages {num2} 0 R >>");
		Obj(num2, $"<< /Type /Pages /Kids [{string.Join(" ", list.Select((int id) => $"{id} 0 R"))}] /Count {list.Count} >>");
		long position2 = output.Position;
		Text($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
		for (int num20 = 1; num20 < offsets.Count; num20++)
		{
			Text(offsets[num20].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
		}
		Text($"trailer\n<< /Size {offsets.Count} /Root {num} 0 R >>\nstartxref\n{position2}\n%%EOF\n");
		cancellation.ThrowIfCancellationRequested();
		void Begin(int id)
		{
			offsets[id] = output.Position;
			Text($"{id} 0 obj\n");
		}
		static string N(double n)
		{
			return n.ToString("0.########", CultureInfo.InvariantCulture);
		}
		void Obj(int id, string text)
		{
			Begin(id);
			Text(text + "\nendobj\n");
		}
		int Reserve()
		{
			offsets.Add(0L);
			return offsets.Count - 1;
		}
		void Text(string s)
		{
			output.Write(Encoding.ASCII.GetBytes(s));
		}
	}
}
