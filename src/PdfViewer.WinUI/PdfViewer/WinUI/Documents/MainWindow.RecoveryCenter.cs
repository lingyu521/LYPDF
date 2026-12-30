// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Destination = PdfViewer.WinUI.Dialogs.AssemblyMergeDestination;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private enum RecoveryPage { Documents, Drafts, Saves, History }

	private sealed record RecoveryRow(RecoveryPage Page, string Path, DateTimeOffset Time, object Record, bool Earlier = false);

	private sealed record RecoveryInventory(List<RecoveryRow> Rows, bool Incomplete);

	private RecoveryInventory ReadRecoveryInventory(bool startup, string? active, Guid? fallback)
	{
		List<RecoveryRow> rows = [];
		bool incomplete = false;
		var vault = _recoveryStore.Protected;
		// A damaged history or draft store must not hide other recoverable records.
		void Load(Action read)
		{
			try { read(); }
			catch (Exception e) when (e is not OutOfMemoryException) { incomplete = true; }
		}
		if (startup) Load(vault.ExpireHistory);
		InterruptedSave[] saves = [];
		Load(() =>
		{
			saves = _recoveryStore.Saves.Inactive();
			foreach (var entry in saves) rows.Add(new(RecoveryPage.Saves, entry.Target, entry.Started, entry));
		});
		LocalPdf[] snapshots = [];
		Load(() =>
		{
			var list = vault.List(LocalPdfKind.Snapshot);
			snapshots = list.Files;
			incomplete |= list.Unreadable > 0;
			foreach (var item in snapshots)
			{
				if (startup && (saves.Any(s => LinkedSnapshot(s, item)) || vault.Dismissed(item))) continue;
				rows.Add(new(RecoveryPage.Documents, item.Source, item.Written, item));
			}
		});
		Load(() =>
		{
			foreach (var record in _recoveryStore.FindAvailable(includeDismissed: !startup))
			{
				// Never replay a light record over a potentially published target. A verified
				// original with no staged candidate may still use the previous fallback.
				if (saves.Any(s => s.Id != fallback && LinkedCheckpoint(s, record))) continue;
				bool earlier = snapshots.Any(s => s.Id == record.Id && s.Pid == record.Pid &&
					s.Started == record.ProcessStart && s.Written >= record.Updated &&
					string.Equals(s.Source, record.Source, StringComparison.OrdinalIgnoreCase));
				if (!startup || !earlier) rows.Add(new(RecoveryPage.Documents, record.Source, record.Updated, record, earlier));
			}
		});
		Load(() =>
		{
			var list = DraftStore.FindAvailable();
			incomplete |= list.Unreadable > 0;
			foreach (var entry in list.Items)
				rows.Add(new(RecoveryPage.Drafts, entry.Origin.Source ?? "", entry.Updated, entry));
		});
		// History is available for browsing, but never causes a startup prompt.
		if (!startup || rows.Count > 0) Load(() =>
		{
			var list = vault.List(LocalPdfKind.History);
			incomplete |= list.Unreadable > 0;
			foreach (var item in list.Files) rows.Add(new(RecoveryPage.History, item.Source, item.Written, item));
		});
		return new(rows.OrderByDescending(row => string.Equals(active, row.Path, StringComparison.OrdinalIgnoreCase))
			.ThenByDescending(row => row.Time).ToList(), incomplete);
	}

	private static void RecoveryButtonIds(ContentDialog dialog, string primary, string secondary, string close)
	{
		if (VisualTreeHelper.GetChildrenCount(dialog) == 0 ||
			VisualTreeHelper.GetChild(dialog, 0) is not FrameworkElement template) return;
		void Set(string name, string id)
		{
			if (id.Length > 0 && template.FindName(name) is Button button) AutomationProperties.SetAutomationId(button, id);
		}
		Set("PrimaryButton", primary);
		Set("SecondaryButton", secondary);
		Set("CloseButton", close);
	}

	private static TextBox RecoveryTextBox(string label, string text, string id)
	{
		var box = new TextBox
		{
			Header = label, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
			MinHeight = 60, MaxHeight = 125, Text = text,
			PlaceholderText = FlatText("原文已清空", "Text cleared")
		};
		AutomationProperties.SetAutomationId(box, id);
		AutomationProperties.SetName(box, label);
		return box;
	}

	private bool _startupRecoveryChecked;

	private async Task ShowRecoveryCenterAsync(RecoveryPage page = RecoveryPage.Documents, bool startup = false)
	{
		if (_recoveryDialogActive || _shutdownRequested || startup && _startupRecoveryChecked) return;
		if (startup) _startupRecoveryChecked = true;
		_recoveryDialogActive = true;
		bool legacy = false;
		try
		{
			string? notice = null;
			object? focus = null;
			Guid? fallback = null;
			while (!_shutdownRequested)
			{
				var active = _book.Active?.FilePath;
				var inventory = await Task.Run(() => ReadRecoveryInventory(startup, active, fallback));
				if (_shutdownRequested) return;
				if (startup)
				{
					if (inventory.Rows.Count == 0)
					{
						if (inventory.Incomplete) TxtStatus.Text = FlatText("部分恢复记录无法读取，可稍后在恢复中心核对。",
							"Some records are unavailable. Check Recovery Center later.");
						return;
					}
					page = inventory.Rows.Any(r => r.Page == RecoveryPage.Saves) ? RecoveryPage.Saves :
						inventory.Rows.Any(r => r.Page == RecoveryPage.Documents) ? RecoveryPage.Documents : RecoveryPage.Drafts;
					startup = false;
				}
				if (!await WaitForRecoveryDialogOwnerAsync()) return;
				var picker = new RecoveryPicker(this, inventory, page, focus, notice);
				_activeRecoveryDialog = picker.Dialog;
				ContentDialogResult result;
				try { result = await DialogHost.ShowAsync(picker.Dialog, RootGrid); }
				finally { picker.Stop(); _activeRecoveryDialog = null; }
				if (_shutdownRequested) return;
				page = picker.Page;
				var selected = picker.Selected;
				focus = selected?.Record;
				notice = null;
				string command = picker.Command;
				if (command == "refresh") continue;
				if (command == "legacy") { legacy = true; break; }
				if (command == "settings") { await ShowProtectionSettingsAsync(); continue; }
				if (selected == null || command == "" && result == ContentDialogResult.None) return;
				if (command == "fallback" && picker.Review is { Target: Destination.Evidence.Original } reviewed &&
					reviewed.Staging != Destination.Evidence.Candidate)
				{
					if (await Task.Run(() => Destination.Review(_recoveryStore.Saves, reviewed.Entry)) != reviewed)
					{
						notice = FlatText("文件状态已变化，请重新核对。", "The file changed. Check again.");
						continue;
					}
					fallback = reviewed.Entry.Id;
					focus = reviewed.Entry;
					page = RecoveryPage.Documents;
					continue;
				}
				switch (selected.Record)
				{
					case TextDraftRecord draft:
						if (result == ContentDialogResult.Primary)
						{
							notice = await LocateAndResumeDraftAsync(draft);
							if (notice == null) return;
						}
						else if (result == ContentDialogResult.Secondary && await ConfirmLocalAsync(
							FlatText("删除本机草稿？", "Delete this local draft?"),
							selected.Path + Environment.NewLine + FlatText("删除后无法找回，原 PDF 不受影响。", "Cannot be undone. The PDF is unchanged."),
							FlatText("删除", "Delete")))
							notice = await Task.Run(() => DraftStore.DiscardInactive(draft)) ?
								FlatText("已删除草稿。", "Draft deleted.") : FlatText("草稿已变化，请重新查看。", "The draft changed. Check again.");
						break;
					case DocumentCheckpoint checkpoint:
						if (result == ContentDialogResult.Primary)
						{
							await ChooseRecoveredCopyAsync(checkpoint, picker.Relocated, picker.Paired);
							return;
						}
						if (command == "dismiss")
						{
							await Task.Run(() => _recoveryStore.DismissStartupReminders([checkpoint]));
							return;
						}
						if (result == ContentDialogResult.Secondary && await ConfirmLocalAsync(UiText.L("删除本机恢复记录？"),
							checkpoint.Source + Environment.NewLine + UiText.L("这份未保存的批注和书签将无法再从此记录恢复。源 PDF 不受影响。"),
							UiText.L("删除")))
							notice = await Task.Run(() => _recoveryStore.DiscardInactive(checkpoint)) ?
								UiText.L("已删除本机记录。") : UiText.L("记录已变化或正在使用，请重新查看。");
						break;
					case LocalPdf local:
						if (command == "dismiss") { await Task.Run(() => _recoveryStore.Protected.Dismiss(local)); return; }
						var sameFile = inventory.Rows.Where(row => row.Page == page &&
							string.Equals(row.Path, local.Source, StringComparison.OrdinalIgnoreCase)).Select(row => row.Record).OfType<LocalPdf>().ToArray();
						await ApplyLocalVersionAsync(local, sameFile, result, command);
						if (result == ContentDialogResult.Primary) return;
						break;
					case InterruptedSave save when picker.Review is { } review && review.Entry == save:
						await ApplyReviewedSaveAsync(review, result, picker.VersionIndex, command == "pending");
						return;
					default: return;
				}
			}
		}
		catch (Exception error) when (error is not OutOfMemoryException)
		{
			if (!_shutdownRequested) await ShowRecoveryProblemAsync(FlatText(
				"操作未完成。请重新核对记录、原件与文件夹权限，再从恢复中心重试。", "Could not complete the operation. Check records, file and access permissions."));
		}
		finally { _activeRecoveryDialog = null; _recoveryDialogActive = false; }
		if (!legacy || _shutdownRequested) return;
		if (page == RecoveryPage.History) await ShowHistoryAsync();
		else if (page == RecoveryPage.Drafts) await ShowTextDraftRecoveryAsync(userRequested: true);
		else await ShowDocumentRecoveryAsync(userRequested: true);
	}
}
