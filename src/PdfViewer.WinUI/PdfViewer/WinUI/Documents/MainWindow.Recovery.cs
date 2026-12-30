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
		public WeakReference<PdfDocument> Original { get; } = new(document);
		public System.Threading.CancellationTokenSource Stop { get; } = new();
		public bool HasBase { get; set; }
		public bool UseFull { get; set; }
		public long LastEdit { get; set; }
		public long Revision { get; set; }
		public long SavedRevision { get; set; } = -1;
		public LocalPdf? PublishedSnapshot;
		public Task Write { get; set; } = Task.CompletedTask;
		public bool Scheduled { get; set; }
		public bool Failed { get; set; }
		public int Failures;
		public long RetryAt;
		public System.Threading.CancellationTokenSource? Delay;
		public string? Reason;
		public bool Disabled;
		public bool Writing;
		public DateTimeOffset? LastSuccess;
		public EventHandler? Changed { get; set; }
	}

	private DocumentRecoveryStore _recoveryStore = CreateRecoveryStore();

	private static DocumentRecoveryStore CreateRecoveryStore()
	{
		if (Environment.GetCommandLineArgs().Contains(Program.DocumentCommandsProbeSwitch)
			&& Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_COMMANDS_FIXTURES") is { } area && Directory.Exists(area))
			return new DocumentRecoveryStore(Path.Combine(area, "probe-recovery"));
		if (ToolbarProbeProcess)
		{
			string? fixtures = Environment.GetEnvironmentVariable("LYPDF_RENDER_LIFECYCLE_FIXTURES");
			string dir = !string.IsNullOrEmpty(fixtures) && Directory.Exists(fixtures)
				? fixtures : Path.Combine(Path.GetTempPath(), "LYPDF-selftest-" + Environment.ProcessId);
			return new DocumentRecoveryStore(Path.Combine(dir, "probe-recovery"));
		}
		return new DocumentRecoveryStore();
	}
	private readonly Dictionary<TabSession, RecoveryTracking> _recoverable = new();
	private bool _recoveryDialogActive;
	private ContentDialog? _activeRecoveryDialog;

	private async void MenuRecoverDocuments_Click(object sender, RoutedEventArgs e) =>
		await ShowRecoveryCenterAsync(RecoveryPage.Documents);

	internal void ReportSafeStartup() =>
		TxtStatus.Text = UiText.L("已安全启动，暂未打开启动时指定的 PDF。可手动打开文件或从帮助菜单恢复编辑。");

	private void TrackDocumentRecovery(TabSession session)
	{
		if (session.DisallowLocalSnapshots || session.Doc is not { AllowsEditRecovery: true } doc) return;
		var tracking = new RecoveryTracking(doc);
		_recoverable.Add(session, tracking);
		if (_protectionPolicy is { } options) tracking.Disabled = !options.Recovery || !options.Includes(session.FilePath);
		RefreshProtection();
		void Changed()
		{
			tracking.LastEdit = Environment.TickCount64;
			tracking.Revision++;
			ScheduleDocumentCheckpoint(session, tracking);
		}
		tracking.Changed = (_, _) =>
		{
			if (DispatcherQueue.HasThreadAccess) Changed();
			else DispatcherQueue.TryEnqueue(() => Changed());
		};
		session.Undo.StateChanged += tracking.Changed;
		session.DocumentReplaced += tracking.Changed;
		if (session.RequiresSaveAs || session.Undo.IsDirty || session.PendingBookmarks != null) Changed();
	}

	private void ScheduleDocumentCheckpoint(TabSession session, RecoveryTracking tracking)
	{
		if (tracking.Scheduled || tracking.Disabled || !CurrentCheckpoint(session, tracking)) return;
		tracking.Scheduled = true;
		RefreshProtection();
		_ = WriteDocumentCheckpointAsync(session, tracking);
	}

	private bool CurrentCheckpoint(TabSession session, RecoveryTracking tracking) =>
		!_shutdownRequested && _recoverable.TryGetValue(session, out var current) && current == tracking &&
		session.Doc is { AllowsEditRecovery: true, IsDisposed: false };

	private async Task WriteDocumentCheckpointAsync(TabSession session, RecoveryTracking tracking)
	{
		long start = Environment.TickCount64;
		do
		{
			using var delay = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(tracking.Stop.Token);
			tracking.Delay = delay;
			try { await Task.Delay((int)Math.Max(400L, tracking.RetryAt - Environment.TickCount64), delay.Token); }
			catch (OperationCanceledException) { return; }
			finally { if (tracking.Delay == delay) tracking.Delay = null; }
			if (tracking.Disabled || !CurrentCheckpoint(session, tracking)) { tracking.Scheduled = false; return; }
		}
		while ((tracking.UseFull || session.RequiresSaveAs || session.Doc!.ContentVersion != 0 ||
			!tracking.Original.TryGetTarget(out var origin) || session.Doc != origin) &&
			Environment.TickCount64 - tracking.LastEdit < 1200 && Environment.TickCount64 - start < 5000);
		tracking.Scheduled = false;
		if (!CurrentCheckpoint(session, tracking)) return;
		// Busy is transient, including when a different tab is saving. Never consume
		// the only change notification while an operation owns the document.
		if (tracking.RetryAt > Environment.TickCount64 || _saveRunning || _pageEditInFlight || _historyRunning || _documentOutputBusy || !tracking.Write.IsCompleted)
		{
			ScheduleDocumentCheckpoint(session, tracking);
			return;
		}
		if (tracking.Failed || tracking.SavedRevision != tracking.Revision) await FlushCheckpointAsync(session);
		else RefreshProtection();
	}

	private async Task FlushCheckpointAsync(TabSession session, bool forSave = false, AssemblyMergeDestination.SavePhases? phases = null)
	{
		if (!_recoverable.TryGetValue(session, out var tracking)) return;
		var watch = phases == null ? null : System.Diagnostics.Stopwatch.StartNew();
		while (!tracking.Write.IsCompleted) await tracking.Write;
		if (phases != null) phases.RecoveryWaitMs = watch!.Elapsed.TotalMilliseconds;
		if (!CurrentCheckpoint(session, tracking)) return;
		// Claim the session before awaiting storage or PDFium. A replacement or
		// history edit schedules a later revision without racing this writer.
		var store = _recoveryStore;
		tracking.Write = WriteAsync();
		await tracking.Write;

		async Task WriteAsync()
		{
			tracking.Writing = true;
			RefreshProtection();
			try
			{
				var options = await Task.Run(store.Protected.Options);
				if (!CurrentCheckpoint(session, tracking)) return;
				string path = session.FilePath ?? "";
				tracking.Disabled = !options.Recovery || !options.Includes(path);
				if (tracking.Disabled) return;
				var document = session.Doc!;
				long revision = tracking.Revision;
				if (!session.HasUnsavedChanges && document.ContentVersion == 0)
				{
					await Task.Run(() => store.EndSession(tracking.Id));
					tracking.HasBase = tracking.UseFull = false;
					tracking.PublishedSnapshot = null;
				}
				else
				{
					bool full = tracking.UseFull || path.Length == 0 || document.ContentVersion != 0 ||
						!tracking.Original.TryGetTarget(out var original) || original != document ||
						DocumentProtectionOptions.Shared(path) || session.AnnotsByPage.Values.SelectMany(a => a)
							.Sum(a => (long)(a.RasterBgra?.Length ?? 0) + (a.VectorPdf?.Length ?? 0)) >= DocumentRecoveryStore.MaxCheckpointBytes * 3L / 4;
					if (!full)
					{
						var (annotations, bookmarks, schema) = session.CaptureRecoveryChanges();
						if (annotations == null && bookmarks == null) full = true;
						else
						{
							try
							{
								await Task.Run(() => store.Write(tracking.Id, document, annotations, bookmarks, schema));
							}
							catch (RecoverySizeException) { full = true; }
							if (!full && !tracking.HasBase)
							{
								// The original is immutable. Store it once for offline replay, not on every edit.
								await Task.Run(() =>
								{
									using var original = document.OpenOriginalRecoveryStream();
									store.Protected.SaveRecoveryStream(tracking.Id, path, original, original: true);
								});
								tracking.HasBase = true;
							}
						}
					}
					if (full)
					{
						tracking.UseFull = true;
						if (!CurrentCheckpoint(session, tracking) || session.Doc != document) return;
						// EndDocumentRecoveryAsync can run inside a document switch holding the gate.
						// Cancel a pending acquisition when detaching a tab.
						await _gate.WaitAsync(tracking.Stop.Token);
						watch?.Restart();
						bool unchangedMapped = false;
						Stream snapshot;
						try
						{
							if (!CurrentCheckpoint(session, tracking) || session.Doc != document) return;
							revision = tracking.Revision;
							var values = session.HistoryValues.Capture(session.AnnotsByPage);
							var bookmarks = session.PendingBookmarks == null ? null : RegionBookmarkText.CloneTree(session.PendingBookmarks);
							snapshot = await Task.Run(() =>
							{
								var copy = new TabSession { Doc = document, PendingBookmarks = bookmarks };
								foreach (var pair in values.Restore()) copy.AnnotsByPage.Add(pair.Key, pair.Value);
								var prepared = BuildEditableSnapshot(document, copy, useReaderBytes: true);
								using var edited = prepared.Document;
								if (document.UsesMappedInput && document.CanShareHistoryInput &&
									prepared.Delta.Pages == 0 && !prepared.WroteBookmarks &&
									edited.AllowsEditRecovery && edited.PageCount == document.PageCount)
								{
									unchangedMapped = true;
									return document.OpenMappedHistoryStream();
								}
								return edited.OpenVerifiedRecoveryStream(document.PageCount);
							});
						}
						finally { _gate.Release(); }
						using (snapshot)
						{
							if (phases != null) phases.RecoveryBuildMs = watch!.Elapsed.TotalMilliseconds;
							watch?.Restart();
							// Undo may return to an identical immutable frame while an earlier write
							// is completing. The store rehashes the current stream and independently
							// authenticates every byte of that generation before permitting reuse.
							var expected = !tracking.Failed && (unchangedMapped ||
								(forSave && tracking.SavedRevision == revision)) ? tracking.PublishedSnapshot : null;
							tracking.PublishedSnapshot = await Task.Run(() =>
							{
								var published = store.Protected.SaveRecoveryStream(tracking.Id, path, snapshot,
									original: false, expected: expected);
								store.Remove(tracking.Id);
								return published;
							});
							bool reused = expected != null && tracking.PublishedSnapshot.Generation == expected.Generation;
							if (phases != null)
							{
								phases.RecoveryStoreMs = watch!.Elapsed.TotalMilliseconds;
								phases.RecoveryReused = reused;
							}
							if (Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_PROBE") == "history")
								Logger.Info($"[RECOVERY-PERF] save={forSave} revision={revision} prior={tracking.SavedRevision} mapped={unchangedMapped} candidate={expected != null} reused={reused} bytes={snapshot.Length}");
						}
					}
				}
				tracking.LastSuccess = session.HasUnsavedChanges || document.ContentVersion != 0 ? DateTimeOffset.Now : null;
				if (tracking.Failed && session == _book.Active)
				{
					var stale = UiText.L("无法更新本地恢复记录。请手动保存 PDF。");
					if (TxtStatus.Text.EndsWith(stale, StringComparison.Ordinal))
						TxtStatus.Text = TxtStatus.Text[..^stale.Length] + UiText.L("本机恢复保护已恢复。");
				}
				tracking.Failures = 0;
				tracking.Reason = null;
				tracking.RetryAt = 0;
				tracking.SavedRevision = revision;
				if (CurrentCheckpoint(session, tracking) && session.Doc == document)
					TextDraftCheckpointSaved(session, tracking.Id, revision);
				tracking.Failed = false;
			}
			catch (OperationCanceledException) when (tracking.Stop.IsCancellationRequested) { }
			catch (Exception error) { ReportFailure(error); }
			finally
			{
				tracking.Writing = false;
				RefreshProtection();
			}
		}

		void ReportFailure(Exception error)
		{
			if (!CurrentCheckpoint(session, tracking) || tracking.Disabled) return;
			if (!tracking.Failed) Logger.Exception("Recovery checkpoint", error);
			tracking.Failed = true;
			tracking.Reason = ProtectionFailure(error);
			int seconds = ++tracking.Failures switch { 1 => 2, 2 => 5, 3 => 15, _ => 60 };
			tracking.RetryAt = Environment.TickCount64 + seconds * 1000L;
			ScheduleDocumentCheckpoint(session, tracking);
			if (session == _book.Active && tracking.Failures <= 2)
				TxtStatus.Text = UiText.L("无法更新本地恢复记录。请手动保存 PDF。");
		}
	}

	private async Task<bool> EndDocumentRecoveryAsync(TabSession session, bool keepCheckpoint = false)
	{
		await EndTextDraftSessionAsync(session, keepCheckpoint);
		if (!_recoverable.Remove(session, out RecoveryTracking? tracking)) return true;
		RefreshProtection();
		session.Undo.StateChanged -= tracking.Changed;
		session.DocumentReplaced -= tracking.Changed;
		tracking.Stop.Cancel();
		try
		{
			await tracking.Write;
			tracking.Stop.Dispose();
			if (!keepCheckpoint) await Task.Run(() => _recoveryStore.EndSession(tracking.Id));
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			Logger.Exception("Recovery cleanup", error);
			return false;
		}
		return true;
	}

	internal Task ShowStartupRecoveryAsync() => ShowRecoveryCenterAsync(startup: true);

	internal async Task ShowDocumentRecoveryAsync(bool userRequested = false)
	{
		if (_recoveryDialogActive || _shutdownRequested) return;
		_recoveryDialogActive = true;
		try
		{
			if (!userRequested)
			{
				try { await Task.Run(_recoveryStore.Protected.ExpireHistory); }
				catch (Exception) { Logger.Warn("History expiry deferred."); }
			}
			InterruptedSave[] interrupted;
			try { interrupted = await Task.Run(_recoveryStore.Saves.Inactive); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				Logger.Exception("Save review list", error);
				interrupted = [];
				if (userRequested) await ShowRecoveryProblemAsync(UiText.L("本机保存记录暂时无法读取。请检查文件夹权限。"));
			}
			Guid? fallback = null;
			if (interrupted.Length != 0 && !_shutdownRequested && await WaitForRecoveryDialogOwnerAsync())
				fallback = await ShowSaveReviewAsync(interrupted);
			var (shown, snapshots) = await OfferSnapshotsAsync(interrupted, fallback, userRequested);
			// Both records may survive if an older edit record was locked when we
			// committed the full snapshot. Offer the newer snapshot first. Help
			// still exposes the earlier edits independently, even if preview failed.
			bool Earlier(DocumentCheckpoint record) => snapshots.Any(item =>
				item.Id == record.Id && item.Pid == record.Pid && item.Started == record.ProcessStart &&
				item.Written >= record.Updated && string.Equals(item.Source, record.Source, StringComparison.OrdinalIgnoreCase));
			// The interrupted transaction offers the actual PDFs. Do not also
			// prompt to replay the same edits over an already published file.
			DocumentCheckpoint[] records = await Task.Run(() => _recoveryStore.FindAvailable(includeDismissed: userRequested)
				.Where(record => (userRequested || !Earlier(record)) &&
					!interrupted.Any(entry => entry.Id != fallback && LinkedCheckpoint(entry, record))).ToArray());
			if (records.Length == 0)
			{
				if (!shown && userRequested && interrupted.Length == 0) TxtStatus.Text = UiText.L("没有可恢复的批注或书签。");
				return;
			}
			if (_shutdownRequested || !await WaitForRecoveryDialogOwnerAsync()) return;
			var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = records.Select(record =>
				$"{Path.GetFileName(record.Source)}   ·   {record.Updated.LocalDateTime:g}" +
				(Earlier(record) ? " · " + UiText.L("较早的编辑") : "")).ToArray() };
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

	private async Task ChooseRecoveredCopyAsync(DocumentCheckpoint checkpoint, string? relocated = null, LocalPdf? paired = null)
	{
		string? directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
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
				string saved;
				try { saved = await SaveRecoveredCopyAsync(checkpoint, target, paired, relocated); }
				catch (RecoverySourceChangedException) when (relocated == null && paired == null)
				{
					var local = await Task.Run(() => _recoveryStore.Protected.Original(checkpoint.Id));
					if (local == null) throw;
					if (!await ConfirmLocalAsync(UiText.L("使用本机保存的原版本？"),
						UiText.L("原文件已变化或无法读取。可以将编辑应用到已核验的本机原版本，另存新 PDF。原路径保持不变。"),
						UiText.L("另存副本…"))) return;
					saved = await SaveRecoveredCopyAsync(checkpoint, target, local);
				}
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

	private T WithRecoveredDocument<T>(DocumentCheckpoint checkpoint, LocalPdf? local, string? relocated, Func<PdfDocument, T> use)
	{
		if (!_recoveryStore.IsAvailable(checkpoint)) throw new IOException("Checkpoint changed.");
		// Deny source writes and replacement until the separate recovery file is committed.
		using FileStream? originalFile = local == null ? OpenRecoverySource(relocated ?? checkpoint.Source) : null;
		byte[] original;
		if (local != null)
		{
			if (local.Kind != LocalPdfKind.Original || local.Id != checkpoint.Id || local.Pid != checkpoint.Pid ||
				local.Started != checkpoint.ProcessStart || !string.Equals(local.Source, checkpoint.Source, StringComparison.OrdinalIgnoreCase))
				throw new RecoverySourceChangedException();
			original = _recoveryStore.Protected.Read(local);
		}
		else
		{
			original = new byte[checked((int)originalFile!.Length)];
			try { originalFile.ReadExactly(original); }
			catch (IOException) { throw new RecoverySourceChangedException(); }
		}
		if (!DocumentRecoveryStore.Matches(checkpoint, original)) throw new RecoverySourceChangedException();
		using var pdfium = PdfiumGate.Enter();
		using var source = new PdfDocument(original, checkpoint.Source);
		if (!source.AllowsEditRecovery || source.PageCount != checkpoint.Pages) throw new RecoverySourceChangedException();
		var session = new TabSession { Doc = source, FilePath = checkpoint.Source, PageCount = source.PageCount };
		foreach (var page in AnnotPdfReader.Read(source)) session.AnnotsByPage[page.Key] = page.Value;
		session.MarkAnnotationsSaved();
		if (checkpoint.Annotations != null)
		{
			var recovered = AnnotationSaveState.DeserializeRecovery(checkpoint.Annotations, checkpoint.Schema, session.AnnotsByPage);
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
		return use(edited);
	}

	private async Task<string> SaveRecoveredCopyAsync(DocumentCheckpoint checkpoint, string target, LocalPdf? local = null,
		string? relocated = null)
	{
		string destination = DocumentRecoveryStore.NewPdfPath(checkpoint, target);
		string path = await Task.Run(() => WithRecoveredDocument(checkpoint, local, relocated, edited =>
		{
			using var output = new MemoryStream();
			if (!PdfiumSave.SaveTo(edited.DocPtr, output).ok) throw new IOException("PDFium could not write the recovered copy.");
			byte[] payload = output.ToArray();
			using var check = new PdfDocument(payload, destination);
			if (check.PageCount != checkpoint.Pages) throw new IOException("Invalid recovered PDF.");
			try { AtomicFile.WriteNew(destination, payload); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				RecoveryTargetProblem problem = File.Exists(destination) || Directory.Exists(destination)
					? RecoveryTargetProblem.Occupied : RecoveryTargetProblem.Unwritable;
				throw new RecoveryTargetException(problem, error);
			}
			return destination;
		}));
		try { await Task.Run(() => _recoveryStore.DiscardInactive(checkpoint)); }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Logger.Exception("Recovery cleanup", error); }
		return path;
	}
}

