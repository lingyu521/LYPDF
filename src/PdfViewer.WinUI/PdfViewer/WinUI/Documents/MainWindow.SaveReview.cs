// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Destination = PdfViewer.WinUI.Dialogs.AssemblyMergeDestination;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Func<string?>? _reviewCopyPicker;
	private static bool LinkedCheckpoint(InterruptedSave entry, DocumentCheckpoint record) =>
		entry.CheckpointId == record.Id && entry.ProcessId == record.Pid && entry.ProcessStart == record.ProcessStart &&
		entry.Started >= record.Updated && string.Equals(entry.Target, record.Source, StringComparison.OrdinalIgnoreCase) &&
		string.Equals(entry.Original.Sha256, record.Sha256, StringComparison.OrdinalIgnoreCase);

	private static string ReviewHeading(Destination.Outcome outcome) => outcome switch
	{
		Destination.Outcome.Published => UiText.L("已完成保存。目标文件与新版本一致。"),
		Destination.Outcome.NotPublished => UiText.L("保存未完成。可选择已核实的版本另存。"),
		Destination.Outcome.Conflict => UiText.L("文件已被外部更改。不会覆盖或回迁任何文件。"),
		_ => UiText.L("保存结果不明。请检查连接和文件占用，稍后从帮助菜单再次核对。")
	};

	private static string ReviewEvidence(Destination.Evidence result) => result switch
	{
		Destination.Evidence.Original => UiText.L("已核实原版本"),
		Destination.Evidence.Candidate => UiText.L("已核实新版本"),
		Destination.Evidence.Missing => UiText.L("未找到文件"),
		Destination.Evidence.Changed => UiText.L("文件不匹配"),
		_ => UiText.L("暂时无法核实")
	};

	private async Task<Guid?> ShowSaveReviewAsync(InterruptedSave[] entries)
	{
		var journal = _recoveryStore.Saves;
		var files = new ComboBox
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			ItemsSource = entries.Select(e => $"{Path.GetFileName(e.Target)}   ·   {e.Started.LocalDateTime:g}").ToArray()
		};
		var versions = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
		var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
		var panel = new StackPanel { Spacing = 10, MaxWidth = 480 };
		panel.Children.Add(files);
		panel.Children.Add(status);
		panel.Children.Add(new ScrollViewer { Content = details, MaxHeight = 210,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		panel.Children.Add(versions);
		panel.Children.Add(new TextBlock
		{
			Text = UiText.L("另存时只创建新文件。选择“稍后”可在帮助菜单的“恢复未保存的编辑”中再次查看。"),
			TextWrapping = TextWrapping.Wrap
		});
		var dialog = new ContentDialog
		{
			Title = UiText.L("核对中断的保存"),
			Content = panel,
			PrimaryButtonText = UiText.L("另存副本…"),
			SecondaryButtonText = UiText.L("标记已核对…"),
			CloseButtonText = UiText.L("稍后"),
			IsPrimaryButtonEnabled = false,
			DefaultButton = ContentDialogButton.Close
		};
		Destination.SaveReview? current = null;
		int generation = 0;
		files.SelectionChanged += async (_, _) =>
		{
			int request = ++generation;
			dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
			current = null;
			versions.ItemsSource = null;
			details.Text = "";
			status.Text = UiText.L("正在核对文件，请稍候…");
			if (files.SelectedIndex < 0) return;
			var entry = entries[files.SelectedIndex];
			try
			{
				var review = await Task.Run(() => Destination.Review(journal, entry));
				if (request != generation || _shutdownRequested) return;
				current = review;
				status.Text = ReviewHeading(review.Result);
				details.Text = string.Join(Environment.NewLine + Environment.NewLine,
					UiText.L("目标文件") + " · " + ReviewEvidence(review.Target) + Environment.NewLine + entry.Target,
					UiText.L("临时文件") + " · " + ReviewEvidence(review.Staging) + Environment.NewLine + entry.Staging,
					UiText.L("原件备份") + " · " + ReviewEvidence(review.Backup) + Environment.NewLine + entry.Backup);
				var choices = review.Versions().Select(v => ReviewEvidence(v.Version) + " · " +
					(v.Path == entry.Target ? UiText.L("目标文件") : v.Path == entry.Backup ? UiText.L("原件备份") : UiText.L("临时文件"))).ToArray();
				versions.ItemsSource = choices;
				if (choices.Length > 0) versions.SelectedIndex = 0;
				versions.Visibility = choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
				dialog.IsPrimaryButtonEnabled = choices.Length > 0;
				dialog.IsSecondaryButtonEnabled = true;
			}
			catch (Exception error)
			{
				Logger.Exception("Save review", error);
				if (request == generation) status.Text = UiText.L("记录已变化或正在使用，请重新查看。");
			}
		};
		_activeRecoveryDialog = dialog;
		files.SelectedIndex = 0;
		ContentDialogResult action;
		try { action = await DialogHost.ShowAsync(dialog, RootGrid); }
		finally { generation++; _activeRecoveryDialog = null; }
		if (current is not { } selected || _shutdownRequested) return null;
		return await ApplyReviewedSaveAsync(selected, action, versions.SelectedIndex);
	}

	private async Task<Guid?> ApplyReviewedSaveAsync(Destination.SaveReview selected, ContentDialogResult action, int versionIndex, bool copyPending = false)
	{
		var journal = _recoveryStore.Saves;
		var receipt = selected.Entry;
		// If the new file disappeared and the original is still present, offer
		// the independent annotation/bookmark checkpoint after this dialog.
		Guid? fallback = selected.Target == Destination.Evidence.Original &&
			selected.Staging != Destination.Evidence.Candidate ? receipt.Id : null;
		if (action == ContentDialogResult.None) return fallback;
		if (action == ContentDialogResult.Secondary)
		{
			bool pending;
			try
			{
				pending = selected.Target != Destination.Evidence.Candidate &&
					await Task.Run(() => _recoveryStore.Protected.HasPendingOriginal(receipt));
			}
			catch (Exception)
			{
				await ShowRecoveryProblemAsync(UiText.L("无法结束核对。请保留现有文件，稍后重试。"));
				return fallback;
			}
			var confirm = new ContentDialog
			{
				Title = UiText.L("结束这次核对？"),
				Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
					Text = pending ? UiText.L("结束核对会清除这条记录和本机暂存的原版本。可先另存原版。图纸目录中的文件均保留。")
						: UiText.L("仅移除这条本机核对记录。PDF、备份和临时文件全部保留。请确认需要的版本已另存。") },
				SecondaryButtonText = pending ? UiText.L("另存原版…") : "",
				PrimaryButtonText = UiText.L("确认"), CloseButtonText = UiText.L("取消"),
				DefaultButton = ContentDialogButton.Close
			};
			_activeRecoveryDialog = confirm;
			try
			{
				var decision = await DialogHost.ShowAsync(confirm, RootGrid);
				if (pending && decision == ContentDialogResult.Secondary)
				{
					await CopyReviewVersionAsync(true);
					return fallback;
				}
				if (decision != ContentDialogResult.Primary) return fallback;
			}
			finally { _activeRecoveryDialog = null; }
			bool done;
			try
			{
				done = await Task.Run(() =>
				{
					if (Destination.Review(journal, receipt) != selected) return false;
					if (selected.Target == Destination.Evidence.Candidate)
					{
						_recoveryStore.Protected.CommitHistory(receipt.Id, receipt.Target, receipt.Original.Sha256);
						foreach (var snapshot in _recoveryStore.Protected.List(LocalPdfKind.Snapshot).Files.Where(f => LinkedSnapshot(receipt, f)))
							_recoveryStore.Protected.Dismiss(snapshot);
						foreach (var record in _recoveryStore.FindAvailable().Where(record => LinkedCheckpoint(receipt, record)))
							_recoveryStore.DismissStartupReminders([record]);
					}
					else if (pending)
						_recoveryStore.Protected.AbortHistory(receipt.Id);
					return journal.Forget(receipt);
				});
			}
			catch (Exception)
			{
				await ShowRecoveryProblemAsync(UiText.L("无法结束核对。请保留现有文件，稍后重试。"));
				return null;
			}
			TxtStatus.Text = done ? UiText.L("已结束核对，磁盘文件未改动。") : UiText.L("记录已变化或正在使用，请重新查看。");
			return fallback;
		}
		if (copyPending || versionIndex >= 0) await CopyReviewVersionAsync(copyPending);
		return fallback;

		async Task CopyReviewVersionAsync(bool pending)
		{
			var version = pending ? default : selected.Versions().ElementAt(versionIndex);
			string? directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
			string? path = _reviewCopyPicker != null ? _reviewCopyPicker() :
				Win32FileDialog.SelectNewPdfPath(WinRT.Interop.WindowNative.GetWindowHandle(this), directory,
					DocumentRecoveryStore.SuggestPdfName(receipt.Target, directory, UiText.L("-恢复副本")), UiText.L("另存为恢复副本…"));
			if (path == null || _shutdownRequested) return;
			try
			{
				string output = await Task.Run(() =>
				{
					string destination = DocumentRecoveryStore.NewPdfPath(receipt.Target, path);
					if (pending)
					{
						if (Destination.Review(journal, receipt) != selected) throw new IOException("Save evidence changed.");
						_recoveryStore.Protected.CopyPendingOriginal(receipt, destination);
					}
					else Destination.CopyVerified(journal, selected, version, destination);
					return destination;
				});
				TxtStatus.Text = UiText.LF($"已将恢复内容保存至「{Path.GetFileName(output)}」。");
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
			{
				await ShowRecoveryProblemAsync(UiText.L("文件状态已变化或无法写入。请重新核对并选择新的 PDF 文件名。所有版本均保留。"));
			}
		}
	}
}
