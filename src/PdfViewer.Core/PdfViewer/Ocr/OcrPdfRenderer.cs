using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PdfViewer.Cad;

namespace PdfViewer.Ocr;

public static class OcrPdfRenderer
{
	public static OcrPageFrame Frame(PdfDocument doc, int page)
	{
		nint num = PdfiumNative.FPDF_LoadPageMetadata(doc.DocPtr, page);
		if (num == IntPtr.Zero)
		{
			throw new IOException("无法读取 OCR 页面。");
		}
		try
		{
			PdfRect? pdfRect = null;
			if (PdfiumNative.FPDFPage_GetMediaBox(num, out var left, out var bottom, out var right, out var top) && new float[4] { left, bottom, right, top }.All(float.IsFinite) && left != right && bottom != top)
			{
				pdfRect = new PdfRect(Math.Min(left, right), Math.Min(bottom, top), Math.Abs((double)right - (double)left), Math.Abs((double)top - (double)bottom));
			}
			PdfRect? pdfRect2 = pdfRect;
			if (!pdfRect2.HasValue)
			{
				pdfRect = CadPdfPageUnits.ReadMediaBox(doc, page);
			}
			if (pdfRect.HasValue)
			{
				PdfRect valueOrDefault = pdfRect.GetValueOrDefault();
				if (!PdfiumNative.FPDF_GetPageBoundingBox(num, out var rect) || !new float[4] { rect.left, rect.bottom, rect.right, rect.top }.All(float.IsFinite) || rect.right <= rect.left || rect.top <= rect.bottom)
				{
					throw new IOException("OCR 页面裁剪边界无效。");
				}
				return new OcrPageFrame(valueOrDefault.X, valueOrDefault.Y, valueOrDefault.Width, valueOrDefault.Height, rect.left, rect.bottom, rect.right - rect.left, rect.top - rect.bottom, doc.GetPageRotation(page));
			}
			throw new IOException("无效 MediaBox。");
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	public static OcrBitmap Render(PdfDocument doc, int page, OcrPageFrame frame, PdfRect displayRegion, OcrQuality quality, double? dpi = null, bool includeAnnotations = true, bool reuseCachedPage = false)
	{
		ValidateRegion(displayRegion);
		double num = dpi ?? ((double)((quality == OcrQuality.SmallText) ? 400 : 250));
		if (!double.IsFinite(num) || num < 72.0 || num > 600.0)
		{
			throw new ArgumentOutOfRangeException("dpi");
		}
		double val = Math.Min(num / 72.0, Math.Min(4096.0 / Math.Max(1.0, displayRegion.Width), 4096.0 / Math.Max(1.0, displayRegion.Height)));
		val = Math.Min(val, Math.Sqrt(4000000.0 / Math.Max(1.0, displayRegion.Width * displayRegion.Height)));
		int num2 = (int)Math.Ceiling(displayRegion.Width * val);
		int num3 = (int)Math.Ceiling(displayRegion.Height * val);
		if (num2 < 1 || num3 < 1 || num2 > 4096 || num3 > 4096 || (long)num2 * (long)num3 > 4100000)
		{
			throw new IOException("OCR 图像区域无效或过大。");
		}
		nint num4 = (reuseCachedPage ? doc.AcquirePage(page) : doc.OpenPage(page));
		if (num4 == IntPtr.Zero)
		{
			throw new IOException("无法渲染 OCR 页面。");
		}
		nint num5 = IntPtr.Zero;
		try
		{
			num5 = PdfiumNative.FPDFBitmap_CreateEx(num2, num3, 4, IntPtr.Zero, 0);
			if (num5 == IntPtr.Zero)
			{
				throw new OutOfMemoryException("OCR 图像内存不足。");
			}
			PdfiumNative.FPDFBitmap_FillRect(num5, 0, 0, num2, num3, uint.MaxValue);
			double num6 = frame.CropPage.DisplayWidth * val;
			double num7 = frame.CropPage.DisplayHeight * val;
			if (!double.IsFinite(num6) || !double.IsFinite(num7) || num6 > 2147483647.0 || num7 > 2147483647.0 || num6 < 1.0 || num7 < 1.0)
			{
				throw new IOException("OCR 页面尺寸超出渲染范围。");
			}
			int num8 = (int)Math.Round(num6);
			int num9 = (int)Math.Round(num7);
			int flags = (includeAnnotations ? PdfiumNative.RenderFlags : (PdfiumNative.RenderFlags & -2));
			PdfiumNative.FPDF_RenderPageBitmap(num5, num4, -(int)Math.Round(displayRegion.X * val), -(int)Math.Round(displayRegion.Y * val), num8, num9, 0, flags);
			if (includeAnnotations)
			{
				doc.DrawFormFields(num4, num5, -(int)Math.Round(displayRegion.X * val), -(int)Math.Round(displayRegion.Y * val), num8, num9, 0, flags);
			}
			byte[] array = new byte[num2 * num3 * 4];
			Marshal.Copy(PdfiumNative.FPDFBitmap_GetBuffer(num5), array, 0, array.Length);
			return new OcrBitmap(array, num2, num3);
		}
		finally
		{
			if (num5 != IntPtr.Zero)
			{
				PdfiumNative.FPDFBitmap_Destroy(num5);
			}
			if (!reuseCachedPage)
			{
				doc.ClosePage(num4);
			}
		}
	}

	public static void ValidateRegion(PdfRect r)
	{
		if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height) || r.Width <= 0.0 || r.Height <= 0.0)
		{
			throw new ArgumentException("OCR 区域无效。");
		}
	}

	public static IReadOnlyList<PdfRect> Tiles(PdfRect display, double tile = 600.0, double overlap = 30.0)
	{
		ValidateRegion(display);
		if (!double.IsFinite(tile) || !double.IsFinite(overlap) || tile <= 0.0 || overlap < 0.0 || tile <= overlap)
		{
			throw new ArgumentOutOfRangeException("tile");
		}
		if (display.Width / (tile - overlap) * display.Height / (tile - overlap) > 4096.0)
		{
			throw new ArgumentException("OCR 页面过大，请框选较小区域。");
		}
		List<PdfRect> list = new List<PdfRect>();
		double num = display.X + display.Width;
		double num2 = display.Y + display.Height;
		double num3 = display.Y;
		while (true)
		{
			double num4 = display.X;
			while (true)
			{
				list.Add(new PdfRect(num4, num3, Math.Min(tile, num - num4), Math.Min(tile, num2 - num3)));
				if (num4 + tile >= num)
				{
					break;
				}
				num4 += tile - overlap;
			}
			if (num3 + tile >= num2)
			{
				break;
			}
			num3 += tile - overlap;
		}
		return list;
	}
}
