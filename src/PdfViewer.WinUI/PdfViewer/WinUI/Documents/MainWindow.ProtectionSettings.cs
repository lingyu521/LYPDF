// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task ShowProtectionSettingsAsync()
	{
		if (_shutdownRequested || DialogHost.IsOpen || _saveRunning) return;
		var vault = _recoveryStore.Protected;
		try
		{
			var options = await Task.Run(vault.Options);
			var recovery = new CheckBox { Content = UiText.L("自动记录未保存的编辑和完整文档"), IsChecked = options.Recovery, Tag = "protectRecovery" };
			var history = new CheckBox { Content = UiText.L("就地保存前备份历史版本"), IsChecked = options.History, Tag = "protectHistory" };
			var share = new CheckBox { Content = UiText.L("同时备份共享路径上的历史版本"), IsChecked = options.SharedHistory, Tag = "protectShared" };
			var versions = new TextBox { Header = UiText.L("每份文档版本数"), Text = options.Versions.ToString(), Width = 132, Tag = "protectVersions" };
			var days = new TextBox { Header = UiText.L("保留天数"), Text = options.Days.ToString(), Width = 112, Tag = "protectDays" };
			var capacity = new TextBox { Header = UiText.L("历史容量 (MiB)"), Text = options.CapacityMiB.ToString(), Width = 146, Tag = "protectCapacity" };
			string? path = _book.Active?.FilePath;
			var exclude = new Button { Content = UiText.L("排除当前文件"), Tag = "protectExclude", IsEnabled = !string.IsNullOrEmpty(path) };
			var sensitive = new TextBox { Text = string.Join(Environment.NewLine, options.Excluded ?? []),
				Header = UiText.L("排除文件或目录，每行一个完整路径，目录以反斜杠结尾"), AcceptsReturn = true, Height = 76, Tag = "protectPaths" };
			var error = VersionNote("");
			var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { versions, days, capacity } };
			var stack = new StackPanel { MaxWidth = 460, Spacing = 5, Children =
			{
				recovery, VersionNote(UiText.L("恢复在本机保留编辑和 PDF 数据。保存成功或明确放弃后移除该次记录。")),
				history, share, row,
				VersionNote(UiText.L("默认 3 版、14 天、2 GiB。下次成功备份时按新限制轮换。历史清理不影响应急快照。")),
				sensitive, exclude, VersionNote(UiText.L("排除后不再生成这份文件的恢复和历史，已有记录可单独删除。保存中断核对仍启用。")), error
			} };
			void EnableLimits()
			{
				share.IsEnabled = days.IsEnabled = versions.IsEnabled = capacity.IsEnabled = history.IsChecked == true;
			}
			history.Checked += (_, _) => EnableLimits();
			history.Unchecked += (_, _) => EnableLimits();
			EnableLimits();
			exclude.Click += (_, _) =>
			{
				if (path != null && !sensitive.Text.Split(['\r','\n']).Contains(path, StringComparer.OrdinalIgnoreCase))
					sensitive.Text = (sensitive.Text.Trim() + Environment.NewLine + path).Trim();
			};
			var dialog = new ContentDialog
			{
				Title = UiText.L("恢复与备份设置"), PrimaryButtonText = UiText.L("应用"), CloseButtonText = UiText.L("取消"),
				Content = new ScrollViewer { MaxHeight = 525, Content = stack }
			};
			DocumentProtectionOptions? changed = null;
			dialog.PrimaryButtonClick += (_, args) =>
			{
				try
				{
					string[] paths = sensitive.Text.Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
					if (paths.Any(p => !Path.IsPathFullyQualified(p) || (!Path.EndsInDirectorySeparator(p) && !p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))))
						throw new InvalidDataException();
					changed = new DocumentProtectionOptions(recovery.IsChecked == true, history.IsChecked == true,
						int.Parse(versions.Text), int.Parse(days.Text), int.Parse(capacity.Text), share.IsChecked == true,
						paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()).Validate();
				}
				catch (Exception)
				{
					args.Cancel = true;
					error.Text = UiText.L("请输入 1–100 版、1–3650 天、1–102400 MiB 及有效 PDF 绝对路径。");
				}
			};
			_localPdfDialog = dialog;
			ContentDialogResult result;
			try { result = await DialogHost.ShowAsync(dialog, RootGrid); }
			finally { _localPdfDialog = null; }
			if (result != ContentDialogResult.Primary || changed == null) return;
			await Task.Run(() => vault.Configure(changed));
			_protectionPolicy = changed;
			foreach (var (session, track) in _recoverable.ToArray())
			{
				track.Disabled = !changed.Recovery || !changed.Includes(session.FilePath);
				track.RetryAt = 0;
				track.Delay?.Cancel();
				track.Scheduled = false;
				if (!track.Disabled)
				{
					track.Revision++;
					ScheduleDocumentCheckpoint(session, track);
				}
			}
			RefreshProtection();
			TxtStatus.Text = UiText.L("恢复与备份设置已更新。");
		}
		catch (Exception)
		{
			await ShowRecoveryProblemAsync(UiText.L("无法完成设置，请检查本机存储权限和可用空间。"));
		}
	}
}
