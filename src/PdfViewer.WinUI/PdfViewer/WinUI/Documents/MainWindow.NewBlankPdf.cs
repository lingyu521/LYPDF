using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async void MenuNewBlankPdf_Click(object sender, RoutedEventArgs e)
	{
		if (_shutdownRequested || _closePromptActive || _documentOutputBusy || DialogHost.IsOpen)
			return;
		try
		{
			if (!CanOpenNewBlankPdf())
				return;
			InsertPagesDialog? options = await InsertPagesDialog.ShowNewDocumentAsync(RootGrid);
			if (options != null)
				await CreateAndOpenBlankPdfAsync(options.Preset, options.Orientation, options.PageCount);
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.LF($"新建空白 PDF 失败：{error.Message}");
			Logger.Warn("[NEW-BLANK-PDF] " + error.Message);
		}
	}

	private bool CanOpenNewBlankPdf()
	{
		if (!_book.IsFull)
			return true;
		TxtStatus.Text = UiText.LF($"最多同时打开 {20} 个文档，请先关闭部分页签");
		return false;
	}

	private async Task<bool> CreateAndOpenBlankPdfAsync(PageSizePreset preset, PageOrientation orientation, int pageCount)
	{
		if (_shutdownRequested || _closePromptActive || _documentOutputBusy || !CanOpenNewBlankPdf())
			return false;
		(double width, double height) = preset.GetPt(orientation);
		_documentOutputBusy = true;
		try
		{
			byte[] bytes = await Task.Run(() => PdfBlankDocument.CreateBytes(width, height, pageCount));
			return await OpenPdfCoreAsync(null, () => new PdfDocument(bytes), forceReload: false, assemblyOutput: false, operation: null);
		}
		finally
		{
			_documentOutputBusy = false;
		}
	}
}
