// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Func<string?>? _localCopyPicker;
	private ContentDialog? _localPdfDialog;
	private static bool LinkedSnapshot(InterruptedSave save, LocalPdf item) =>
		save.CheckpointId == item.Id && save.ProcessId == item.Pid && save.ProcessStart == item.Started &&
		save.Started >= item.Written && string.Equals(save.Target, item.Source, StringComparison.OrdinalIgnoreCase);

	private static TextBlock VersionNote(string text) => new()
	{
		Text = text, TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption, MaxWidth = 460
	};

	private async Task<bool> ConfirmLocalAsync(string title, string text, string action)
	{
		var confirm = new ContentDialog
		{
			Title = title, Content = VersionNote(text), PrimaryButtonText = action,
			CloseButtonText = UiText.L("取消"), DefaultButton = ContentDialogButton.Close
		};
		_localPdfDialog = confirm;
		try { return await DialogHost.ShowAsync(confirm, RootGrid) == ContentDialogResult.Primary; }
		finally { _localPdfDialog = null; }
	}

	private async Task<(bool Shown, LocalPdf[] All)> OfferSnapshotsAsync(InterruptedSave[] interrupted, Guid? fallback, bool manual)
	{
		var vault = _recoveryStore.Protected;
		try
		{
			var (items, errors, all) = await Task.Run(() =>
			{
				var (files, unreadable) = vault.List(LocalPdfKind.Snapshot);
				return (files.Where(f => (manual || !interrupted.Any(i => i.Id != fallback && LinkedSnapshot(i, f))) &&
					(manual || !vault.Dismissed(f))).ToArray(), unreadable, files);
			});
			if (items.Length == 0 && errors == 0) return (false, all);
			if (!await WaitForRecoveryDialogOwnerAsync()) return (false, all);
			await BrowseLocalAsync(items, errors, false);
			return (true, all);
		}
		catch (Exception)
		{
			TxtStatus.Text = UiText.L("无法读取完整快照，仍可检查其他恢复记录。");
			return (true, []);
		}
	}

	private async Task ShowHistoryAsync()
	{
		if (_shutdownRequested || DialogHost.IsOpen || _saveRunning) return;
		try
		{
			var vault = _recoveryStore.Protected;
			while (!_shutdownRequested)
			{
				var (items, errors) = await Task.Run(() => vault.List(LocalPdfKind.History));
				if (!await BrowseLocalAsync(items, errors, true)) break;
			}
		}
		catch (Exception) { await ShowRecoveryProblemAsync(UiText.L("无法读取历史版本。请检查本机存储权限。")); }
	}

	private async Task<bool> BrowseLocalAsync(LocalPdf[] items, int errors, bool history)
	{
		var vault = _recoveryStore.Protected;
		string title = history ? UiText.L("历史版本") : UiText.L("恢复完整文档");
		var notice = VersionNote(errors > 0 ? UiText.L("部分记录无法读取，已保留原数据。") : history
			? UiText.L("就地保存前的原版本。可逐页预览，另存仅创建新文件。")
			: UiText.L("本机快照包含页面、书签和批注。即使原件不可用也可另存。"));
		if (items.Length == 0)
		{
			var empty = new ContentDialog
			{
				Title = title, Content = errors > 0 ? notice : VersionNote(UiText.L("暂无历史版本。下次就地保存时会按设置备份原件。")),
				PrimaryButtonText = history ? UiText.L("恢复与备份设置…") : "", CloseButtonText = UiText.L("关闭")
			};
			_localPdfDialog = empty;
			ContentDialogResult emptyResult;
			try { emptyResult = await DialogHost.ShowAsync(empty, RootGrid); }
			finally { _localPdfDialog = null; }
			if (emptyResult == ContentDialogResult.Primary) await ShowProtectionSettingsAsync();
			return false;
		}

		var documents = items.Select(i => i.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		var document = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "versionDocument",
			ItemsSource = documents.Select(p => p.Length == 0 ? UiText.L("未命名") :
				Path.GetFileName(p) + "   ·   " + Path.GetDirectoryName(p)).ToArray(),
			Visibility = history ? Visibility.Visible : Visibility.Collapsed };
		var versions = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "versionList" };
		var path = VersionNote("");
		path.IsTextSelectionEnabled = true;
		var image = new Image { Height = 225, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, Tag = "versionPreview" };
		var previous = new Button { Content = "‹", MinWidth = 32, IsEnabled = false, Tag = "versionPrevious" };
		var next = new Button { Content = "›", MinWidth = 32, IsEnabled = false, Tag = "versionNext" };
		ToolTipService.SetToolTip(previous, UiText.L("上一页"));
		ToolTipService.SetToolTip(next, UiText.L("下一页"));
		var position = VersionNote("");
		position.VerticalAlignment = VerticalAlignment.Center;
		var clear = new Button { Content = UiText.L("清理此文档历史…"), Tag = "versionClear" };
		var trim = new Button { Content = UiText.L("清理超期和超限版本…"), Tag = "versionTrim" };
		var actions = new StackPanel { Spacing = 6, Orientation = Orientation.Horizontal,
			Visibility = history ? Visibility.Visible : Visibility.Collapsed, Children = { clear, trim } };
		var panel = new StackPanel { MaxWidth = 460, Spacing = 7, Children = { notice, document, path, versions, image,
			new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 9,
				Orientation = Orientation.Horizontal, Children = { previous, position, next } }, actions } };
		var dialog = new ContentDialog
		{
			Title = title, Content = new ScrollViewer { MaxHeight = 490, Content = panel },
			PrimaryButtonText = UiText.L("另存副本…"), SecondaryButtonText = UiText.L("删除选中记录…"),
			CloseButtonText = history ? UiText.L("关闭") : UiText.L("稍后"), DefaultButton = ContentDialogButton.Close,
			IsPrimaryButtonEnabled = false
		};
		LocalPdf[] shown = [];
		LocalPdf? selected = null;
		int page = 0, generation = 0;
		string command = "";
		byte[]? cached = null;
		clear.Click += (_, _) => { command = "clear"; dialog.Hide(); };
		trim.Click += (_, _) => { command = "trim"; dialog.Hide(); };

		async Task PreviewAsync(int index)
		{
			int request = ++generation;
			var entry = selected;
			previous.IsEnabled = next.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
			image.Source = null;
			if (entry == null) return;
			position.Text = UiText.L("正在加载预览…");
			try
			{
				var bytes = cached ?? await Task.Run(() => vault.Read(entry));
				if (generation != request) return;
				cached = bytes;
				var (bitmap, count) = await Task.Run(() =>
				{
					using var gate = PdfiumGate.Enter();
					using var pdf = new PdfDocument(bytes);
					return RenderRecoveryPage(pdf, index);
				});
				if (generation != request) return;
				var preview = new WriteableBitmap(bitmap.Width, bitmap.Height);
				using (var output = preview.PixelBuffer.AsStream()) output.Write(bitmap.Pixels);
				preview.Invalidate();
				image.Source = preview;
				page = index;
				position.Text = $"{index + 1} / {count}";
				previous.IsEnabled = index > 0;
				next.IsEnabled = index + 1 < count;
				dialog.IsPrimaryButtonEnabled = true;
			}
			catch (Exception)
			{
				if (generation == request) position.Text = UiText.L("无法核验或预览，文件已保留。");
			}
		}
		previous.Click += async (_, _) => await PreviewAsync(page - 1);
		next.Click += async (_, _) => await PreviewAsync(page + 1);
		versions.SelectionChanged += async (_, _) =>
		{
			selected = versions.SelectedIndex < 0 ? null : shown[versions.SelectedIndex];
			cached = null;
			path.Text = selected?.Source is { Length: > 0 } source ? source : UiText.L("未命名");
			await PreviewAsync(0);
		};
		document.SelectionChanged += (_, _) =>
		{
			if (document.SelectedIndex < 0) return;
			versions.SelectedIndex = -1;
			shown = history ? items.Where(i => string.Equals(i.Source, documents[document.SelectedIndex],
				StringComparison.OrdinalIgnoreCase)).ToArray() : items;
			versions.ItemsSource = shown.Select((f, i) =>
				$"{i + 1}   ·   {(history ? "" : Path.GetFileName(f.Source) + "   ")}{f.Written.LocalDateTime:yyyy-MM-dd HH:mm:ss}   ·   {f.Length / 1048576.0:0.##} MB").ToArray();
			versions.SelectedIndex = 0;
		};
		document.SelectedIndex = Math.Max(0, Array.FindIndex(documents,
			p => string.Equals(p, _book.Active?.FilePath, StringComparison.OrdinalIgnoreCase)));
		_localPdfDialog = dialog;
		ContentDialogResult result;
		try { result = await DialogHost.ShowAsync(dialog, RootGrid); }
		finally { _localPdfDialog = null; generation++; cached = null; }
		if (selected == null || _shutdownRequested) return false;
		return await ApplyLocalVersionAsync(selected, shown, result, command);
	}

	private async Task<bool> ApplyLocalVersionAsync(LocalPdf entry, LocalPdf[] shown, ContentDialogResult result, string command)
	{
		var vault = _recoveryStore.Protected;
		bool history = entry.Kind == LocalPdfKind.History;
		string title = history ? UiText.L("历史版本") : UiText.L("恢复完整文档");
		if (!history && command is "trim" or "clear") return false;
		try
		{
			if (command == "trim")
			{
				if (!await ConfirmLocalAsync(title, UiText.L("按当前天数、份数和容量清理全部文档的历史版本。无法撤销，完整恢复快照不受影响。"), UiText.L("清理"))) return true;
				await Task.Run(() => vault.Trim(DateTimeOffset.UtcNow));
				return true;
			}
			if (command == "clear" || result == ContentDialogResult.Secondary)
			{
				var victims = command == "clear" ? shown : [entry];
				if (!await ConfirmLocalAsync(title, (command == "clear" ? UiText.L("删除此文档列出的全部历史版本？")
					: UiText.L("删除选中的本机记录？此操作无法撤销。")) + Environment.NewLine + (entry.Source.Length == 0 ? UiText.L("未命名") : entry.Source) +
					Environment.NewLine + entry.Written.LocalDateTime.ToString("g"), UiText.L("删除"))) return history;
				await Task.Run(() => { foreach (var victim in victims) vault.Delete(victim); });
				return history;
			}
			if (result != ContentDialogResult.Primary) return false;
			string directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
			string name = entry.Source.Length == 0 ? UiText.L("未命名") + ".pdf" : entry.Source;
			string? target = _localCopyPicker != null ? _localCopyPicker() :
				Win32FileDialog.SelectNewPdfPath(WinRT.Interop.WindowNative.GetWindowHandle(this), directory,
					DocumentRecoveryStore.SuggestPdfName(name, directory, UiText.L("-恢复副本")), UiText.L("另存为恢复副本…"));
			if (target == null) return false;
			string output = await Task.Run(() => SaveVersionCopy(vault, entry, target));
			TxtStatus.Text = UiText.LF($"已将恢复内容保存至「{Path.GetFileName(output)}」。");
			if (!history)
			{
				try { await Task.Run(() => vault.Dismiss(entry)); }
				catch (Exception) { TxtStatus.Text = UiText.L("副本已写入，未能关闭启动提醒。"); }
			}
		}
		catch (Exception)
		{
			await ShowRecoveryProblemAsync(UiText.L("无法完成操作。请重新核对记录、可用空间或文件名。原文件未被覆盖。"));
		}
		return false;
	}

	private static string SaveVersionCopy(ProtectedPdfStore vault, LocalPdf entry, string target)
	{
		string output = DocumentRecoveryStore.NewPdfPath(entry.Source, target);
		byte[] data = vault.Read(entry);
		using (PdfiumGate.Enter())
		using (var check = new PdfDocument(data))
			if (!check.AllowsEditRecovery || check.PageCount == 0) throw new InvalidDataException();
		AtomicFile.WriteNew(output, data);
		return output;
	}
}
