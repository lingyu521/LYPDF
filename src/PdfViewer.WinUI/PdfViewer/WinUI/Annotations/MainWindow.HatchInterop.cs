using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async void ExportRevuHatches_Click(object sender, RoutedEventArgs args)
	{
		try
		{
			var (data, omitted) = RevuHatchSet.Create(_doc == null
				? Enumerable.Empty<AnnotSpec>() : _annotsByPage.Values.SelectMany(page => page));
			string? path = await FilePickers.PickSaveAsync(this, FilePickers.DirOf(_doc?.FilePath),
				RevuHatchSet.Title, "导出", UiText.L("Revu 填充图案集"), ".bhx");
			if (path == null)
				return;
			await File.WriteAllBytesAsync(path, data);
			TxtStatus.Text = omitted == 0
				? UiText.L("图案集已导出，可在 Revu 中导入。")
				: UiText.LF($"图案集已导出。{omitted} 个同名或复杂图案仍保留在 PDF 中。");
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
		{
			TxtStatus.Text = UiText.LF($"图案集导出失败：{ex.Message}");
		}
	}
}
