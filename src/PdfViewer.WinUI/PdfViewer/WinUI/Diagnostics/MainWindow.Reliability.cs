using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal void ReportPreviousUncleanExit() =>
		TxtStatus.Text = UiText.L("上次运行异常结束。可在“帮助 → 日志和诊断”导出诊断包。");

	private async Task ShowDiagnosticsAsync()
	{
		try
		{
			var diagnostics = ReliabilityDiagnostics.Current;
			string summary = diagnostics == null ? UiText.L("诊断目录不可写。") : await Task.Run(diagnostics.Preview);
			var content = new StackPanel { Spacing = 10 };
			content.Children.Add(new TextBlock { Text = summary, IsTextSelectionEnabled = true });
			content.Children.Add(new TextBlock
			{
				Text = UiText.L("诊断包只包含操作类型、时间、错误代码和版本信息。原始日志可能包含文件路径，请在分享前检查。"),
				TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
			});
			LocalCrashDumps.Candidate? dump = await Task.Run(LocalCrashDumps.Latest);
			var dialog = new ContentDialog
			{
				Title = UiText.L("日志和诊断"),
				Content = content,
				PrimaryButtonText = UiText.L("导出诊断包…"),
				IsPrimaryButtonEnabled = diagnostics != null,
				SecondaryButtonText = UiText.L("打开日志目录"),
				CloseButtonText = UiText.L("关闭")
			};
			var online = OnlineDiagnostics;
			bool showOnline = false;
			if (online != null)
			{
				var previewReport = new Button { Content = UiText.L("查看在线诊断报告…"), Tag = "openOnlineDiagnostics" };
				previewReport.Click += (_, _) => { showOnline = true; dialog.Hide(); };
				content.Children.Add(previewReport);
			}
			bool exportDump = false;
			if (dump != null)
			{
				var selectDump = new Button { Content = UiText.L("另存崩溃小型转储…") };
				selectDump.Click += (_, _) => { exportDump = true; dialog.Hide(); };
				content.Children.Add(selectDump);
			}
			ContentDialogResult choice = await DialogHost.ShowAsync(dialog, RootGrid);
			if (showOnline && online != null)
			{
				await ShowOnlineDiagnosticReportsAsync(online);
				return;
			}
			if (exportDump)
			{
				await ExportCrashDumpAsync(dump!);
				return;
			}
			switch (choice)
			{
			case ContentDialogResult.Primary:
				string? path = await FilePickers.PickSaveAsync(this, null, "LYPDF-diagnostics", UiText.L("保存"), UiText.L("ZIP 文件"), ".zip");
				if (path != null)
				{
					await Task.Run(() => diagnostics!.Export(path));
					TxtStatus.Text = UiText.L("诊断包已导出。");
				}
				break;
			case ContentDialogResult.Secondary:
				string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF");
				Directory.CreateDirectory(folder);
				Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
				break;
			}
		}
		catch (Exception error)
		{
			Logger.Exception("Diagnostics UI", error);
			TxtStatus.Text = UiText.L("无法打开或导出诊断资料。");
		}
	}

	private async Task ExportCrashDumpAsync(LocalCrashDumps.Candidate dump)
	{
		var confirm = new ContentDialog
		{
			Title = UiText.L("另存崩溃小型转储…"),
			Content = new TextBlock
			{
				Text = $"{Path.GetFileName(dump.FilePath)} · {dump.Modified.LocalDateTime:g}\n\n" + UiText.L("转储可能包含文档片段或路径。请先另存到本机，再根据需要决定是否分享。"),
				TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
				MaxWidth = 480
			},
			PrimaryButtonText = UiText.L("另存为"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Close
		};
		if (await DialogHost.ShowAsync(confirm, RootGrid) != ContentDialogResult.Primary) return;
		string? destination = await FilePickers.PickSaveAsync(this, null, Path.GetFileNameWithoutExtension(dump.FilePath),
			UiText.L("保存"), UiText.L("转储文件"), ".dmp");
		if (destination != null)
		{
			await Task.Run(() => LocalCrashDumps.CopyNew(dump.FilePath, destination));
			TxtStatus.Text = UiText.L("转储文件已另存。");
		}
	}
}
