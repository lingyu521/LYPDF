using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	[DllImport("user32.dll", EntryPoint = "EnableWindow")]
	private static extern bool SaveEnableWindow(nint window, bool enabled);

	[DllImport("user32.dll", EntryPoint = "IsWindowEnabled")]
	private static extern bool SaveWindowIsEnabled(nint window);

	private async void MenuSave_Click(object sender, RoutedEventArgs e)
	{
		await SaveCurrentPdfAsync();
	}

	private async void MenuSaveAsPdf_Click(object sender, RoutedEventArgs e)
	{
		await SaveCurrentPdfAsync(saveAs: true);
	}

	private async void MenuRepackAnnotationCopy_Click(object sender, RoutedEventArgs e) =>
		await PickAnnotationCopyAsync(AnnotationStorageMode.RepackAllAssets);

	private async void MenuLegacyAnnotationCopy_Click(object sender, RoutedEventArgs e) =>
		await PickAnnotationCopyAsync(AnnotationStorageMode.LegacyEditableCopy);

	private async Task PickAnnotationCopyAsync(AnnotationStorageMode storage)
	{
		if (_doc is not { IsDisposed: false } document || SignedDocumentEditingBlocked(document))
			return;
		string suffix = storage == AnnotationStorageMode.LegacyEditableCopy ? "-compatible" : "-compact";
		string title = UiText.L(storage == AnnotationStorageMode.LegacyEditableCopy ? "兼容旧版编辑…" : "压缩批注资源…");
		string? output = Win32FileDialog.SelectNewPdfPath(WindowNative.GetWindowHandle(this),
			FilePickers.DirOf(_s.FilePath), Path.GetFileNameWithoutExtension(_s.DisplayName) + suffix, title);
		if (output != null && _doc == document)
			await SaveAnnotationCopyAsync(output, storage);
	}

	private async Task<bool> SaveAnnotationCopyAsync(string path, AnnotationStorageMode storage)
	{
		TabSession session = _s;
		if (session.Doc is not { IsDisposed: false } document || SignedDocumentEditingBlocked(document) ||
			!CommitBookmarkRename() || _documentOutputBusy || _saveRunning || _saveRecoveryActive || _shutdownRequested)
			return false;
		FinishInlineText();
		if (_contentTextEditor != null && !await CompleteContentTextAsync())
			return false;
		if (_s != session || session.Doc != document || _documentOutputBusy || _saveRunning || _shutdownRequested ||
			_contentEditBusy || _pageEditInFlight || _historyRunning || _eraseInFlight || _colorWorkflowRunning || _flattenInFlight)
			return false;

		_documentOutputBusy = true;
		nint window = WindowNative.GetWindowHandle(this);
		bool wasEnabled = SaveWindowIsEnabled(window);
		TxtStatus.Text = UiText.L("正在保存批注副本…");
		SaveEnableWindow(window, enabled: false);
		try
		{
			string target = Path.GetFullPath(path);
			if (!Path.GetExtension(target).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
				throw new IOException(UiText.L("文件名必须使用 .pdf 扩展名。"));
			if (File.Exists(target) || Directory.Exists(target))
				throw new IOException(UiText.L("目标文件已存在，请选择新的 PDF 文件名。"));
			using (await PdfiumGate.EnterAsync())
			{
				if (_shutdownRequested || _s != session || session.Doc != document || document.IsDisposed)
					return false;
				await Task.Run(() =>
				{
					using var copy = BuildEditableSnapshot(document, session, storage: storage).Document;
					using var output = new MemoryStream();
					if (!PdfiumSave.SaveTo(copy.DocPtr, output).ok)
						throw new IOException(UiText.L("PDFium 无法写入，编辑状态已保留。"));
					byte[] bytes = output.ToArray();
					using var verified = new PdfDocument(bytes, target);
					if (verified.PageCount != document.PageCount)
						throw new IOException("The annotation copy has an unexpected page count.");
					AtomicFile.WriteNew(target, bytes);
				});
			}
			TxtStatus.Text = UiText.L("已保存批注副本。");
			return true;
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.L("无法保存批注副本：") + " " + error.Message;
			Logger.Warn("[ANNOTATION-COPY] " + error);
			return false;
		}
		finally
		{
			_documentOutputBusy = false;
			SaveEnableWindow(window, wasEnabled);
		}
	}

	internal async Task<bool> SaveCurrentPdfAsync(Func<string?>? chooseNewPath = null, bool saveAs = false)
	{
		if (_saveRecoveryActive || !CommitBookmarkRename())
		{
			return false;
		}
		TabSession session = _s;
		PdfDocument document = session.Doc;
		if (document == null)
		{
			return false;
		}
		bool createNew = session.RequiresSaveAs || saveAs;
		string? target = createNew ? null : session.FilePath;
		var previousVersion = session.DiskVersion;
		_saveRecoveryActive = true;
		try
		{
			while (!_shutdownRequested && session == _s && session.Doc == document && !document.IsDisposed)
			{
				if (target == null)
				{
					string? selected = PickNewPath();
					if (selected == null)
						return false;
					target = Path.GetFullPath(selected);
					if (session != _s || session.Doc != document || document.IsDisposed || _shutdownRequested)
						return false;
				}
				Exception? failure = null;
				if (await SaveCurrentPdfAttemptAsync(session, document, target, error => failure = error, createNew))
				{
					if (_book.Active == session)
					{
						Title = UiProductCaption + " — " + session.DisplayName;
						TxtTitle.Text = Title;
					}
					SyncTabs();
					RememberOpened(session.FilePath);
					return true;
				}
				if (failure == null)
				{
					return false;
				}
				if (session != _s || session.Doc != document || document.IsDisposed)
				{
					return false;
				}
				bool conflict = failure is AssemblyMergeDestination.VersionConflictException or AssemblyMergeDestination.RecoveryException;
				bool occupied = createNew && failure is AssemblyMergeDestination.VersionConflictException;
				StackPanel recoveryView = ReaderXaml.Load<StackPanel>(ReaderView.SaveRecovery, DialogTheme.ResolveTheme(RootGrid));
				ReaderXaml.Element<TextBlock>(recoveryView, "TargetPath").Text = target;
				ReaderXaml.Element<TextBlock>(recoveryView, "FailureExplanation").Text = occupied
					? UiText.L("目标文件已存在，请选择新的 PDF 文件名。")
					: conflict ? UiText.L("原文件已更改、移走或无法核对版本。没有覆盖磁盘文件，当前编辑仍然保留。")
					: UiText.L("文件可能为只读、被其他软件占用，或没有写入权限。未保存的编辑仍保留在当前窗口。");
				ReaderXaml.Element<TextBlock>(recoveryView, "RecoveryActions").Text = conflict
					? UiText.L("请另存为新文件，或取消并继续编辑。")
					: UiText.L("可另存到其他位置；也可解除只读或在其他软件中关闭文件后，点击“继续保存”。");
				TextBlock details = ReaderXaml.Element<TextBlock>(recoveryView, "FailureDetails");
				details.Text = failure is AssemblyMergeDestination.RecoveryException rollback
					? UiText.L("保留了原文件的备份") + Environment.NewLine + rollback.BackupPath
					: occupied ? "" : conflict ? UiText.L("保存时目标文件发生变化。") : failure.Message;
				details.FontSize = UiTypography.Caption;
				ContentDialog dialog = (_saveFailureDialog = new ContentDialog
				{
					Title = conflict && !occupied ? UiText.L("文件已在其他位置更改") : UiText.L("无法保存 PDF"),
					Content = recoveryView,
					PrimaryButtonText = UiText.L("另存为…"),
					SecondaryButtonText = conflict ? "" : UiText.L("继续保存"),
					CloseButtonText = UiText.L("取消"),
					DefaultButton = ContentDialogButton.Close
				});
				ContentDialogResult choice;
				try
				{
					choice = await DialogHost.ShowAsync(dialog, RootGrid);
				}
				finally
				{
					_saveFailureDialog = null;
				}
				if (choice == ContentDialogResult.None)
					return false;

				if (choice == ContentDialogResult.Primary)
				{
					createNew = true;
					string? selectedPath = PickNewPath(FilePickers.DirOf(target));
					if (selectedPath == null)
						return false;
					target = Path.GetFullPath(selectedPath);
				}
			}
			return false;
		}
		catch (Exception ex)
		{
			TxtStatus.Text = !ReferenceEquals(session.DiskVersion, previousVersion)
				? UiText.L("文件已写入，但窗口未完成更新。请核对文件并重新打开。")
				: UiText.L("保存失败，编辑已保留：") + ex.Message;
			Logger.Warn("[SAVE-RECOVERY] " + ex);
			return false;
		}
		finally
		{
			_saveRecoveryActive = false;
			_saveFailureDialog = null;
		}

		string? PickNewPath(string? folder = null) =>
			chooseNewPath != null ? chooseNewPath() : Win32FileDialog.SelectNewPdfPath(
				WindowNative.GetWindowHandle(this), folder ?? FilePickers.DirOf(session.FilePath),
				session.RequiresSaveAs ? session.DisplayName : Path.GetFileNameWithoutExtension(session.DisplayName) + UiText.L("-副本") + ".pdf",
				UiText.L("另存为 PDF"));
	}

	private async Task<bool> SaveCurrentPdfAttemptAsync(TabSession session, PdfDocument document, string target, Action<Exception> onError, bool createNew = false)
	{
		using var operation = ReliabilityDiagnostics.Begin(DiagnosticKind.Save);
		bool succeeded = await SaveCurrentPdfCoreAsync(session, document, target, error => { operation?.Fail(error.HResult); onError(error); }, createNew);
		if (succeeded) operation?.Complete();
		return succeeded;
	}

	private async Task<bool> SaveCurrentPdfCoreAsync(TabSession session, PdfDocument doc, string target, Action<Exception> onError, bool createNew)
	{
		FinishInlineText();
		if (_contentTextEditor != null && !await CompleteContentTextAsync())
			return false;

		// The editor can await native work. Recheck the session before using the original output path.
		if (_shutdownRequested || _book.Active != session || session.Doc != doc || doc.IsDisposed ||
			_contentEditBusy || _documentOutputBusy || _pageEditInFlight || _saveRunning || _historyRunning ||
			_eraseInFlight || _colorWorkflowRunning || _flattenInFlight)
		{
			return false;
		}
		if (doc.HasSignatures && !createNew)
		{
			using (await PdfiumGate.EnterAsync())
			{
				if (doc.IsDisposed || session.Doc != doc || session != _book.Active)
				{
					return false;
				}
				if (session.HasUnsavedAnnotations || doc.ContentVersion != 0 || _stagedEdits.ContainsKey(doc))
				{
					SignedDocumentEditingBlocked(doc);
					return false;
				}
				TxtStatus.Text = UiText.L("已签名原件未修改，无需重写；原始签名字节保持不变。");
				return true;
			}
		}
		CommitMeasurementPanelText(refresh: false);
		_saveRunning = true;
		nint window = WindowNative.GetWindowHandle(this);
		bool wasEnabled = SaveWindowIsEnabled(window);
		Stopwatch elapsed = Stopwatch.StartNew();
		TxtStatus.Text = UiText.L("正在保存 PDF…");
		Task<ContentDialogResult>? showing = null;
		bool progressCanClose = false;
		bool saved = false;
		var previousVersion = session.DiskVersion;
		var upgradedDimensions = new List<(MeasurementSpec Measurement, int PreviousVersion)>();
		var restyledPaths = new List<MeasurementSpec>();
		var restyledClouds = new List<AnnotSpec>();
		var upgradedMarkup = new List<(AnnotSpec Annotation, bool Ink, bool Shared)>();
		try
		{
			try
			{
				StackPanel stackPanel = ReaderXaml.Load<StackPanel>(ReaderView.SaveProgress, DialogTheme.ResolveTheme(RootGrid));
				ReaderXaml.Element<TextBlock>(stackPanel, "TargetFileName").Text = System.IO.Path.GetFileName(target);
				TextBlock stage = ReaderXaml.Element<TextBlock>(stackPanel, "SaveStage");
				stage.Text = UiText.L("正在准备文档…");
				stage.FontSize = UiTypography.Compact;
				ContentDialog contentDialog = (_saveProgressDialog = new ContentDialog
				{
					Title = UiText.L("正在保存 PDF…"),
					Content = stackPanel,
					Tag = "saveProgressDialog"
				});
				TaskCompletionSource opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				((Button)((Grid)MovableDialog.Ensure(contentDialog).Header).Children.Single((UIElement child) => child is Button button && button.Name == "DialogHeaderClose")).Visibility = Visibility.Collapsed;
				contentDialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
				{
					opened.TrySetResult();
				};
				contentDialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
				{
					args.Cancel = !progressCanClose;
				};
				showing = DialogHost.ShowAsync(contentDialog, RootGrid);
				await Task.WhenAny(opened.Task, showing);
				if (showing.IsCompleted)
				{
					await showing;
				}
				SaveEnableWindow(window, enabled: false);
				if (createNew)
				{
					if (!Path.GetExtension(target).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
						throw new IOException(UiText.L("文件名必须使用 .pdf 扩展名。"));
					if (File.Exists(target) || Directory.Exists(target) ||
						string.Equals(session.FilePath, target, StringComparison.OrdinalIgnoreCase))
						throw new AssemblyMergeDestination.VersionConflictException();
				}
				if (File.Exists(target) && (File.GetAttributes(target) & System.IO.FileAttributes.ReadOnly) != 0)
				{
					throw new UnauthorizedAccessException(UiText.L("目标 PDF 为只读文件。请另存为，或解除只读后继续保存。"));
				}
				TabSession tabSession = _book.FindByPath(target);
				if (tabSession != null && tabSession != session)
				{
					throw new IOException(UiText.L("目标文件已在另一个标签页中打开，请选择其他文件名。"));
				}
				// Changed identity or length already proves a conflict. Reject it before
				// building a large snapshot. The commit still checks identity and hash under lease.
				if (!createNew && previousVersion?.Identity is { } expected &&
					await Task.Run(() => AssemblyMergeDestination.ExistingIdentity(target, previousVersion.Length)) != expected)
					throw new AssemblyMergeDestination.VersionConflictException();
				if (doc.HasSignatures)
				{
					saved = await PersistAndReloadAsync(UiText.L("另存为 PDF"), doc, target, onError, createNew: true);
					if (saved)
					{
						RefreshSignaturePanel();
						TxtStatus.Text = UiText.L("已另存原始副本，全部字节与已加载原件一致；未重新验证签名。");
					}
					return saved;
				}
				await _gate.WaitAsync();
				PdfDocument? snapshot = null;
				try
				{
					if (doc.IsDisposed || session.Doc != doc || session != _book.Active)
						return false;

					// Regenerate earlier appearances through the normal delta writer on explicit save.
					foreach (var annotation in session.AnnotsByPage.Values.SelectMany(page => page))
					{
						if (annotation.HasLegacyInkLine || annotation.RequiresSharedMarkupSave)
						{
							upgradedMarkup.Add((annotation, annotation.HasLegacyInkLine, annotation.RequiresSharedMarkupSave));
							annotation.HasLegacyInkLine = false;
							annotation.RequiresSharedMarkupSave = false;
						}
						if (RevisionCloudGeometry.IsCloud(annotation) && !annotation.HasOutlineOnlyCloudAppearance)
						{
							restyledClouds.Add(annotation);
							annotation.HasOutlineOnlyCloudAppearance = true;
						}
						if (annotation.Measurement is not { } measurement)
							continue;
						bool upgradeDimension = measurement.Version < MeasurementSpec.AlignedDimensionVersion &&
							MeasurementGeometry.IsLinearDimension(measurement.Kind);
						bool restylePath = !measurement.HasStyledPathAppearance && (measurement.Kind switch
						{
							MeasurementKind.Area => annotation.HasFillContent || annotation.LineStyle != LineStyles.Solid,
								MeasurementKind.Polylength => annotation.Arrow != ArrowStyles.None || annotation.ArrowTail != ArrowStyles.None ||
									annotation.LineStyle != LineStyles.Solid,
							_ => false
						});
						if ((!upgradeDimension && !restylePath) ||
							measurement.LabelOutline is not { Count: > 0 } ||
							!MeasurementGeometry.Valid(annotation.Pts, measurement.Kind) ||
							measurement.LabelCacheKey != MeasurementGeometry.LabelCacheKey(annotation))
							continue;
						if (upgradeDimension)
						{
							upgradedDimensions.Add((measurement, measurement.Version));
							measurement.Version = MeasurementSpec.AlignedDimensionVersion;
						}
						if (restylePath)
						{
							restyledPaths.Add(measurement);
							measurement.HasStyledPathAppearance = true;
						}
					}
					var prepared = await Task.Run(() => BuildEditableSnapshot(doc, session));
					snapshot = prepared.Document;
					if (doc.IsDisposed || session.Doc != doc || session != _book.Active)
						return false;

					List<OutlineItem>? pendingBookmarks = session.PendingBookmarks;
					List<OutlineItem>? persistedBookmarks = pendingBookmarks != null
						? RegionBookmarkText.CloneTree(pendingBookmarks)
						: session == _book.Active && doc == session.Doc && session.BookmarkLoadError == null && session.BookmarkReadOperations == 0
							? _bookmarks.Select(node => node.ToOutlineItem()).ToList()
							: null;
					if (_stagedEdits.Remove(doc, out StagedEdit previous))
						previous.Document.Dispose();
					_stagedEdits[doc] = new StagedEdit(snapshot, new HashSet<string>(), null,
						pendingBookmarks != null || session.Undo.ContainsCommand<LayerStateCommand>(), null, persistedBookmarks,
						prepared.AnnotationState);
					Logger.Info($"[SAVE-ANNOTATIONS] added={prepared.Delta.Added} modified={prepared.Delta.Modified} removed={prepared.Delta.Removed} pages={prepared.Delta.Pages}");
					snapshot = null; // The staged edit now owns this document.
				}
				finally
				{
					snapshot?.Dispose();
					_gate.Release();
				}

				stage.Text = UiText.L("正在写入文件…");
				saved = await PersistAndReloadAsync(UiText.L("保存"), doc, target, onError, createNew);
				if (saved)
					TxtStatus.Text = UiText.L("已保存 PDF（包含批注、书签和页面内容修改）");
				return saved;
			}
			catch (Exception error)
			{
				if (!ReferenceEquals(previousVersion, session.DiskVersion))
				{
					WarnCommittedSave(error);
					return false;
				}
				onError(error);
				TxtStatus.Text = UiText.L("保存失败，编辑已保留：") + error.Message;
				return false;
			}
		}
		finally
		{
			if (!saved && ReferenceEquals(previousVersion, session.DiskVersion))
			{
				foreach (var (measurement, oldVersion) in upgradedDimensions)
					measurement.Version = oldVersion;
				foreach (var measurement in restyledPaths)
					measurement.HasStyledPathAppearance = false;
				foreach (var annotation in restyledClouds)
					annotation.HasOutlineOnlyCloudAppearance = false;
				foreach (var (annotation, ink, shared) in upgradedMarkup)
				{
					annotation.HasLegacyInkLine = ink;
					annotation.RequiresSharedMarkupSave = shared;
				}
			}
			progressCanClose = true;
			_saveProgressDialog?.Hide();
			try
			{
				if (showing != null)
				{
					await showing;
				}
			}
			finally
			{
				_saveProgressDialog = null;
				_saveRunning = false;
				SaveEnableWindow(window, wasEnabled);
				_lastSaveMilliseconds = elapsed.Elapsed.TotalMilliseconds;
				Logger.Info($"[SAVE-PERF] totalMs={_lastSaveMilliseconds:F1}");
			}
		}
	}
}
