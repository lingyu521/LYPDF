// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private DocumentProtectionOptions? _protectionPolicy;
	private ContentDialog? _protectionDetails;
	private string? _protectionLabel;
	private bool _protectionContrast;

	private async void Protection_Loaded(object sender, RoutedEventArgs args)
	{
		try
		{
			_protectionPolicy ??= await Task.Run(_recoveryStore.Protected.Options);
			foreach (var pair in _recoverable)
				pair.Value.Disabled = !_protectionPolicy.Recovery || !_protectionPolicy.Includes(pair.Key.FilePath);
		}
		catch (Exception error) { Logger.Exception("Protection settings", error); }
		RefreshProtection();
	}

	private static (string Icon, string Label) ProtectionState(RecoveryTracking? t) => t switch
	{
		null => ("\uE72E", UiText.L("恢复不适用")),
		{ Disabled: true } => ("\uE711", UiText.L("恢复已关闭或排除")),
		{ Failed: true, Failures: >= 2 } => ("\uEA39", UiText.L("恢复异常，正在重试，请及时另存")),
		{ Failed: true } => ("\uE7BA", UiText.L("恢复延迟，将自动重试")),
		{ Writing: true } => ("\uE895", UiText.L("正在写入恢复点")),
		{ Scheduled: true } => ("\uE823", UiText.L("等待写入恢复点")),
		_ => ("\uE73E", UiText.L("恢复保护正常"))
	};

	private static string ProtectionFailure(Exception error)
	{
		var cause = error.GetBaseException();
		return (cause.HResult & 65535) switch
		{
			39 or 112 or 1295 => UiText.L("磁盘空间不足，请释放空间或另存到其他磁盘。"),
			32 or 33 => UiText.L("文件正被占用，请关闭占用程序。"),
			5 or 19 => UiText.L("没有写入权限或位置只读，请检查权限。"),
			_ when cause.Message == "Local recovery capacity exceeded." => UiText.L("本机恢复空间已满。请先另存，再清理不需要的恢复点。"),
			_ => UiText.L("恢复数据无法写入或验证，请检查本机空间和权限。")
		};
	}

	private void RefreshProtection()
	{
		if (_shutdownRequested || BtnProtection == null || ProtectionIcon == null) return;
		var failed = _recoverable.Where(x => !x.Value.Disabled && x.Value.Failed)
			.OrderByDescending(x => x.Value.Failures).FirstOrDefault();
		var current = failed.Value ?? (_book.Active is { } active ? _recoverable.GetValueOrDefault(active) : null);
		var (icon, label) = ProtectionState(current);
		if (failed.Key != null) label += " · " + failed.Key.DisplayName;
		bool contrast = _themeAccessibility?.HighContrast == true;
		if (_protectionLabel == label && contrast == _protectionContrast) return;
		_protectionContrast = contrast;
		_protectionLabel = label;
		ProtectionIcon.Glyph = icon;
		var color = icon switch
		{
			"\uE73E" => Windows.UI.Color.FromArgb(255, 35, 163, 88),
			"\uE895" => Windows.UI.Color.FromArgb(255, 50, 142, 235),
			"\uE823" or "\uE7BA" => Windows.UI.Color.FromArgb(255, 224, 123, 23),
			"\uEA39" => Windows.UI.Color.FromArgb(255, 220, 52, 56),
			_ => Windows.UI.Color.FromArgb(255, 142, 142, 142)
		};
		if (_themeAccessibility?.HighContrast == true) ProtectionIcon.ClearValue(FontIcon.ForegroundProperty);
		else ProtectionIcon.Foreground = new SolidColorBrush(color);
		ToolTipService.SetToolTip(BtnProtection, label);
		AutomationProperties.SetName(BtnProtection, label);
	}

	private async void Protection_Click(object sender, RoutedEventArgs args)
	{
		if (DialogHost.IsOpen || _shutdownRequested) return;
		var body = new StackPanel { Spacing = 8, MaxWidth = 430 };
		body.Children.Add(VersionNote(UiText.L("恢复点只保存在本机，原 PDF 仍需手动保存。")));
		var size = VersionNote(UiText.L("正在统计本机占用…"));
		body.Children.Add(size);
		var dialog = new ContentDialog
		{
			Title = UiText.L("恢复保护状态"), CloseButtonText = UiText.L("关闭"),
			PrimaryButtonText = UiText.L("恢复与备份设置"),
			Content = new ScrollViewer { Content = body, MaxHeight = 400 }
		};
		TabSession? target = null;
		foreach (var session in _book.Sessions.OrderByDescending(s => _recoverable.GetValueOrDefault(s)?.Failed == true))
		{
			var t = _recoverable.GetValueOrDefault(session);
			var button = new Button { Content = VersionNote(session.FilePath ?? session.DisplayName), HorizontalAlignment = HorizontalAlignment.Stretch };
			button.Click += (_, _) => { target = session; dialog.Hide(); };
			body.Children.Add(button);
			string detail = ProtectionState(t).Label + " · " + UiText.L("上次恢复点") + " " + (t?.LastSuccess?.ToString("G") ?? "—");
			if (t is { Failed:true, Disabled:false }) detail += Environment.NewLine + t.Reason;
			body.Children.Add(VersionNote(detail));
		}
		if (_lastBatchReport.Length > 0) body.Children.Add(VersionNote(_lastBatchReport));
		_protectionDetails = dialog;
		_ = ReadSizeAsync();
		ContentDialogResult result;
		try { result = await DialogHost.ShowAsync(dialog, RootGrid); }
		finally { _protectionDetails = null; }
		if (target != null && _book.Sessions.Contains(target) && !_documentBatchRunning) await ActivateSessionAsync(target);
		else if (result == ContentDialogResult.Primary) await ShowProtectionSettingsAsync();

		async Task ReadSizeAsync()
		{
			string value;
			try { value = (await Task.Run(_recoveryStore.ProtectionStorageBytes) / 1048576d).ToString("0.00") + " MiB"; }
			catch (Exception) { value = UiText.L("无法读取"); }
			if (_protectionDetails == dialog) size.Text = UiText.L("本机恢复和历史占用") + " · " + value;
		}
	}
}
