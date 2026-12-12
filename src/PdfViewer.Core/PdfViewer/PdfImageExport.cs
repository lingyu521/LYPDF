using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PdfViewer;

public static class PdfImageExport
{
	public static (bool Ok, long Bytes, string? Error) WriteSinglePage(byte[] bgra, int w, int h, double pageWidthPt, double pageHeightPt, Stream target)
	{
		if (bgra == null)
		{
			return (Ok: false, Bytes: 0L, Error: "位图为空");
		}
		if (w <= 0 || h <= 0)
		{
			return (Ok: false, Bytes: 0L, Error: $"位图尺寸非法：{w}×{h}");
		}
		if (bgra.Length < (long)w * (long)h * 4)
		{
			return (Ok: false, Bytes: 0L, Error: $"像素数组长度不足：{bgra.Length} < {w * h * 4}");
		}
		if (pageWidthPt <= 0.0 || pageHeightPt <= 0.0)
		{
			return (Ok: false, Bytes: 0L, Error: "页尺寸非法");
		}
		nint num = IntPtr.Zero;
		nint zero = IntPtr.Zero;
		nint num2 = IntPtr.Zero;
		GCHandle gCHandle = default;
		try
		{
			num = PdfiumNative.FPDF_CreateNewDocument();
			if (num == IntPtr.Zero)
			{
				return (Ok: false, Bytes: 0L, Error: "FPDF_CreateNewDocument 失败");
			}
			zero = PdfiumNative.FPDFPage_New(num, 0, pageWidthPt, pageHeightPt);
			if (zero == IntPtr.Zero)
			{
				return (Ok: false, Bytes: 0L, Error: "FPDFPage_New 失败");
			}
			gCHandle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
			num2 = PdfiumNative.FPDFBitmap_CreateEx(w, h, 4, gCHandle.AddrOfPinnedObject(), w * 4);
			if (num2 == IntPtr.Zero)
			{
				return (Ok: false, Bytes: 0L, Error: "FPDFBitmap_CreateEx 失败");
			}
			nint num3 = PdfiumNative.FPDFPageObj_NewImageObj(num);
			if (num3 == IntPtr.Zero)
			{
				return (Ok: false, Bytes: 0L, Error: "FPDFPageObj_NewImageObj 失败");
			}
			PdfiumNative.FPDFImageObj_SetBitmap(zero, 0, num3, num2);
			PdfiumNative.FPDFImageObj_SetMatrix(num3, pageWidthPt, 0.0, 0.0, pageHeightPt, 0.0, 0.0);
			PdfiumNative.FPDFPage_InsertObject(zero, num3);
			if (PdfiumNative.FPDFPage_GenerateContent(zero) == 0)
			{
				return (Ok: false, Bytes: 0L, Error: "FPDFPage_GenerateContent 失败");
			}
			var (flag, item) = PdfiumSave.SaveTo(num, target);
			return flag ? (Ok: true, Bytes: item, Error: null) : (Ok: false, Bytes: item, Error: "FPDF_SaveAsCopy 失败");
		}
		catch (Exception ex)
		{
			return (Ok: false, Bytes: 0L, Error: ex.Message);
		}
		finally
		{
			if (num2 != IntPtr.Zero)
			{
				PdfiumNative.FPDFBitmap_Destroy(num2);
			}
			if (gCHandle.IsAllocated)
			{
				gCHandle.Free();
			}
			if (num != IntPtr.Zero)
			{
				PdfiumNative.FPDF_CloseDocument(num);
			}
		}
	}
}
