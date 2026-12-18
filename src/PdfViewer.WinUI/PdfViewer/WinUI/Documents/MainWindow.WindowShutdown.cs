using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
	{
		if (!_shutdownComplete)
		{
			args.Cancel = true;
			await RequestWindowCloseAsync();
		}
	}

	private async Task RequestWindowCloseAsync()
	{
		await WaitForColorApplyAsync();
		if (_shutdownComplete)
		{
			return;
		}
		if (_saveRecoveryActive)
		{
			TxtStatus.Text = UiText.L("请先处理保存提醒；当前窗口保持打开。");
		}
		else
		{
			if (_shutdownRequested || _closePromptActive || _documentBatchRunning)
			{
				return;
			}
			_closePromptActive = true;
			try
			{
				_layerDeleteCancel?.Cancel();
				_layerMergeCancel?.Cancel();
				while (_pageEditInFlight || _saveRunning || _historyRunning || _eraseInFlight || _flattenInFlight || _restoreInFlight > 0 || _layerEditBusy || _annotationApplyBusy)
				{
					await Task.Delay(25);
				}
				_layerDeleteDialog?.Hide();
				while (_layerDeleteDialog != null)
				{
					await Task.Delay(25);
				}
				_layerMergeDialog?.Hide();
				while (_layerMergeDialog != null)
				{
					await Task.Delay(25);
				}
				_annotationApplyDialog?.Hide();
				while (_annotationApplyDialog != null)
				{
					await Task.Delay(25);
				}
				FinishInlineText();
				if (_contentTextEditor != null && !await CompleteContentTextAsync())
				{
					return;
				}
				while (_contentEditBusy)
				{
					await Task.Delay(25);
				}
				ExitContentEditing();
				_documentOutputCancel?.Cancel();
				while (_documentOutputBusy)
				{
					await Task.Delay(25);
				}
				_documentOutputDialog?.Hide();
				_assemblyCancel?.Cancel();
				while (_assemblyBusy)
				{
					await Task.Delay(25);
				}
				_assemblyDialog?.Hide();
				while (_assemblyDialog != null)
				{
					await Task.Delay(25);
				}
				_assemblyCompletionDialog?.Hide();
				while (_assemblyCompletionDialog != null)
				{
					await Task.Delay(25);
				}
				_cadExportCancel?.Cancel();
				while (_cadExportBusy)
				{
					await Task.Delay(25);
				}
				_cadExportDialog?.Hide();
				while (_cadExportDialog != null)
				{
					await Task.Delay(25);
				}
				while (_cadExportOpening)
				{
					await Task.Delay(25);
				}
				_drawingRenameCancel?.Cancel();
				while (_drawingRenameBusy)
				{
					await Task.Delay(25);
				}
				_drawingRenameDialog?.Hide();
				while (_drawingRenameDialog != null)
				{
					await Task.Delay(25);
				}
				if (_printWorkflow)
				{
					_printingCancel?.Cancel();
					_printSettingsDialog?.Hide();
					while (_printWorkflow)
					{
						await Task.Delay(25);
					}
				}
				CancelOcr();
				_ocrResultDialog?.Hide();
				while (_ocrModelChanging)
				{
					await Task.Delay(25);
				}
				_ocrSettingsDialog?.Hide();
				if (_colorWorkflowRunning)
				{
					_colorWorkflowCancel?.Cancel();
					_colorDialog?.Hide();
					while (_colorWorkflowRunning)
					{
						await Task.Delay(25);
					}
				}
				if (_regionDialogOpen)
				{
					_regionWorkflowCancel?.Cancel();
					_bookmarkDialog?.Hide();
					CancelBookmarkPick();
					while (_regionDialogOpen)
					{
						await Task.Delay(25);
					}
				}
				if (!await ConfirmUnsavedWindowCloseAsync())
				{
					return;
				}

				await Task.WhenAll(_closingTabs.Values.Select(pending => pending.Task).ToArray());
				await Task.WhenAll(_book.Sessions.Select(session => EndDocumentRecoveryAsync(session)).ToArray());
				await ShutdownDocumentsAsync();
				_shutdownComplete = true;
				Close();
			}
			catch (Exception ex)
			{
				Logger.Warn("[CLOSE] Exit cancelled: " + ex);
				TxtStatus.Text = UiText.L("退出已取消，未保存的编辑仍保留：") + ex.Message;
				return;
			}
			finally
			{
				_closePromptActive = false;
			}
		}
	}

	private async Task<bool> ConfirmUnsavedWindowCloseAsync()
	{
		if (!CommitBookmarkRename())
		{
			return false;
		}
		TabSession[] dirty = _book.Sessions.Where(session => session.HasUnsavedChanges).ToArray();
		if (dirty.Length == 0)
		{
			return true;
		}
		ContentDialog dialog = (_windowCloseDialog = new ContentDialog
		{
			Title = UiText.L("退出 LYPDF"),
			Content = UiText.LF($"有 {dirty.Length} 个 PDF 待保存。是否保存后退出？"),
			PrimaryButtonText = UiText.L("保存并退出"),
			SecondaryButtonText = UiText.L("放弃并退出"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Close
		});
		ContentDialogResult contentDialogResult;
		try
		{
			contentDialogResult = await DialogHost.ShowAsync(dialog, RootGrid);
		}
		finally
		{
			if ((object)_windowCloseDialog == dialog)
			{
				_windowCloseDialog = null;
			}
		}
		return contentDialogResult switch
		{
			ContentDialogResult.Secondary => true, 
			ContentDialogResult.Primary => await SaveDirtyDocumentsAsync(dirty, forExit: true),
			_ => false, 
		};
	}

	private async Task<bool> SaveDirtyDocumentsAsync(IReadOnlyList<TabSession> dirty, bool forExit = false)
	{
		foreach (TabSession session in dirty)
		{
			if (!await SaveDocumentIfDirtyAsync(session))
			{
				return ReportUnsavedDocument(session, forExit);
			}
		}
		TabSession? remaining = _book.Sessions.FirstOrDefault(session => session.HasUnsavedChanges);
		return remaining == null || ReportUnsavedDocument(remaining, forExit);
	}

	private async Task<bool> SaveDocumentIfDirtyAsync(TabSession session)
	{
		if (session.Doc is not { IsDisposed: false } || !_book.Sessions.Contains(session))
			return false;
		if (!session.HasUnsavedChanges)
			return true;

		await ActivateSessionAsync(session);
		while (session.BookmarkReadOperations > 0 && _book.Active == session && session.Doc is { IsDisposed: false })
			await Task.Delay(25);
		return _book.Active == session && session.Doc is { IsDisposed: false } &&
			await SaveCurrentPdfAsync() && session.Doc is { IsDisposed: false } && !session.HasUnsavedChanges;
	}

	private bool ReportUnsavedDocument(TabSession session, bool forExit)
	{
		string detail = TxtStatus.Text;
		string summary = forExit
			? UiText.LF($"「{session.DisplayName}」未保存，已取消退出。")
			: UiText.LF($"「{session.DisplayName}」未保存，批量操作已停止。");
		TxtStatus.Text = summary + " " + detail;
		return false;
	}

	internal Task ShutdownDocumentsAsync()
	{
		if (_shutdownTask != null)
		{
			return _shutdownTask;
		}
		_shutdownRequested = true;
		EditingReview?.Close(true);
		UpdatePdfLoadingNotice();
		_externalAnnotationReadCancel?.Cancel();
		ForgetBaseRaster();
		_documentFindCancel?.Cancel();
		_findNavigationGeneration++;
		_windowCloseDialog?.Hide();
		CancelSignatureVerification();
		_signatureDetailsDialog?.Hide();
		ExitContentEditing();
		_documentOutputCancel?.Cancel();
		_documentOutputDialog?.Hide();
		_spreadGeneration++;
		_spreadTimer?.Stop();
		_continuousGeneration++;
		_continuousTimer?.Stop();
		_assemblyCancel?.Cancel();
		_assemblyDialog?.Hide();
		_assemblyCompletionDialog?.Hide();
		_layerDeleteCancel?.Cancel();
		_layerDeleteDialog?.Hide();
		_layerMergeCancel?.Cancel();
		_layerMergeDialog?.Hide();
		_cadExportCancel?.Cancel();
		_cadExportDialog?.Hide();
		_printingCancel?.Cancel();
		CancelOcr();
		_ocrResultDialog?.Hide();
		_ocrSettingsDialog?.Hide();
		_ocrIdleTimer?.Stop();
		_colorWorkflowCancel?.Cancel();
		_colorDialog?.Hide();
		_regionWorkflowCancel?.Cancel();
		CancelBookmarkPick();
		_bookmarkDialog?.Hide();
		CancelPageRenderWork();
		_wheelSharpRequest = null;
		_lastWheelPageDraw = null;
		_thumbGen++;
		_warmGen++;
		_overlayDocBGen++;
		InvalidateSharpPage();
		_mulBdGen++;
		_thumbTimer?.Stop();
		_vectorRefreshTimer?.Stop();
		_zoomDebounce?.Stop();
		_tileScrollTimer?.Stop();
		_stTimer?.Stop();
		return _shutdownTask = DrainAndDisposeAsync();
	}

	private async Task DrainAndDisposeAsync()
	{
		await StopAutomationAsync();
		await ObserveReaderWorkAsync(_pageRenderTask ?? Task.CompletedTask, "PAGE-RENDER-SHUTDOWN");
		await ObserveReaderWorkAsync(_ocrTask ?? Task.CompletedTask, "OCR-SHUTDOWN");
		await ObserveReaderWorkAsync(_printingTask ?? Task.CompletedTask, "PRINT-SHUTDOWN");
		await ObserveReaderWorkAsync(_documentOutputTask ?? Task.CompletedTask, "DOCUMENT-OUTPUT-SHUTDOWN");
		await ObserveReaderWorkAsync(_assemblyTask ?? Task.CompletedTask, "ASSEMBLY-SHUTDOWN");
		await ObserveReaderWorkAsync(_layerDeleteTask ?? Task.CompletedTask, "LAYER-DELETE-SHUTDOWN");
		await ObserveReaderWorkAsync(_layerMergeTask ?? Task.CompletedTask, "LAYER-MERGE-SHUTDOWN");
		await ObserveReaderWorkAsync(_cadExportPreparationTask ?? Task.CompletedTask, "CAD-PREPARE-SHUTDOWN");
		await ObserveReaderWorkAsync(_cadExportTask ?? Task.CompletedTask, "CAD-EXPORT-SHUTDOWN");
		await ObserveReaderWorkAsync(_spreadRenderTask ?? Task.CompletedTask, "SPREAD-RENDER-SHUTDOWN");
		await ObserveReaderWorkAsync(_continuousRenderTask ?? Task.CompletedTask, "CONTINUOUS-RENDER-SHUTDOWN");
		await ObserveReaderWorkAsync(_continuousReleaseTask ?? Task.CompletedTask, "CONTINUOUS-RELEASE-SHUTDOWN");
		await ObserveReaderWorkAsync(_sharpRenderTask ?? Task.CompletedTask, "SHARP-RENDER-SHUTDOWN");
		await ObserveReaderWorkAsync(_contentTextPreviewTask ?? Task.CompletedTask, "TEXT-PREVIEW-SHUTDOWN");
		if (_ocrService != null)
		{
			await Task.Run((Action)_ocrService.Dispose);
		}
		_ocrView = null;
		_ocrSelectionCacheView = null;
		_ocrSelectionLines.Clear();
		await _gate.WaitAsync();
		try
		{
			_spreadSnapshot?.Dispose();
			_spreadSnapshot = null;
			_spreadSource = null;
			_continuousSnapshot?.Dispose();
			_continuousSnapshot = null;
			_continuousSnapshotSource = null;
			foreach (var vectorDocument in _vectorDocuments)
			{
				vectorDocument.Document.Dispose();
			}
			_vectorDocuments.Clear();
			_snapshotTiles.Clear();
			_snapshotTileComposites.Clear();
			_vectorSnapshotCache.Clear();
			_snapshotRasterCache.Clear();
			_docB?.Dispose();
			_docB = null;
			foreach (StagedEdit value in _stagedEdits.Values)
			{
				value.Document.Dispose();
			}
			_stagedEdits.Clear();
			foreach (TabSession session in _book.Sessions)
			{
				session.Doc?.Dispose();
				session.Doc = null;
			}
			_book.ClearAll();
		}
		finally
		{
			_gate.Release();
		}
	}
}
