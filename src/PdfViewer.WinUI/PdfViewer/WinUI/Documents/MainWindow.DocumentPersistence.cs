using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Action<string>? _saveAfterWriteProbe;
	private Action<bool>? _saveSnapshotProbe;
	private Action<AssemblyMergeDestination.RenameStep>? _renameAcknowledgementProbe;

	private void WarnCommittedSave(Exception error)
	{
		TxtStatus.Text = UiText.L("文件已写入，但窗口未完成更新。请核对文件并重新打开。");
		Logger.Warn("[SAVE-POSTCOMMIT] " + error);
	}

	private enum SaveState { Stopped, Unchanged, AppliedInMemory, Published, PublishedWithBackup, PublishedNeedsReload, Failed, RestoreBackup, Unconfirmed }

	private readonly record struct SaveResult(SaveState State, Exception? Error = null, string? BackupPath = null)
	{
		internal bool Completed => State is SaveState.Published or SaveState.Unchanged or SaveState.AppliedInMemory;
		internal bool DiskPublished => State is SaveState.Published or SaveState.PublishedWithBackup or SaveState.PublishedNeedsReload;
		internal bool OfferRecovery => State is SaveState.Failed or SaveState.RestoreBackup or SaveState.Unconfirmed;

		internal static SaveResult Failure(Exception error) => error switch
		{
			AssemblyMergeDestination.RecoveryException rollback => new(SaveState.RestoreBackup, error, rollback.BackupPath),
			AssemblyMergeDestination.UnconfirmedSaveException uncertain => new(SaveState.Unconfirmed, error, uncertain.PossibleBackup),
			_ => new(SaveState.Failed, error)
		};
	}

	private async Task<bool> PersistAndReloadAsync(string reason, PdfDocument? expectedDocument = null) =>
		(await PersistDocumentAsync(reason, expectedDocument)).Completed;

	private async Task<SaveResult> PersistDocumentAsync(string reason, PdfDocument? expectedDocument = null, string? outputPath = null, bool createNew = false,
		Func<Task<StagedEdit>>? prepareEdit = null, AssemblyMergeDestination.SavePhases? phases = null)
	{
		PdfDocument source = expectedDocument ?? _doc;
		if (source == null)
		{
			return default;
		}
		TabSession session = _book.Sessions.FirstOrDefault((TabSession s) => s.Doc == source);
		if (session == null)
		{
			return default;
		}
		AssemblyMergeDestination.Approval? published = null;
		AssemblyMergeDestination.SaveIntent? intent = null;
		string? retainedBackup = null;
		DocumentHistoryFrame? flattenAfter = null;
		bool keptBookmarkTree = false;
		bool firstSave = session.RequiresSaveAs;
		bool cacheOnly = firstSave && outputPath == null;
		string target = outputPath ?? source.FilePath;
		if (!cacheOnly && string.IsNullOrEmpty(target))
			return default;
		await _gate.WaitAsync();
		try
		{
			if (source.IsDisposed || session.Doc != source)
			{
				return default;
			}
			bool signedCopy = source.HasSignatures && createNew && !_stagedEdits.ContainsKey(source);
			if (!signedCopy && SignedDocumentEditingBlocked(source))
			{
				return default;
			}
			// Keep preparation and publication on one gate lease so old previews
			// cannot start another full-document snapshot between the two steps.
			if (prepareEdit != null)
			{
				var edit = await prepareEdit();
				if (_stagedEdits.Remove(source, out var previous))
					previous.Document.Dispose();
				_stagedEdits[source] = edit;
			}
			_stagedEdits.TryGetValue(source, out StagedEdit staged);
			PdfDocument document = staged?.Document ?? source;
			var savedBookmarks = staged?.PersistedBookmarks is { } items ? JsonSerializer.Serialize(items) : null;
			// Pending bookmark destinations already refer to PDF page objects on the
			// insertion copy. Read the resulting page numbers after serialization.
			bool rebaseBookmarks = prepareEdit != null && session.PendingBookmarks != null;
			var approval = session.DiskVersion;
			if (!cacheOnly && !createNew && !firstSave)
			{
				if (session.SaveNeedsReview) throw new AssemblyMergeDestination.VersionConflictException();
				intent = new AssemblyMergeDestination.SaveIntent(_recoveryStore.Saves, _recoverable.GetValueOrDefault(session)?.Id,
					!session.DisallowLocalSnapshots && source.AllowsEditRecovery ? _recoveryStore.Protected : null)
				{
					AcknowledgementProbe = _renameAcknowledgementProbe
				};
			}
			// Blank-page insertion publishes immediately with input locked, just like an explicit save.
			phases?.Mark("stage");
			var (savedState, pdfDocument) = _saveRunning || prepareEdit != null ? await Task.Run(Prepare) : Prepare();
			try
			{
				if (published != null)
				{
					session.DiskVersion = published;
					session.SaveNeedsReview = false;
				}
				_pageCommandProgressProbe?.Invoke("persisted");
				session.Doc = pdfDocument;
				session.FilePath = cacheOnly ? null : target;
				session.PageCount = pdfDocument.PageCount;
				session.CurrentPage = Math.Clamp(session.CurrentPage, 0, pdfDocument.PageCount - 1);
				pdfDocument = null;
				if (published != null)
				{
					_saveSnapshotProbe?.Invoke(staged?.ReuseSerializedBytes == true);
					_saveAfterWriteProbe?.Invoke("history");
				}
				if (staged != null)
				{
					if (staged.ProtectDocumentHistory && session.Undo.ContainsCommand<DocumentSnapshotCommand>())
					{
						session.Undo.DiscardHistoryThrough<DocumentSnapshotCommand>();
					}
					if (staged.ProtectDocumentHistory && session.Undo.ContainsCommand<FlattenSnapshotCommand>())
					{
						session.Undo.DiscardHistoryThrough<FlattenSnapshotCommand>();
					}
					if (staged.ProtectDocumentHistory && session.Undo.ContainsCommand<EraseSnapshotCommand>())
					{
						session.Undo.DiscardHistoryThrough<EraseSnapshotCommand>();
					}
					if (staged.ReplacementAnnotations != null)
					{
						session.AnnotsByPage.Clear();
						foreach (KeyValuePair<int, List<AnnotSpec>> replacementAnnotation in staged.ReplacementAnnotations)
						{
							session.AnnotsByPage[replacementAnnotation.Key] = replacementAnnotation.Value;
						}
						session.Undo.Clear();
					}
					foreach (var (page, annotations) in session.AnnotsByPage)
					{
						var removed = staged.RemovedByPage?.GetValueOrDefault(page) ?? staged.RemovedIds;
						if (removed.Count > 0) annotations.RemoveAll(a => removed.Contains(a.Id));
					}
					DocumentHistoryFrame before = staged.FlattenBefore;
					if ((object)before != null)
					{
						DocumentHistoryFrame after = flattenAfter!;
						session.Undo.RegisterHeavyType(typeof(FlattenSnapshotCommand));
						session.Undo.Push(new FlattenSnapshotCommand(() => RestoreDocumentHistoryFrameAsync(session, after), () => RestoreDocumentHistoryFrameAsync(session, before)));
					}
					else if (staged.RemovedIds.Count > 0)
					{
						session.Undo.Clear();
					}
				}
				session.MarkAnnotationsSaved(savedState);
				if (published != null) TextDraftFileSaved(session);
				if (published != null) _saveAfterWriteProbe?.Invoke("bookmarks");
				if (savedBookmarks != null)
				{
					keptBookmarkTree = session == _book.Active;
					session.SavedBookmarks = savedBookmarks;
					if (rebaseBookmarks) keptBookmarkTree = false;
					if (rebaseBookmarks || (session.PendingBookmarks != null && JsonSerializer.Serialize(session.PendingBookmarks) == session.SavedBookmarks))
					{
						session.PendingBookmarks = null;
					}
				}
				_thumbGen++;
				_warmGen++;
				_tileGen++;
				if (published != null) _saveAfterWriteProbe?.Invoke("release");
			}
			finally
			{
				pdfDocument?.Dispose();
				if (session.Doc != source) source.Dispose();
			}
			(AnnotationSaveState SavedState, PdfDocument Replacement) Prepare()
			{
				if (signedCopy)
					EnsureSignedOriginal(source, session);
				// The editable snapshot is already serialized. Only reuse its bytes when neither
				// the annotation writer nor the bookmark writer touched it after reopening.
				PdfDocument pdfDocument2 = signedCopy || staged?.ReuseSerializedBytes == true
					? document.CreateOriginalSnapshot(target)
					: document.CreateSavedSnapshot(target, UiText.L("PDFium 无法写入，编辑状态已保留。"));
				try
				{
					phases?.Mark("serializeOpen");
					_pageCommandProgressProbe?.Invoke("serializedAndOpened");
					staged?.ShxConversion?.Verify(pdfDocument2);
					if (rebaseBookmarks)
					{
						var tree = pdfDocument2.GetBookmarksTree().Cast<OutlineItem>().ToList();
						savedBookmarks = JsonSerializer.Serialize(tree);
					}
					pdfDocument2.DisableLineWeights = source.DisableLineWeights;
					// PageCount describes the opened revision. Insertions can change the native count in place.
					if (pdfDocument2.PageCount != PdfiumNative.FPDF_GetPageCount(document.DocPtr))
						throw new IOException("Saved page count changed.");
					var state = staged?.PersistedAnnotations ?? AnnotationSaveState.Capture(AnnotPdfReader.Read(pdfDocument2));
					if (staged?.FlattenBefore != null)
					{
						// Prepare both the validated baseline and undo payload before replacing the file.
						var pages = session.AnnotsByPage.ToDictionary(pair => pair.Key, pair =>
						{
							var removed = staged.RemovedByPage?.GetValueOrDefault(pair.Key) ?? staged.RemovedIds;
							return (List: pair.Value, Members: pair.Value.Where(a => !removed.Contains(a.Id)).ToList());
						});
						flattenAfter = new(pdfDocument2.GetOriginalBytes(), session.CurrentPage, session.Rotation, pages,
							session.HistoryValues.Capture(pages.ToDictionary(p => p.Key, p => p.Value.Members)), session.PendingBookmarks);
					}
					if (!cacheOnly)
					{
						phases?.Mark("validate");
						_pageCommandProgressProbe?.Invoke("saveValidated");
						published = AssemblyMergeDestination.SaveDocument(approval, target, firstSave || createNew,
							pdfDocument2, path => retainedBackup = path, intent, phases);
					}
					return (state, pdfDocument2);
				}
				catch
				{
					pdfDocument2.Dispose();
					throw;
				}
			}
		}
		catch (Exception ex)
		{
			if (published != null)
			{
				return NeedsReload(ex);
			}
			if (ex is AssemblyMergeDestination.UnconfirmedSaveException or AssemblyMergeDestination.RecoveryException)
				session.SaveNeedsReview = true;
			Logger.Warn($"[{reason}] 保存未确认：{ex}");
			TxtStatus.Text = ex is AssemblyMergeDestination.HistoryWriteException ? HistoryFailureText() :
				ex is AssemblyMergeDestination.UnconfirmedSaveException uncertain
				? UnconfirmedSaveDetails(uncertain)
				: ex is AssemblyMergeDestination.RecoveryException rollback
				? UiText.L("保留了原文件的备份") + " " + rollback.BackupPath
				: ex is AssemblyMergeDestination.VersionConflictException
					? UiText.L("文件已更改，已停止保存。请另存为新 PDF。")
					: UiText.LF($"{reason} 保存失败，原文档和批注已保留：{ex.Message}");
			return SaveResult.Failure(ex);
		}
		finally
		{
			try
			{
				if (_stagedEdits.Remove(source, out StagedEdit value))
					value.Document.Dispose();
			}
			finally { _gate.Release(); }
			// Retire the old checkpoint even when history/bookmark/UI refresh failed
			// after publication. Keep the intent until the old record was drained.
			if (published != null)
			{
				try
				{
					bool drained = await EndDocumentRecoveryAsync(session);
					if (session.Doc != source && _book.Sessions.Contains(session)) TrackDocumentRecovery(session);
					if (drained && intent?.Entry != null) await Task.Run(intent.Retire);
				}
				catch (Exception cleanup) { Logger.Exception("Post-commit recovery cleanup", cleanup); }
			}
		}
		try
		{
			if (!cacheOnly) _saveAfterWriteProbe?.Invoke("presentation");
			if (session == _book.Active)
			{
				AbortInteraction();
				InvalidateDerivedCaches();
				RefreshThumbList();
				if (keptBookmarkTree)
				{
					RefreshBookmarkList();
				}
				else
				{
					LoadBookmarksForDoc();
				}
				RefreshAnnoPanelList();
				RebuildAnnotLayer();
				RequestRender("PersistAndReloadAsync");
				if (CursorModeNow == CursorMode.Select)
					await EnsureTextSnapshotAsync();
			}
			TxtStatus.Text = cacheOnly ? UiText.LF($"{reason} 已应用。") : UiText.LF($"{reason} 已保存并重载。");
			Logger.Info("[" + reason + "] 事务提交并重载完成");
			if (intent?.HistoryWarning == true)
			{
				TxtStatus.Text = UiText.L("PDF 已保存，历史版本尚待核对。请重启后核对这次保存。");
				return new(SaveState.PublishedWithBackup, BackupPath: retainedBackup);
			}
			if (retainedBackup != null)
			{
				TxtStatus.Text = UiText.L("保留了原文件的备份") + " " + retainedBackup;
				return new(SaveState.PublishedWithBackup, BackupPath: retainedBackup);
			}
		}
		catch (Exception error) when (published != null)
		{
			return NeedsReload(error);
		}
		phases?.Mark("reload");
		return new(cacheOnly ? SaveState.AppliedInMemory : SaveState.Published);

		SaveResult NeedsReload(Exception error)
		{
			WarnCommittedSave(error);
			if (retainedBackup != null)
				TxtStatus.Text += " " + UiText.L("保留了原文件的备份") + " " + retainedBackup;
			return new(SaveState.PublishedNeedsReload, error, retainedBackup);
		}
	}
}
