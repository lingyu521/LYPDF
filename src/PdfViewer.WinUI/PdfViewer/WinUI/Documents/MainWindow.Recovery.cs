using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed class RecoveryTracking(PdfDocument document)
	{
		public Guid Id { get; } = Guid.NewGuid();
		public PdfDocument Document { get; } = document;
		public Task Write { get; set; } = Task.CompletedTask;
		public bool Scheduled { get; set; }
		public bool Failed { get; set; }
		public EventHandler? Changed { get; set; }
	}

	private DocumentRecoveryStore _recoveryStore = new DocumentRecoveryStore();
	private readonly Dictionary<TabSession, RecoveryTracking> _recoverable = new();
	private bool _recoveryDialogActive;
	private ContentDialog? _activeRecoveryDialog;

	private async void MenuRecoverDocuments_Click(object sender, RoutedEventArgs e) =>
		await ShowDocumentRecoveryAsync(userRequested: true);

	internal void ReportSafeStartup() =>
		TxtStatus.Text = UiText.L("已安全启动，暂未打开启动时指定的 PDF。可手动打开文件或从帮助菜单恢复编辑。");

	private void TrackDocumentRecovery(TabSession session)
	{
		if (session.Doc is not { AllowsEditRecovery: true } doc || string.IsNullOrWhiteSpace(doc.FilePath)) return;
		var tracking = new RecoveryTracking(doc);
		_recoverable.Add(session, tracking);
		tracking.Changed = (_, _) =>
		{
			if (DispatcherQueue.HasThreadAccess) ScheduleDocumentCheckpoint(session, tracking);
			else DispatcherQueue.TryEnqueue(() => ScheduleDocumentCheckpoint(session, tracking));
		};
		session.Undo.StateChanged += tracking.Changed;
	}

	private void ScheduleDocumentCheckpoint(TabSession session, RecoveryTracking tracking)
	{
		if (tracking.Scheduled || _shutdownRequested) return;
		tracking.Scheduled = true;
		_ = WriteDocumentCheckpointAsync(session, tracking);
	}

	private async Task WriteDocumentCheckpointAsync(TabSession session, RecoveryTracking tracking)
	{
		try
		{
			await Task.Delay(400);
			if (_shutdownRequested || !_recoverable.TryGetValue(session, out RecoveryTracking? current)
				|| !ReferenceEquals(current, tracking)) return;
			tracking.Scheduled = false;
			// Page edits, a document replacement or an in-flight save can change coordinate/page identity.
			// Keep the previous safe checkpoint until a successful save or an explicit discard.
			if (session.Doc != tracking.Document || tracking.Document.ContentVersion != 0 ||
				tracking.Document.IsDisposed || _saveRunning || _pageEditInFlight) return;
			if (!tracking.Write.IsCompleted)
			{
				// Coalesce edits while the previous checkpoint is being flushed.
				ScheduleDocumentCheckpoint(session, tracking);
				return;
			}
			(string? annotations, string? bookmarks) = session.CaptureRecoveryChanges();
			tracking.Write = Task.Run(() =>
			{
				try
				{
					if (annotations == null && bookmarks == null) _recoveryStore.Remove(tracking.Id);
					else _recoveryStore.Write(tracking.Id, tracking.Document, annotations, bookmarks);
					tracking.Failed = false;
				}
				catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
				{
					if (!tracking.Failed)
					{
						tracking.Failed = true;
						Logger.Exception("Recovery checkpoint", error);
						DispatcherQueue.TryEnqueue(() =>
						{
							if (session == _book.Active && !_shutdownRequested)
								TxtStatus.Text = UiText.L("无法更新本地恢复记录。请手动保存 PDF。");
						});
					}
				}
			});
			await tracking.Write;
		}
		catch (Exception error)
		{
			tracking.Scheduled = false;
			Logger.Exception("Recovery snapshot", error);
			if (session == _book.Active && !_shutdownRequested)
				TxtStatus.Text = UiText.L("无法更新本地恢复记录。请手动保存 PDF。");
		}
	}

	private async Task EndDocumentRecoveryAsync(TabSession session, bool keepCheckpoint = false)
	{
		if (!_recoverable.Remove(session, out RecoveryTracking? tracking)) return;
		session.Undo.StateChanged -= tracking.Changed;
		try
		{
			await tracking.Write;
			if (!keepCheckpoint) await Task.Run(() => _recoveryStore.Remove(tracking.Id));
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			Logger.Exception("Recovery cleanup", error);
		}
	}

	internal async Task ShowDocumentRecoveryAsync(bool userRequested = false)
	{
		if (_recoveryDialogActive || _shutdownRequested) return;
		_recoveryDialogActive = true;
		try
		{
			DocumentCheckpoint[] records = await Task.Run(() => _recoveryStore.FindAvailable(includeDismissed: userRequested));
			if (records.Length == 0)
			{
				if (userRequested) TxtStatus.Text = UiText.L("没有可恢复的批注或书签。");
				return;
			}
			if (_shutdownRequested || !await WaitForRecoveryDialogOwnerAsync()) return;
			var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = records.Select(record =>
				$"{Path.GetFileName(record.Source)}   ·   {record.Updated.LocalDateTime:g}").ToArray() };
			var description = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 460, IsTextSelectionEnabled = true };
			var stack = new StackPanel { Spacing = 8 };
			stack.Children.Add(new TextBlock
			{
				Text = UiText.LF($"目前有 {records.Length} 条待恢复记录。"),
				TextWrapping = TextWrapping.Wrap
			});
			stack.Children.Add(new TextBlock
			{
				Text = UiText.L("这些记录只包含已完成的批注和书签编辑。请选择记录并另存一个新 PDF，源文件会保留。"),
				TextWrapping = TextWrapping.Wrap,
				MaxWidth = 460
			});
			stack.Children.Add(picker);
			stack.Children.Add(description);
			picker.SelectionChanged += (_, _) =>
			{
				if (picker.SelectedIndex >= 0) description.Text = records[picker.SelectedIndex].Source;
			};
			picker.SelectedIndex = 0;
			var dialog = new ContentDialog
			{
				Title = UiText.L("恢复未保存的编辑"),
				Content = stack,
				PrimaryButtonText = UiText.L("另存为恢复副本…"),
				SecondaryButtonText = userRequested ? UiText.L("删除选中记录…") : UiText.L("不再自动提醒这些记录"),
				CloseButtonText = UiText.L("稍后"),
				DefaultButton = ContentDialogButton.Close
			};
			_activeRecoveryDialog = dialog;
			ContentDialogResult choice = await DialogHost.ShowAsync(dialog, RootGrid);
			_activeRecoveryDialog = null;
			if (choice == ContentDialogResult.Secondary && !userRequested)
			{
				await Task.Run(() => _recoveryStore.DismissStartupReminders(records));
				TxtStatus.Text = UiText.L("已关闭这些记录的启动提醒。仍可从帮助菜单恢复。");
				return;
			}
			if (choice == ContentDialogResult.Secondary && userRequested && picker.SelectedIndex >= 0)
			{
				var selected = records[picker.SelectedIndex];
				var confirm = new ContentDialog
				{
					Title = UiText.L("删除本机恢复记录？"),
					Content = selected.Source + Environment.NewLine + UiText.L("这份未保存的批注和书签将无法再从此记录恢复。源 PDF 不受影响。"),
					PrimaryButtonText = UiText.L("删除"), CloseButtonText = UiText.L("取消"),
					DefaultButton = ContentDialogButton.Close
				};
				if (await DialogHost.ShowAsync(confirm, RootGrid) == ContentDialogResult.Primary)
					TxtStatus.Text = await Task.Run(() => _recoveryStore.DiscardInactive(selected))
						? UiText.L("已删除本机记录。") : UiText.L("记录已变化或正在使用，请重新查看。");
				return;
			}
			if (choice != ContentDialogResult.Primary || picker.SelectedIndex < 0) return;
			DocumentCheckpoint record = records[picker.SelectedIndex];
			await ChooseRecoveredCopyAsync(record);
		}
		catch (RecoverySourceChangedException)
		{
			await ShowRecoveryProblemAsync(UiText.L("源 PDF 已更改或不可读取。恢复记录仍保留。请将匹配的原文件放回原路径后重试。"));
		}
		catch (Exception error)
		{
			Logger.Exception("Document recovery", error);
			await ShowRecoveryProblemAsync(UiText.L("恢复未完成。恢复记录已保留，可从帮助菜单重试。"));
		}
		finally { _activeRecoveryDialog = null; _recoveryDialogActive = false; }
	}

	private async Task<bool> WaitForRecoveryDialogOwnerAsync()
	{
		if (RootGrid.XamlRoot == null)
		{
			var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			void HandleLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();
			RootGrid.Loaded += HandleLoaded;
			try
			{
				if (RootGrid.XamlRoot == null) await loaded.Task.WaitAsync(TimeSpan.FromSeconds(8));
			}
			catch (TimeoutException) { return false; }
			finally { RootGrid.Loaded -= HandleLoaded; }
		}
		if (_shutdownRequested || RootGrid.XamlRoot == null) return false;
		for (int i = 0; i < 50 && DialogHost.IsOpen && !_shutdownRequested; i++) await Task.Delay(100);
		return !_shutdownRequested && !DialogHost.IsOpen;
	}

	private async Task ChooseRecoveredCopyAsync(DocumentCheckpoint checkpoint)
	{
		string? directory = FilePickers.FirstUsableDir(FilePickers.DirOf(checkpoint.Source),
			Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
		string suffix = UiText.L("-恢复副本");
		while (!_shutdownRequested)
		{
			string suggested = await Task.Run(() => DocumentRecoveryStore.SuggestPdfName(checkpoint.Source, directory, suffix));
			if (_shutdownRequested) return;
			string? target = Win32FileDialog.SelectNewPdfPath(WinRT.Interop.WindowNative.GetWindowHandle(this),
				directory, suggested, UiText.L("另存为恢复副本…"));
			if (target == null || _shutdownRequested) return;
			try
			{
				string saved = await SaveRecoveredCopyAsync(checkpoint, target);
				TxtStatus.Text = UiText.LF($"已将恢复内容保存至「{Path.GetFileName(saved)}」。");
				return;
			}
			catch (RecoveryTargetException error)
			{
				Logger.Exception("Recovery destination", error);
				string message = error.Problem switch
				{
					RecoveryTargetProblem.SourceFile => UiText.L("恢复副本不能使用源 PDF 的文件名。请选择新文件名，恢复记录已保留。"),
					RecoveryTargetProblem.Occupied => UiText.L("所选文件名已被占用。请选择新文件名，恢复记录已保留。"),
					RecoveryTargetProblem.InvalidName => UiText.L("此文件名无效。请为恢复副本选择有效的 PDF 文件名，恢复记录已保留。"),
					_ => UiText.L("无法写入所选位置。请选择可写的文件夹，恢复记录已保留。")
				};
				if (!await ShowRecoveryProblemAsync(message, canRetry: true)) return;
				directory = FilePickers.DirOf(target) ?? directory;
			}
		}
	}

	private async Task<bool> ShowRecoveryProblemAsync(string message, bool canRetry = false)
	{
		TxtStatus.Text = message;
		if (_shutdownRequested) return false;
		ContentDialogResult result = await DialogHost.ShowAsync(new ContentDialog
		{
			Title = UiText.L("恢复未保存的编辑"),
			Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 450 },
			PrimaryButtonText = canRetry ? UiText.L("重新选择文件名…") : string.Empty,
			CloseButtonText = UiText.L("关闭")
		}, RootGrid);
		return result == ContentDialogResult.Primary;
	}

	private sealed class RecoverySourceChangedException : IOException { }

	private static FileStream OpenRecoverySource(string path)
	{
		try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RecoverySourceChangedException(); }
	}

	private async Task<string> SaveRecoveredCopyAsync(DocumentCheckpoint checkpoint, string target)
	{
		string path = await Task.Run(() =>
		{
			string destination = DocumentRecoveryStore.NewPdfPath(checkpoint, target);
			// Deny source writes and replacement until the separate recovery file is committed.
			using FileStream originalFile = OpenRecoverySource(checkpoint.Source);
			byte[] original = new byte[checked((int)originalFile.Length)];
			try { originalFile.ReadExactly(original); }
			catch (IOException) { throw new RecoverySourceChangedException(); }
			if (!DocumentRecoveryStore.Matches(checkpoint, original)) throw new RecoverySourceChangedException();

			using var pdfium = PdfiumGate.Enter();
			using var source = new PdfDocument(original, checkpoint.Source);
			if (!source.AllowsEditRecovery || source.PageCount != checkpoint.Pages) throw new RecoverySourceChangedException();
			var session = new TabSession { Doc = source, FilePath = checkpoint.Source, PageCount = source.PageCount };
			foreach (var page in AnnotPdfReader.Read(source)) session.AnnotsByPage[page.Key] = page.Value;
			session.MarkAnnotationsSaved();
			if (checkpoint.Annotations != null)
			{
				var recovered = JsonSerializer.Deserialize<Dictionary<int, List<AnnotSpec>>>(checkpoint.Annotations, AnnotPdfReader.JsonOptions)
					?? throw new InvalidDataException();
				if (recovered.Any(page => page.Key < 0 || page.Key >= source.PageCount || page.Value == null || page.Value.Any(a => a == null)))
					throw new InvalidDataException("Recovery page mapping is invalid.");
				foreach (int page in session.AnnotsByPage.Keys.ToArray()) session.AnnotsByPage[page] = new List<AnnotSpec>();
				foreach (var page in recovered) session.AnnotsByPage[page.Key] = page.Value;
			}
			if (checkpoint.Bookmarks != null)
			{
				session.PendingBookmarks = JsonSerializer.Deserialize<List<OutlineItem>>(checkpoint.Bookmarks) ?? throw new InvalidDataException();
				if (session.PendingBookmarks.Count > 0)
					session.PendingBookmarks[0].RootPayload = source.GetBookmarksTree().FirstOrDefault()?.RootPayload;
			}
			using PdfDocument edited = EditableSnapshot(source, session, original);
			using var output = new MemoryStream();
			if (!PdfiumSave.SaveTo(edited.DocPtr, output).ok) throw new IOException("PDFium could not write the recovered copy.");
			byte[] payload = output.ToArray();
			using var check = new PdfDocument(payload, destination);
			if (check.PageCount != source.PageCount) throw new IOException("Invalid recovered PDF.");
			try { AtomicFile.WriteNew(destination, payload); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				RecoveryTargetProblem problem = File.Exists(destination) || Directory.Exists(destination)
					? RecoveryTargetProblem.Occupied : RecoveryTargetProblem.Unwritable;
				throw new RecoveryTargetException(problem, error);
			}
			return destination;
		});
		try { await Task.Run(() => _recoveryStore.Remove(checkpoint.Id)); }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Logger.Exception("Recovery cleanup", error); }
		return path;
	}
}

