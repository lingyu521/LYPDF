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

	internal void ScheduleDiagnosticCleanup()
	{
		_ = ObserveReaderWorkAsync(Task.Run(() => OnlineDiagnostics?.PruneExpired()), "DIAGNOSTIC-CLEANUP");
	}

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

		if (available.CapacityReached)
			content.Children.Add(OnlineDiagnosticText("本机报告空间不足，新报告可能无法保留。请先撤回或保存凭证，再清理不需要的记录。"));
		else if (available.StorageIssue)
			content.Children.Add(OnlineDiagnosticText("部分报告暂时无法写入或读取。本机已保存的记录会保留。"));

		if (available.Reports.Count == 0)
		{
			dialog.PrimaryButtonText = "";
			content.Children.Add(OnlineDiagnosticText("本机没有可预览的在线诊断报告。"));
			await DialogHost.ShowAsync(dialog, RootGrid);
			return;
		}

		content.Children.Add(OnlineDiagnosticText("每次只向 LYPDF 维护者发送所选报告及随机删除凭证。报告不含文档、附件、文件名、路径、账号、设备标识或原始异常。"));
		var selector = new ComboBox
		{
			Header = UiText.L("报告"),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Tag = "onlineDiagnosticSelector"
		};
		foreach (var report in available.Reports)
		{
			string date = report.OccurredAt.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo(UiText.CurrentLanguage));
			string state = UiText.L(report.Delivered ? "已送达" : report.DeliveryUnknown ? "送达状态未知" : "待确认");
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
			dialog.IsPrimaryButtonEnabled = !report.Delivered && report.WithinSubmissionWindow;
			status.Text = report.Delivered ? ""
				: !report.WithinSubmissionWindow ? UiText.L("故障发生时间超出接收范围。请检查系统时间。服务仅接收最近 7 天的报告。")
				: report.DeliveryUnknown ? UiText.L("服务可能已收到报告。重试使用原编号和删除凭证。") : "";
		}
		selector.SelectionChanged += (_, _) => UpdatePreview();
		selector.SelectedIndex = 0;
		UpdatePreview();
		copyId.Click += (_, _) => CopyDiagnosticValue(Selected().EventId.ToString("D"), status);
		copyKey.Click += (_, _) => CopyDiagnosticValue(Selected().GetDeletionKey(), status);

		dialog.SecondaryButtonText = UiText.L("删除本机记录…");
		OnlineDiagnosticReports.Report? confirmed = null;
		dialog.PrimaryButtonClick += (_, _) => confirmed = Selected();
		var choice = await DialogHost.ShowAsync(dialog, RootGrid);
		if (choice == ContentDialogResult.Secondary)
		{
			var selected = Selected();
			var confirmation = new ContentDialog
			{
				Title = UiText.L("删除本机诊断记录和删除凭证？"),
				Content = selected.EventId.ToString("D") + Environment.NewLine +
					UiText.L("本机记录将无法恢复。此操作不会删除服务器上的报告。如已发送，请先撤回或保存报告编号和删除凭证。"),
				PrimaryButtonText = UiText.L("删除"), CloseButtonText = UiText.L("取消"),
				DefaultButton = ContentDialogButton.Close
			};
			if (await DialogHost.ShowAsync(confirmation, RootGrid) == ContentDialogResult.Primary)
				TxtStatus.Text = await Task.Run(() => reports.RemoveLocal(selected))
					? UiText.L("已删除本机记录。") : UiText.L("记录已变化或正在使用，请重新查看。");
			return;
		}
		if (choice != ContentDialogResult.Primary || confirmed == null) return;
		ReportSendResult result = await reports.SendConfirmedAsync(confirmed);
		TxtStatus.Text = UiText.L(result switch
		{
			ReportSendResult.Delivered => "报告已送达。可重新打开在线诊断报告复制删除凭证。",
			ReportSendResult.LocalStorageFailed => "报告未发送。本机无法保护或读取待发记录，请恢复访问后重新确认。",
			ReportSendResult.ReceiptStorageFailed => "服务已回执，但本机未能保存。请保留本机记录和删除凭证。",
			ReportSendResult.OutsideSubmissionWindow => "故障发生时间超出接收范围。请检查系统时间。服务仅接收最近 7 天的报告。",
			ReportSendResult.InvalidReceipt => "未收到与该报告匹配的有效回执。可重新确认后重试。",
			ReportSendResult.ServerRejected => "服务暂未接受该报告。请稍后重新确认并重试。",
			_ => "连接失败，无法确认是否送达。请保留本机记录和删除凭证。"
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

