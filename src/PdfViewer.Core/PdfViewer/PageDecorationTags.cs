using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfViewer;

public static class PageDecorationTags
{
	public const string Watermark = "LYPDF_Watermark";

	public const string HeaderFooter = "LYPDF_HeaderFooter";

	public static void Mark(nint pageObject, string kind)
	{
		ValidateKind(kind);
		if (pageObject == IntPtr.Zero || FPDFPageObj_AddMark(pageObject, kind) == IntPtr.Zero)
		{
			throw new IOException("无法标记页面装饰内容。");
		}
	}

	public static bool HasMark(nint pageObject, string kind)
	{
		ValidateKind(kind);
		int num = FPDFPageObj_CountMarks(pageObject);
		for (uint num2 = 0u; num2 < num; num2++)
		{
			nint mark = FPDFPageObj_GetMark(pageObject, num2);
			bool flag = FPDFPageObjMark_GetName(mark, null, 0u, out var required) == 0;
			if (!flag)
			{
				bool flag2 = ((required > 4096 || required == 0));
				flag = flag2;
			}
			if (!flag)
			{
				byte[] array = new byte[required];
				if (FPDFPageObjMark_GetName(mark, array, required, out var _) != 0 && string.Equals(Encoding.Unicode.GetString(array).TrimEnd('\0'), kind, StringComparison.Ordinal))
				{
					return true;
				}
			}
		}
		return false;
	}

	public static void ValidateRemoval(PdfDocument document, int pageIndex, string kind)
	{
		ValidateKind(kind);
		if (pageIndex < 0 || pageIndex >= document.PageCount)
		{
			throw new ArgumentOutOfRangeException("pageIndex");
		}
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("无法载入页面装饰内容。");
		}
		try
		{
			ValidateRemovalOnPage(num, kind);
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static void ValidateRemovalOnPage(nint page, string kind)
	{
		int visited = 0;
		int i = 0;
		for (int num = PdfiumNative.FPDFPage_CountObjects(page); i < num; i++)
		{
			Scan(PdfiumNative.FPDFPage_GetObject(page, i), 0);
		}
		void Scan(nint obj, int depth)
		{
			if (++visited > 500000)
			{
				throw new IOException("页面装饰内容对象过多。");
			}
			if (depth > 32)
			{
				throw new IOException("页面装饰内容嵌套过深。");
			}
			if (HasMark(obj, kind))
			{
				if (depth > 0)
				{
					throw new IOException("目标内容位于可能跨页共享的 Form 内，已停止删除。请在编辑模式中确认并删除所属的完整组。");
				}
			}
			else if (PdfiumNative.FPDFPageObj_GetType(obj) == 5)
			{
				int j = 0;
				for (int num2 = PdfiumNative.FPDFFormObj_CountObjects(obj); j < num2; j++)
				{
					Scan(PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)j), depth + 1);
				}
			}
		}
	}

	public static int Remove(PdfDocument document, int pageIndex, string kind)
	{
		ValidateKind(kind);
		if (pageIndex < 0 || pageIndex >= document.PageCount)
		{
			throw new ArgumentOutOfRangeException("pageIndex");
		}
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("无法载入页面装饰内容。");
		}
		try
		{
			ValidateRemovalOnPage(num, kind);
			int num2 = 0;
			for (int num3 = PdfiumNative.FPDFPage_CountObjects(num) - 1; num3 >= 0; num3--)
			{
				nint num4 = PdfiumNative.FPDFPage_GetObject(num, num3);
				if (num4 != IntPtr.Zero && HasMark(num4, kind))
				{
					if (PdfiumNative.FPDFPage_RemoveObject(num, num4) == 0)
					{
						throw new IOException("无法删除页面装饰内容。");
					}
					PdfiumNative.FPDFPageObj_Destroy(num4);
					num2++;
				}
			}
			if (num2 > 0 && PdfiumNative.FPDFPage_GenerateContent(num) == 0)
			{
				throw new IOException("无法保存页面装饰内容变更。");
			}
			if (kind == "LYPDF_Watermark")
			{
				for (int num5 = PdfiumNative.FPDFPage_GetAnnotCount(num) - 1; num5 >= 0; num5--)
				{
					nint num6 = PdfiumNative.FPDFPage_GetAnnot(num, num5);
					bool flag = false;
					try
					{
						if (num6 != IntPtr.Zero)
						{
							flag = PdfiumNative.FPDFAnnot_GetSubtype(num6) == 24;
						}
					}
					finally
					{
						if (num6 != IntPtr.Zero)
						{
							PdfiumNative.FPDFPage_CloseAnnot(num6);
						}
					}
					if (flag)
					{
						if (PdfiumNative.FPDFPage_RemoveAnnot(num, num5) == 0)
						{
							throw new IOException("无法删除标准水印批注。");
						}
						num2++;
					}
				}
			}
			return num2;
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static void ValidateKind(string kind)
	{
		if (kind != "LYPDF_Watermark" && kind != "LYPDF_HeaderFooter")
		{
			throw new ArgumentException("未知页面装饰类型。", "kind");
		}
	}

	[DllImport("pdfium", CharSet = CharSet.Ansi)]
	private static extern nint FPDFPageObj_AddMark(nint obj, string name);

	[DllImport("pdfium")]
	private static extern int FPDFPageObj_CountMarks(nint obj);

	[DllImport("pdfium")]
	private static extern nint FPDFPageObj_GetMark(nint obj, uint index);

	[DllImport("pdfium")]
	private static extern int FPDFPageObjMark_GetName(nint mark, [Out] byte[]? buffer, uint length, out uint required);
}
