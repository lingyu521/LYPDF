using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.Services.Diagnostics;
using PdfViewer.WinUI.Dialogs;
using Windows.ApplicationModel.DataTransfer;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private readonly Lazy<OnlineDiagnosticReports?> _publishedOnlineDiagnostics =
		new(() => OnlineDiagnosticReports.OpenPublishedReader(AppContext.BaseDirectory));
	private bool _isDiagnosticsProbe;
	private OnlineDiagnosticReports? _probeOnlineDiagnostics;
	private OnlineDiagnosticReports? OnlineDiagnostics => _isDiagnosticsProbe ? _probeOnlineDiagnostics : _publishedOnlineDiagnostics.Value;

	private void RecordCadWorkerExitForReport(int exitCode, DateTimeOffset occurredAt) =>
		OnlineDiagnostics?.RecordCadWorkerExit(exitCode, occurredAt);

	private async Task ShowOnlineDiagnosticReportsAsync(OnlineDiagnosticReports reports)
	{
		OnlineDiagnosticReports.ReportList available = await Task.Run(reports.Read);
		var content = new StackPanel { Spacing = 8 };
		var dialog = new ContentDialog
		{
			Title = UiText.L("在线诊断报告"),
			Content = content,
			PrimaryButtonText = UiText.L("确认并发送"),
			CloseButtonText = UiText.L("关闭"),
			DefaultButton = ContentDialogButton.Close,
			IsPrimaryButtonEnabled = false
		};

		if (available.StorageIssue)
			content.Children.Add(OnlineDiagnosticText("部分报告暂时无法写入或读取。本机已保存的记录会保留。"));

		if (available.Reports.Count == 0)
		{
			dialog.PrimaryButtonText = "";
			content.Children.Add(OnlineDiagnosticText("本机没有可预览的在线诊断报告。"));
			await DialogHost.ShowAsync(dialog, RootGrid);
			return;
		}

		content.Children.Add(OnlineDiagnosticText("每次只向 LYPDF 维护者发送所选报告。报告不含文档、附件、文件名、路径、账号、设备标识或原始异常。"));
		var selector = new ComboBox
		{
			Header = UiText.L("报告"),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Tag = "onlineDiagnosticSelector"
		};
		foreach (var report in available.Reports)
		{
			string date = report.OccurredAt.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo(UiText.CurrentLanguage));
			string state = UiText.L(report.Delivered ? "已送达" : "待确认");
			selector.Items.Add($"{date} · {state} · {report.EventId:D}");
		}
		content.Children.Add(selector);

		content.Children.Add(OnlineDiagnosticText("将发送的内容"));
		var preview = new TextBlock
		{
			IsTextSelectionEnabled = true,
			TextWrapping = TextWrapping.Wrap,
			Tag = "onlineDiagnosticPreview"
		};
		content.Children.Add(new ScrollViewer
		{
			Content = preview,
			Height = 205,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		});
		var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
		var copyId = new Button { Content = UiText.L("复制报告编号") };
		var copyKey = new Button { Content = UiText.L("复制删除凭证") };
		var deleteLink = new HyperlinkButton { Content = UiText.L("打开删除页面"), NavigateUri = OnlineDiagnosticReports.DeletionPage };
		actions.Children.Add(copyId);
		actions.Children.Add(copyKey);
		actions.Children.Add(deleteLink);
		content.Children.Add(actions);
		var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		content.Children.Add(status);

		OnlineDiagnosticReports.Report Selected() => available.Reports[Math.Max(0, selector.SelectedIndex)];
		void UpdatePreview()
		{
			var report = Selected();
			preview.Text = report.Body;
			dialog.IsPrimaryButtonEnabled = !report.Delivered;
			status.Text = "";
		}
		selector.SelectionChanged += (_, _) => UpdatePreview();
		selector.SelectedIndex = 0;
		UpdatePreview();
		copyId.Click += (_, _) => CopyDiagnosticValue(Selected().EventId.ToString("D"), status);
		copyKey.Click += (_, _) => CopyDiagnosticValue(Selected().GetDeletionKey(), status);

		OnlineDiagnosticReports.Report? confirmed = null;
		dialog.PrimaryButtonClick += (_, _) => confirmed = Selected();
		if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary || confirmed == null) return;
		ReportSendResult result = await reports.SendConfirmedAsync(confirmed);
		TxtStatus.Text = UiText.L(result switch
		{
			ReportSendResult.Delivered => "报告已送达。可重新打开在线诊断报告复制删除凭证。",
			ReportSendResult.LocalStorageFailed => "报告未发送。本机无法保护或读取待发记录，请恢复访问后重新确认。",
			ReportSendResult.ReceiptStorageFailed => "服务已回执，但本机未能保存。报告仍待确认，可用同一记录重试。",
			ReportSendResult.InvalidReceipt => "未收到与该报告匹配的有效回执。可重新确认后重试。",
			ReportSendResult.ServerRejected => "服务暂未接受该报告。请稍后重新确认并重试。",
			_ => "连接诊断服务失败。待发报告已保留，可重新确认后重试。"
		});
	}

	private static TextBlock OnlineDiagnosticText(string text) =>
		new() { Text = UiText.L(text), TextWrapping = TextWrapping.Wrap };

	private static void CopyDiagnosticValue(string value, TextBlock status)
	{
		try
		{
			var data = new DataPackage();
			data.SetText(value);
			bool copied = Clipboard.SetContentWithOptions(data,
				new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
			status.Text = UiText.L(copied ? "已复制。" : "无法访问剪贴板。");
		}
		catch (Exception)
		{
			status.Text = UiText.L("无法访问剪贴板。");
		}
	}
}

