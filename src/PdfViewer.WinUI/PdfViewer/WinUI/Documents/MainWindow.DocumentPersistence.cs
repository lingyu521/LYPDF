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

	private void WarnCommittedSave(Exception error)
	{
		TxtStatus.Text = UiText.L("文件已写入，但窗口未完成更新。请核对文件并重新打开。");
		Logger.Warn("[SAVE-POSTCOMMIT] " + error);
	}

	private async Task<bool> PersistAndReloadAsync(string reason, PdfDocument? expectedDocument = null, string? outputPath = null, Action<Exception>? onError = null, bool createNew = false)
	{
		PdfDocument source = expectedDocument ?? _doc;
		if (source == null)
		{
			return false;
		}
		TabSession session = _book.Sessions.FirstOrDefault((TabSession s) => s.Doc == source);
		if (session == null)
		{
			return false;
		}
		bool diskCommitted = false;
		string? retainedBackup = null;
		bool committed = false;
		bool keptBookmarkTree = false;
		bool firstSave = session.RequiresSaveAs;
		bool cacheOnly = firstSave && outputPath == null;
		string target = outputPath ?? source.FilePath;
		if (!cacheOnly && string.IsNullOrEmpty(target))
			return false;
		await _gate.WaitAsync();
		try
		{
			if (source.IsDisposed || session.Doc != source)
			{
				return false;
			}
			bool signedCopy = source.HasSignatures && createNew && !_stagedEdits.ContainsKey(source);
			if (!signedCopy && SignedDocumentEditingBlocked(source))
			{
				return false;
			}
			_stagedEdits.TryGetValue(source, out StagedEdit staged);
			PdfDocument document = staged?.Document ?? source;
			var savedBookmarks = staged?.PersistedBookmarks is { } items ? JsonSerializer.Serialize(items) : null;
			var approval = session.DiskVersion;
			var (historyBytes, pdfDocument) = !_saveRunning ? Prepare() : await Task.Run(Prepare);
			try
			{
				session.Doc = pdfDocument;
				session.FilePath = cacheOnly ? null : target;
				session.PageCount = pdfDocument.PageCount;
				session.CurrentPage = Math.Clamp(session.CurrentPage, 0, pdfDocument.PageCount - 1);
				pdfDocument = null;
				if (diskCommitted) _saveAfterWriteProbe?.Invoke("history");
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
						DocumentHistoryFrame after = CaptureDocumentHistoryFrame(session, historyBytes!);
						session.Undo.RegisterHeavyType(typeof(FlattenSnapshotCommand));
						session.Undo.Push(new FlattenSnapshotCommand(() => RestoreDocumentHistoryFrameAsync(session, after), () => RestoreDocumentHistoryFrameAsync(session, before)));
					}
					else if (staged.RemovedIds.Count > 0)
					{
						session.Undo.Clear();
					}
				}
				if (staged?.PersistedAnnotations is { } savedAnnotations)
					session.MarkAnnotationsSaved(savedAnnotations);
				else
					session.MarkAnnotationsSaved(AnnotPdfReader.Read(session.Doc));
				if (diskCommitted) _saveAfterWriteProbe?.Invoke("bookmarks");
				if (savedBookmarks != null)
				{
					keptBookmarkTree = session == _book.Active;
					session.SavedBookmarks = savedBookmarks;
					if (session.PendingBookmarks != null && JsonSerializer.Serialize(session.PendingBookmarks) == session.SavedBookmarks)
					{
						session.PendingBookmarks = null;
					}
				}
				_thumbGen++;
				_warmGen++;
				_tileGen++;
				if (diskCommitted) _saveAfterWriteProbe?.Invoke("release");
				committed = true;
			}
			finally
			{
				pdfDocument?.Dispose();
				if (session.Doc != source) source.Dispose();
			}
			(byte[]? HistoryBytes, PdfDocument Replacement) Prepare()
			{
				if (signedCopy)
					EnsureSignedOriginal(source, session);
				PdfDocument pdfDocument2 = signedCopy
					? source.CreateOriginalSnapshot(target)
					: document.CreateSavedSnapshot(target, UiText.L("PDFium 无法写入，编辑状态已保留。"));
				try
				{
					staged?.ShxConversion?.Verify(pdfDocument2);
					pdfDocument2.DisableLineWeights = source.DisableLineWeights;
					// Only flatten undo needs a separate mutable array. Prepare it before the disk commit.
					byte[]? history = staged?.FlattenBefore == null ? null : pdfDocument2.GetOriginalBytes();
					if (!cacheOnly)
					{
						session.DiskVersion = AssemblyMergeDestination.SaveDocument(approval, target, firstSave || createNew,
							pdfDocument2, path => retainedBackup = path);
						diskCommitted = true;
					}
					return (HistoryBytes: history, Replacement: pdfDocument2);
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
			if (diskCommitted)
			{
				WarnCommittedSave(ex);
				return false;
			}
			onError?.Invoke(ex);
			Logger.Warn($"[{reason}] 保存未提交：{ex}");
			TxtStatus.Text = ex is AssemblyMergeDestination.RecoveryException rollback
				? UiText.L("保留了原文件的备份") + " " + rollback.BackupPath
				: ex is AssemblyMergeDestination.VersionConflictException
					? UiText.L("文件已更改，已停止保存。请另存为新 PDF。")
					: UiText.LF($"{reason} 保存失败，原文档和批注已保留：{ex.Message}");
		}
		finally
		{
			if (_stagedEdits.Remove(source, out StagedEdit value))
			{
				value.Document.Dispose();
			}
			_gate.Release();
		}
		if (!committed)
		{
			return false;
		}
		try
		{
			if (!cacheOnly)
			{
				await EndDocumentRecoveryAsync(session);
				if (_book.Sessions.Contains(session)) TrackDocumentRecovery(session);
			}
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
			if (retainedBackup != null)
			{
				TxtStatus.Text = UiText.L("保留了原文件的备份") + " " + retainedBackup;
				return false;
			}
		}
		catch (Exception error) when (diskCommitted)
		{
			WarnCommittedSave(error);
			return false;
		}
		return true;
	}
}
