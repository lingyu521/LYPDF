using System;
using System.Runtime.InteropServices;

namespace PdfViewer;

internal static class PdfAssemblyLayers
{
	[DllImport("pdfium.dll")]
	private static extern int FPDF_ImportPagesByIndexWithLayers(nint destination, nint source, int[] pages, uint count, int index);

	[DllImport("pdfium.dll")]
	private static extern int FPDF_ImportPagesByIndexWithLayerPolicy(nint destination, nint source, int[] pages, uint count, int index, int flags);

	internal static void Import(nint destination, PdfAssemblyInput input, int index, bool mergeSameNames)
	{
		int num;
		try
		{
			num = (mergeSameNames ? FPDF_ImportPagesByIndexWithLayerPolicy(destination, input.Document.DocPtr, input.Pages, (uint)input.Pages.Length, index, 1) : FPDF_ImportPagesByIndexWithLayers(destination, input.Document.DocPtr, input.Pages, (uint)input.Pages.Length, index));
		}
		catch (EntryPointNotFoundException inner)
		{
			throw new PdfAssemblyLayerException("当前 PDF 内核不支持保留图层的页面导入，请更新软件。", input.Name, inner);
		}
		string reason;
		switch (num)
		{
		case 1:
			return;
		case -1:
			reason = "图层对象或内容关联无效，已停止操作以避免丢失图层。";
			break;
		case -2:
			reason = "图层全局配置无法安全合并，已停止操作以避免改变显示规则。";
			break;
		default:
			reason = "导入页面失败。";
			break;
		}
		throw new PdfAssemblyLayerException(reason, input.Name);
	}
}
