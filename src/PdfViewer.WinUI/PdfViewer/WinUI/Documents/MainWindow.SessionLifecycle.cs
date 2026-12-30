using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using PdfViewer.Services.Automation;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;
using PdfViewer.Services.Theme;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal Task OpenForwardedFiles(IReadOnlyList<string> files) =>
		ObserveReaderWorkAsync(OpenForwardedFilesAsync(files), "FORWARDED-OPEN");

	private async Task OpenForwardedFilesAsync(IReadOnlyList<string> files)
	{
		if (files == null || files.Count == 0 || _shutdownRequested)
		{
			return;
		}

		int opened = 0;
		int failed = 0;
		foreach (string file in files)
		{
			if (!string.IsNullOrWhiteSpace(file) && await OpenPdfAsync(file))
				opened++;
			else
				failed++;
		}
		if (failed > 0 && !_shutdownRequested)
		{
			TxtStatus.Text = UiText.LF($"已打开 {opened} 个文件 · {failed} 个未能打开（不存在或已达 {20} 个上限）");
		}
	}

	private async void BtnOpen_Click(object sender, RoutedEventArgs e)
	{
		await PickAndOpenAsync();
	}

	internal async Task PickAndOpenAsync()
	{
		Windows.Storage.Pickers.FileOpenPicker fileOpenPicker = new Windows.Storage.Pickers.FileOpenPicker
		{
			FileTypeFilter = { ".pdf" }
		};
		nint windowHandle = WindowNative.GetWindowHandle(this);
		InitializeWithWindow.Initialize(fileOpenPicker, windowHandle);
		StorageFile storageFile = await fileOpenPicker.PickSingleFileAsync();
		if (storageFile != null)
		{
			await OpenPdfAsync(storageFile.Path);
		}
	}

	private async void OpenPdf(string path, bool forceReload = false)
	{
		await OpenPdfAsync(path, forceReload);
	}

	private async Task<bool> OpenPdfAsync(string path, bool forceReload = false, bool assemblyOutput = false, bool fromRecent = false, StartupPdfRead? startup = null, Func<Task<bool>>? verifySearch = null, Func<Task<FileStream?>>? searchSource = null)
	{
		using var operation = ReliabilityDiagnostics.Begin(DiagnosticKind.OpenPdf);
		try { path = System.IO.Path.GetFullPath(path); }
		catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
		{
			operation?.Fail(error.HResult);
			TxtStatus.Text = error.Message;
			return false;
		}
		bool succeeded = await OpenPdfCoreAsync(path, () => PdfDocument.OpenReaderFile(path), forceReload, assemblyOutput, operation, fromRecent, startup, verifySearch, searchSource);
		if (succeeded) operation?.Complete();
		return succeeded;
	}

	private async Task<bool> OpenPdfCoreAsync(string? path, Func<PdfDocument> load, bool forceReload, bool assemblyOutput, ReliabilityDiagnostics.Operation? operation, bool fromRecent = false, StartupPdfRead? startup = null, Func<Task<bool>>? verifySearch = null, Func<Task<FileStream?>>? searchSource = null)
	{
		if ((forceReload || path == null || _book.FindByPath(path) != _book.Active) &&
			!await CanLeaveIssueSessionAsync()) return false;
		if (EditingReview is { Opening:false } review)
		{
			review.Close();
			if (review.Mounted) return false;
		}
		await WaitForColorApplyAsync();
		if (!assemblyOutput)
		{
			await WaitForAssemblyOutputAsync();
		}
		if (_shutdownRequested || _closePromptActive)
		{
			return false;
		}
		if (BlockDraftNavigation()) return false;
		CancelPendingEmbeddedGesture();
		if (_overlayOn && (path == null || forceReload || !string.Equals(_doc?.FilePath, path, StringComparison.OrdinalIgnoreCase)))
		{
			await ExitOverlayAsync();
		}
		if (path != null && !forceReload)
		{
			TabSession tabSession = _book.FindByPath(path);
			if (tabSession != null)
			{
				if (verifySearch != null && (!await verifySearch() || _book.FindByPath(path) != tabSession || BlockDraftNavigation())) return false;
				Logger.Info($"[OPEN] pid={Environment.ProcessId} 已打开，切过去 → {path}");
				await ActivateSessionAsync(tabSession);
				if (_book.Active != tabSession) return false;
				SyncTabs();
				SyncDrawingToolbarState();
				RememberOpened(path);
				return true;
			}
		}
		if (path != null && DrawingRenameProtectsOpen(path))
		{
			TxtStatus.Text = UiText.L("文件正在重命名或恢复，请稍后再打开。");
			return false;
		}
		if (!forceReload && _book.IsFull)
		{
			TxtStatus.Text = UiText.LF($"最多同时打开 {20} 个文档，请先关闭部分页签");
			return false;
		}
		_pendingOpenRequests++;
		TabSession? openingSession = null;
		try
		{
			UpdatePdfLoadingNotice();
			Stopwatch sw = Stopwatch.StartNew();
			if (startup != null)
			{
				await startup.Ready;
				// Activate can return before the first measure. Avoid building the
				// page and side panels in a zero-size layout, then fitting a second
				// time. A hidden/minimized shell must still be able to open a file.
				if (!_shutdownRequested && (Scroller.ViewportWidth < 1 || Scroller.ViewportHeight < 1))
				{
					var measured = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
					void OnLayout(object? sender, object args)
					{
						if (_shutdownRequested || (Scroller.ViewportWidth >= 1 && Scroller.ViewportHeight >= 1))
							measured.TrySetResult(true);
					}
					Scroller.LayoutUpdated += OnLayout;
					try { await Task.WhenAny(measured.Task, Task.Delay(250)); }
					finally { Scroller.LayoutUpdated -= OnLayout; }
					if (!_shutdownRequested && !measured.Task.IsCompleted)
						RootGrid.UpdateLayout();
				}
				ReadingSpeedProbe.Mark("layout");
			}
			await _gate.WaitAsync();
			PdfDocument pdfDocument;
			try
			{
				if (_shutdownRequested || _closePromptActive || (path != null && DrawingRenameProtectsOpen(path)))
				{
					return false;
				}
				if (path != null && !forceReload && _book.FindByPath(path) != null)
				{
					return verifySearch == null;
				}
				if (!forceReload && _book.IsFull)
				{
					TxtStatus.Text = UiText.LF($"最多同时打开 {20} 个文档，请先关闭部分页签");
					return false;
				}
				if (verifySearch != null && (!await verifySearch() || _shutdownRequested || _closePromptActive || HasIssueDraft || _annotationDraftPrompt)) return false;
				ReaderOpen opened;
				if (verifySearch != null)
				{
					if (searchSource == null || path == null) return false;
					using var verified = await searchSource();
					if (verified == null) return false;
					opened = await Task.Run(() => ReaderOpen.Read(path, load, verified: verified));
				}
				else opened = startup?.Take(path) ?? await Task.Run(() => ReaderOpen.Read(path, load));
				pdfDocument = opened.Document;
				// The snapshot may outlive the request. Never publish a stale result.
				if (verifySearch != null)
				{
					bool valid = false;
					try { valid = await verifySearch(); }
					finally { if (!valid) pdfDocument.Dispose(); }
					if (!valid) return false;
				}
				// Reading may take seconds. A new reply can have been typed in
				// the other window in the meantime. Never prompt under the PDF gate.
				if (HasIssueDraft || _annotationDraftPrompt)
				{
					pdfDocument.Dispose();
					TxtStatus.Text = DraftText("请先处理刚输入的复审内容，再打开文件。", "Finish the new review draft before opening another file.");
					return false;
				}
				if (_shutdownRequested || _closePromptActive || (path != null && DrawingRenameProtectsOpen(path)))
				{
					pdfDocument.Dispose();
					if (!_shutdownRequested && !_closePromptActive)
						TxtStatus.Text = UiText.L("文件正在重命名或恢复，请稍后再打开。");
					return false;
				}
				sw.Stop();
				TabSession tabSession2 = openingSession = new TabSession
				{
					FilePath = path,
					DiskVersion = opened.DiskVersion,
					DisallowLocalSnapshots = !pdfDocument.AllowsEditRecovery,
					PageCount = pdfDocument.PageCount,
					ContinuousReading = (pdfDocument.PageCount > 1),
					UseHandCursor = opened.UseHandCursor,
					WaitingForFirstPage = true
				};
				foreach (KeyValuePair<int, List<AnnotSpec>> item in opened.Annotations)
				{
					tabSession2.AnnotsByPage[item.Key] = item.Value;
				}
				tabSession2.Doc = pdfDocument;
				tabSession2.MarkAnnotationsSaved(opened.Saved);
				TabSession tabSession3 = forceReload && path != null ? _book.FindByPath(path) : null;
				CapturePresentedTabView();
				CancelTabViewRestore();
				if (tabSession3 != null)
				{
					foreach (KeyValuePair<int, List<AnnotSpec>> item2 in tabSession3.AnnotsByPage)
					{
						if (item2.Value.Count > 0)
						{
							tabSession2.AnnotsByPage[item2.Key] = item2.Value;
						}
					}
					using (SuspendAnnotationEditing())
						await EndDocumentRecoveryAsync(tabSession3, keepCheckpoint: tabSession3.HasUnsavedAnnotations);
					_book.Close(tabSession3);
					_book.Add(tabSession2);
					_thumbGen++;
					_warmGen++;
					tabSession3.Doc?.Dispose();
					Logger.Info("[OPEN] forceReload 替换同路径会话 → " + path);
				}
				else
				{
					_ = _book.Active;
					_book.Add(tabSession2);
				}
				TrackDocumentRecovery(tabSession2);
			}
			finally
			{
				_gate.Release();
			}
			ReadingSpeedProbe.Mark("session");
			_viewSession = _book.Active;
			_page = 0;
			_textSnap = null;
			_textSnapKey = (null, -1, -1);
			SetCursorMode(_s.UseHandCursor ? CursorMode.Hand : CursorMode.Select);
			SetFacingPages(value: false, refresh: false);
			SetContinuousReading(_s.ContinuousReading, refresh: false);
			_anchorPending = false;
			Title = UiProductCaption + " — " + _s.DisplayName;
			TxtTitle.Text = Title;
			TxtStatus.Text = UiText.LF($"打开 {sw.Elapsed.TotalMilliseconds:F0} ms · 共 {pdfDocument.PageCount} 页");
			if (path != null)
				RememberOpened(path);
			if (!forceReload)
			{
				SelectPanelTab(0);
			}
			ReadingSpeedProbe.Mark("fit");
			Fit(wholePage: true, force: true);
			ReadingSpeedProbe.Mark("fitted");
			HideStartPage();
			SyncTabs();
			RefreshThumbList();
			LoadBookmarksForDoc();
			RefreshAnnoPanelList();
			RefreshSignaturePanel();
			SyncDrawingToolbarState();
			return true;
		}
		catch (Exception ex)
		{
			operation?.Fail(ex.HResult);
			if (openingSession != null)
				openingSession.WaitingForFirstPage = false;
			TxtStatus.Text = fromRecent && ex is (FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
				? UiText.LF($"文件不存在或当前无法访问：{path}。最近记录已保留。")
				: UiText.L("打开失败：") + ex.Message;
			_reportTabOpenFailure?.Invoke(ex);
			Logger.Warn($"[OPEN] {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
			return false;
		}
		finally
		{
			_pendingOpenRequests--;
			UpdatePdfLoadingNotice();
			if (_doc == null && !_shutdownRequested)
			{
				ShowStartPage();
			}
		}
	}

	internal void CloseCurrentFile()
	{
		if (_doc == null && _book.Count == 0)
		{
			TxtStatus.Text = UiText.L("没有已打开的文件");
		}
		else
		{
			_ = ObserveReaderWorkAsync(CloseCurrentFileAsync(), "TAB-CLOSE");
		}
	}

	internal async Task CloseCurrentFileAsync(bool force = false)
	{
		TabSession active = _book.Active;
		if (active != null)
		{
			await CloseSessionAsync(active, activateAfter: true, force);
		}
	}

	private readonly Dictionary<TabSession, TaskCompletionSource> _closingTabs = new();

	internal async Task CloseSessionAsync(TabSession session, bool activateAfter, bool force = false)
	{
		if (_closingTabs.TryGetValue(session, out var closing))
		{
			await closing.Task;
			return;
		}
		if (_shutdownRequested || _closePromptActive || !_book.Sessions.Contains(session))
		{
			return;
		}

		var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_closingTabs.Add(session, completed);
		try
		{
			await CloseSessionCoreAsync(session, force);
		}
		finally
		{
			_closingTabs.Remove(session);
			completed.SetResult();
		}
	}

	private async Task CloseSessionCoreAsync(TabSession s, bool force)
	{
		await WaitForColorApplyAsync();
		if (s == _book.Active)
		{
			if (!await CanLeaveIssueSessionAsync()) return;
			CancelPendingEmbeddedGesture();
			if (!force && (!CommitBookmarkRename() ||
				(_contentTextEditor != null && !await CompleteContentTextAsync())))
			{
				return;
			}
		}
		if (!force && s.HasUnsavedChanges)
		{
			bool untitled = s.RequiresSaveAs;
			var dialog = new ContentDialog
			{
				Title = UiText.L("关闭文件") + " · " + s.DisplayName,
				Content = untitled ? UiText.L("此 PDF 尚未保存。是否保存后关闭？")
					: (s.FilePath ?? s.DisplayName) + Environment.NewLine +
						FlatText("是否保存修改后关闭？放弃将丢失未保存的修改。",
							"Save changes before closing? Discarding will lose unsaved changes."),
				PrimaryButtonText = UiText.L("保存并关闭"),
				SecondaryButtonText = UiText.L("放弃并关闭"),
				CloseButtonText = UiText.L("取消"),
				DefaultButton = ContentDialogButton.Close
			};
			ContentDialogResult choice = await DialogHost.ShowAsync(dialog, RootGrid);
			if (choice == ContentDialogResult.None || _shutdownRequested) return;
			if (choice == ContentDialogResult.Primary &&
				(!await SaveDocumentIfDirtyAsync(s) || s.HasUnsavedChanges))
			{
				return;
			}
		}
		if (!_book.Sessions.Contains(s) || (s == _book.Active && (HasIssueDraft || _annotationDraftPrompt)))
		{
			return;
		}
		EditingReview?.Close(true);
		if (_embeddedImageTarget?.Session == s)
		{
			ClearEmbeddedImageContext();
		}
		bool wasActive = _book.Active == s;
		if (_signaturePanelDocument == s.Doc)
		{
			CancelSignatureVerification();
		}
		if (wasActive)
		{
			ExitContentEditing();
			CancelTabViewRestore();
			_viewSession = null;
			InvalidateLayerForDocSwitch();
		}
		_snapshotTileComposites.Clear();
		int activation = _tabActivationGeneration;
		// Remove the tab before waiting on disk so it cannot be activated or edited during cleanup.
		TabSession? next = _book.Close(s);
		// The detached tab cannot be reactivated. Drop window-owned UI data now,
		// but keep the recovery writer's model and native documents alive until drained.
		ReleaseClosedAnnotationRows(s);
		if (_book.Count == 0)
		{
			_vectorRefreshTimer?.Stop();
			ReleaseSnapshotBitmaps();
		}
		if (_annotationSelectionSession == s)
		{
			_annotationSelectionSession = null;
			_annotationSelectedIds.Clear();
			_annotationListCrossPageSelection = false;
		}
		SyncTabs();
		await ObserveReaderWorkAsync(EndDocumentRecoveryAsync(s), "TAB-RECOVERY-CLEANUP");
		await _gate.WaitAsync();
		try
		{
			if (s.Doc != null && _stagedEdits.Remove(s.Doc, out StagedEdit value))
			{
				value.Document.Dispose();
			}
			s.Doc?.Dispose();
			s.Doc = null;
			if (_book.Count == 0)
				ReleaseSnapshotDocumentsUnderGate();
		}
		finally
		{
			_gate.Release();
		}
		s.ReleaseClosedAnnotationState();
		PruneSharpRegionCache();
		if (_ownedBaseRaster is { Key.Document.IsDisposed: true })
		{
			ForgetBaseRaster();
		}
		if (wasActive && activation == _tabActivationGeneration && _book.Active == next && !_shutdownRequested)
		{
			await ActivateSessionAsync(next);
		}
		SyncTabs();
		Logger.Info($"[CLOSE] pid={Environment.ProcessId} 关闭页签「{s.DisplayName}」剩余={_book.Count}");
		if (_book.Count == 0)
		{
			ResetCanvasForNoDocument();
			ShowStartPage();
			TxtStatus.Text = UiText.L("已关闭全部文件");
			ScheduleIdleHeapTrim();
		}
	}

	// Vector previews open their own native documents. They are window caches,
	// not part of a tab's PDF or the cross-document clipboard.
	private void ReleaseSnapshotDocumentsUnderGate()
	{
		foreach (var vector in _vectorDocuments)
			vector.Document.Dispose();
		_vectorDocuments.Clear();
		// A pending tile may have finished during recovery or gate acquisition.
		ReleaseSnapshotBitmaps();
	}

	private void ReleaseSnapshotBitmaps()
	{
		_snapshotTiles.Clear();
		_snapshotTileComposites.Clear();
		_vectorSnapshotCache.Clear();
		_snapshotRasterCache.Clear();
	}

	private void ResetCanvasForNoDocument()
	{
		CancelTabViewRestore();
		_viewSession = null;
		// Unlike the per-tab caches, these last-document keys belong to the window.
		_fitDiagLogged = null;
		_thumbAnnotationDoc = null;
		_lastExternalAnnotationRequest = null;
		_textSnap = null;
		_textSnapKey = (null, -1, -1);
		_contentSnap = null;
		_contentSnapKey = (null, -1, -1);
		_vectorRefreshTimer?.Stop();
		_tileCache.Clear();
		ReleaseDocumentBackdrop();
		UpdatePdfLoadingNotice();
		ClearEmbeddedImageContext();
		_anchorPending = false;
		CancelImageLeader();
		_selSpec = null;
		Title = UiProductCaption;
		TxtTitle.Text = Title;
		PageImage.Source = null;
		ForgetBaseRaster();
		TileLayer.Children.Clear();
		CancelGeomDrag();
		ClearAnnotationVisualLayer();
		SelectionLayer.Children.Clear();
		RefreshThumbList();
		LoadBookmarksForDoc();
		RefreshAnnoPanelList();
		RefreshPropPanel();
		StPage.Text = "";
		StSearch.Text = "";
		ClearPageStatus();
		StPos.Text = "";
		RefreshSignaturePanel();
		ClearLayerPanel();
		TxtPage.Text = "/ —";
		PageJumpBox.Text = "";
		BtnNext.IsEnabled = false;
		BtnPrev.IsEnabled = false;
		PageJumpBox.IsEnabled = false;
		RefreshCurrentPageLabel(null);
		SyncDrawingToolbarState();
		RefreshDocumentRotationUi();
		SyncViewToolbar();
		QueueCadGridRefresh();
	}
}
