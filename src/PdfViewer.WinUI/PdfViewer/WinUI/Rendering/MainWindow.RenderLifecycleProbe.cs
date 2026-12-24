using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void VerifyAnnotationSwatches()
	{
		var row = new AnnoRow { SwatchColor = 0x90123456 };
		RegionCheck(!row.HasMaterializedSwatch, "unbound annotation rows have no XAML brush");
		var cell = (Microsoft.UI.Xaml.Controls.Grid)AnnotationNameCell(row);
		var swatch = cell.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Single();
		var first = swatch.Fill;
		RegionCheck(row.HasMaterializedSwatch && first is Microsoft.UI.Xaml.Media.SolidColorBrush brush &&
			brush.Color.Equals(ToColor(0x90123456)), "the bound name cell preserves ARGB");
		row.SwatchColor = 0x90123456;
		row.Refresh();
		RegionCheck(ReferenceEquals(first, swatch.Fill) && ReferenceEquals(first, row.Swatch), "refresh with unchanged color reuses the brush");
		row.SwatchColor = 0xff987654;
		RegionCheck(!row.HasMaterializedSwatch, "a color edit invalidates the cached brush");
		row.Refresh();
		RegionCheck(swatch.Fill is Microsoft.UI.Xaml.Media.SolidColorBrush changed && changed.Color.Equals(ToColor(0xff987654)),
			"the bound name cell displays the edited color");
	}

	private async Task RunRenderLifecycleProbeAsync(string directory)
	{
		try
		{
			RegionCheck(PageSizePresets.RecognizePoints(594 * 72 / 25.4, 841 * 72 / 25.4) == "A1", "ISO paper presets initialize before status refresh");
			string[] drawings = Directory.GetFiles(directory, "*.pdf").OrderBy(path => path, StringComparer.Ordinal).ToArray();
			RegionCheck(drawings.Length == 4, "four engineering drawing fixtures");
			// Startup must populate the visible sidebar without a panel toggle,
			// selection change or explicit render call from this probe.
			await RegionWaitAsync(() => _doc != null && !_s.WaitingForFirstPage && _thumbs is { Count: > 0 } &&
				_thumbs[0].DisplayImage != null, "first thumbnail appears automatically");
			await RegionWaitAsync(VisibleThumbnailsComplete, "visible thumbnails replace previews after opening");
			var openingRange = VisibleThumbnails();
			int openingThumbnailCount = openingRange.Last - openingRange.First + 1;
			int checkedThumbnails = await VerifyThumbnailRefreshAsync(directory);
			await VerifyPdfLoadingFeedbackAsync(drawings[1], Path.Combine(directory, "missing-from-recent.pdf"));
			await VerifyComparisonLoadingFeedbackAsync(drawings[2], drawings[3]);
			await OpenForwardedFilesAsync([.. drawings, Path.Combine(directory, "missing.pdf")]);
			RegionCheck(_book.Sessions.Select(session => session.FilePath).SequenceEqual(drawings),
				"forwarded files finish in request order");
			RegionCheck(TxtStatus.Text == UiText.LF($"已打开 {drawings.Length} 个文件 · {1} 个未能打开（不存在或已达 {20} 个上限）"),
				"forwarded results count finished opens and a missing file");

			TabSession first = _book.FindByPath(drawings[0])!;
			TabSession second = _book.FindByPath(drawings[1])!;
			RegionCheck(_book.Count == drawings.Length && first != null && second != null, "distinct tabs");
			VerifyAnnotationSwatches();
			int switches = 0;
			for (int iteration = 0; iteration < 4; iteration++)
			{
				await ActivateSessionAsync(first);
				RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "obtain serial gate for queued test");
				try
				{
					SetZoom(0.73 + iteration * 0.09);
					ScheduleRender(0);
					Task queued = _pageRenderTask;
					var queuedToken = PageRenderToken;
					RegionCheck(!queued.IsCompleted, "render queued behind the native gate");

					await ActivateSessionAsync(second);
					RegionCheck(_book.Active == second && _viewSession == second, "switch active and visible tab");
					RegionCheck(queuedToken.IsCancellationRequested, "switch cancels the old token");
					await queued.WaitAsync(TimeSpan.FromSeconds(4));
					RegionCheck(queued.IsCompletedSuccessfully, "old render drains while the gate is still held");
					switches++;
				}
				finally
				{
					_gate.Release();
				}
			}
			await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(25));
			RegionCheck(PageImage.Source != null && _ownedBaseRaster?.Key.Document == second.Doc, "new tab receives its own bitmap");

			bool wasCollapsed = _annotationPaneCollapsed;
			SetAnnotationPaneCollapsed(false);
			SetAnnotationPaneCollapsed(true);
			if (!wasCollapsed) SetAnnotationPaneCollapsed(false);
			RegionCheck(_annotationPaneViewport?.Session == second, "collapsed list remembers the visible tab");
			TabSession inactive = _book.FindByPath(drawings[2])!;
			PdfDocument inactiveDocument = inactive.Doc!;
			byte[] previewSource = await File.ReadAllBytesAsync(drawings[0]);
			PdfDocument previewDocument;
			await _gate.WaitAsync();
			try { previewDocument = CachedVectorDocument(previewSource); }
			finally { _gate.Release(); }
			RegionCheck(_recoverable.TryGetValue(inactive, out var recovery), "inactive drawing has recovery tracking");
			var releaseCheckpoint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			recovery!.Write = releaseCheckpoint.Task;
			Task closingInactive = CloseSessionAsync(inactive, activateAfter: true);
			Task repeatedClose = CloseSessionAsync(inactive, activateAfter: true);
			try
			{
				RegionCheck(!closingInactive.IsCompleted && !repeatedClose.IsCompleted, "a repeated close joins the pending cleanup");
				RegionCheck(!_book.Sessions.Contains(inactive), "closing tab detaches before its recovery flush finishes");
				int generationBeforeStaleClick = _tabActivationGeneration;
				await ActivateSessionAsync(inactive);
				RegionCheck(_book.Active == second && _viewSession == second && _tabActivationGeneration == generationBeforeStaleClick,
					"detached tab cannot steal focus or supersede a real tab activation");
				RegionCheck(!inactiveDocument.IsDisposed, "recovery writer retains the document until flushed");
			}
			finally
			{
				releaseCheckpoint.SetResult();
			}
			await Task.WhenAll(closingInactive, repeatedClose).WaitAsync(TimeSpan.FromSeconds(12));
			RegionCheck(inactiveDocument.IsDisposed && _book.Active == second && _viewSession == second, "close inactive tab without moving focus");
			RegionCheck(!previewDocument.IsDisposed && _annotationPaneViewport?.Session == second,
				"closing an inactive tab preserves shared previews and the active list position");

			await ActivateSessionAsync(first);
			// Activation itself queues a draw. Drain it first so its completion
			// cannot be mistaken for the start of the close-under-load request.
			await RegionWaitAsync(() => _viewSession == first && !_anchorPending && !_pendingRender &&
				_zoomDebounceFirstMs == 0 && _pageRenderTask.IsCompleted && _sharpRenderTask.IsCompleted,
				"reactivated tab settles before measuring close during drawing");
			SetZoom(1.2);
			long sharpCalls = _sharpRegionCalls;
			ScheduleRender(0);
			Task busy = _pageRenderTask;
			var busyToken = PageRenderToken;
			DateTime deadline = DateTime.UtcNow.AddSeconds(15);
			// A timer can fire after the whole draw has already completed. Give
			// the UI queue a turn, then check the worker's actual start counter.
			while (System.Threading.Interlocked.Read(ref _sharpRegionCalls) == sharpCalls &&
				!busy.IsCompleted && DateTime.UtcNow < deadline)
				await Task.Yield();
			RegionCheck(_sharpRegionCalls > sharpCalls, "real native draw started");
			RegionCheck(!busy.IsCompleted && !_sharpRenderTask.IsCompleted && _gate.CurrentCount == 0,
				$"close overlaps an in-flight drawing request (page={busy.Status}, sharp={_sharpRenderTask.Status}, gate={_gate.CurrentCount})");
			PdfDocument firstDocument = first.Doc!;
			await CloseCurrentFileAsync().WaitAsync(TimeSpan.FromSeconds(25));
			await busy.WaitAsync(TimeSpan.FromSeconds(12));
			RegionCheck(busyToken.IsCancellationRequested && busy.IsCompletedSuccessfully && firstDocument.IsDisposed, "active close cancels, drains and disposes");
			TabSession surviving = _book.Active!;
			await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(25));
			RegionCheck(surviving != null && _viewSession == surviving && PageImage.Source != null && _ownedBaseRaster?.Key.Document == surviving.Doc, "closing the active document shows the surviving tab's bitmap");
			RegionCheck(_sharpPresentedKey?.Document != firstDocument, "closed document cannot present a sharp layer");

			PdfDocument[] remaining = _book.Sessions.Select(session => session.Doc!).ToArray();
			var preview = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(2, 2);
			SeedBackdrop(preview, new byte[16]);
			_snapshotTiles["probe"] = (previewSource, preview);
			_vectorSnapshotCache["probe"] = (previewSource, 2, 2, preview);
			_snapshotRasterCache[(new byte[16], 2, 2)] = (preview, ++_snapshotRasterUse);
			RegionCheck(_recoverable.TryGetValue(surviving, out var activeRecovery), "active tab has recovery tracking");
			await activeRecovery!.Write;
			var flush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			activeRecovery.Write = flush.Task;
			Task closingAll;
			try
			{
				await _gate.WaitAsync();
				try
				{
					SetZoom(1.63);
					ScheduleRender(0);
					var obsolete = PageRenderToken;
					RegionCheck(_pendingRender && !obsolete.IsCancellationRequested, "the last tab has a queued zoom");
					closingAll = CloseAllAsync();
					await RegionWaitAsync(() => obsolete.IsCancellationRequested,
						"confirmed batch close cancels the queued zoom before background tabs drain");
				}
				finally { _gate.Release(); }
				await RegionWaitAsync(() => _book.Count == 0, "last tab detaches during the pending recovery flush");
				RegionCheck(!closingAll.IsCompleted && surviving.Doc is { IsDisposed: false } && !previewDocument.IsDisposed,
					"recovery still owns its document until the write finishes");
				RegionCheck(PageImage.Source == null && _ownedBaseRaster == null && _annotationVisualScene == null &&
					_snapshotRasterCache.Count == 0 && _snapshotTiles.Count == 0 && _snapshotTileComposites.Count == 0 &&
					_vectorSnapshotCache.Count == 0 && _annotationRowSession != surviving && _annotationPaneViewport == null &&
					_annotationRows.Count == 0 && _allAnnotationRows.Count == 0 && _annotationRowExternalItems is not { Count: > 0 },
					"bitmap caches and annotation rows released before waiting for recovery");
			}
			finally { flush.SetResult(); }
			await closingAll.WaitAsync(TimeSpan.FromSeconds(25));
			await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(15));
			RegionCheck(_book.Count == 0 && remaining.All(doc => doc.IsDisposed), "all document handles released");
			RegionCheck(previewDocument.IsDisposed && _vectorDocuments.Count == 0 && _snapshotTiles.Count == 0 &&
				_vectorSnapshotCache.Count == 0 && _backdropSrc == null && _backdropBuf == null && _lastMulSource == null &&
				_mulBdPixels == null && _mulBdBmp == null, "previews and image surfaces released before window shutdown");
			RegionCheck(_doc == null && _viewSession == null && !_pendingRender && PageImage.Source == null && SharpPageLayer.Children.Count == 0 && _tileRasterReservations.Count == 0, "empty canvas and no pending render reservations");
			RegionCheck(PdfLoadingNotice.Visibility == Visibility.Collapsed && !PdfLoadingRing.IsActive,
				"closing tabs removes the loading notice");
			await ShutdownDocumentsAsync().WaitAsync(TimeSpan.FromSeconds(20));
			RegionCheck(_gate.CurrentCount == 1, "native serial gate released after shutdown");

			File.WriteAllText(Path.Combine(directory, "render-lifecycle.json"), JsonSerializer.Serialize(new
			{
				Passed = true,
				Drawings = drawings.Select(Path.GetFileName).ToArray(),
				OpeningThumbnails = openingThumbnailCount,
				CheckedThumbnails = checkedThumbnails,
				DuplicateThumbnailRefreshCoalesced = true,
				CancelledQueuedSwitches = switches,
				ForwardedOpenCountsAndOrder = true,
				OpenFeedbackVisibleWhileWaiting = true,
				OpenFeedbackClearsOnFirstPageAndFailure = true,
				OpenFeedbackClearsOnFirstComparison = true,
				CancelledObsoleteBatchRender = true,
				DeferredAnnotationSwatches = true,
				ClosedAnnotationViewportReleased = true,
				RetiredVisualsReleasedBeforeRecovery = true,
				DuplicateCloseAwaitsRecoveryFlush = true,
				InactiveClose = true,
				ActiveCloseDuringNativeDraw = true,
				AllDocumentsDisposed = true,
				ClosedSnapshotDocuments = true,
				ReleasedPageBackdrops = true,
				StaleRasterRejected = true,
				GateReleased = true
			}));
			Environment.Exit(0);
		}
		catch (Exception exception)
		{
			File.WriteAllText(Path.Combine(directory, "render-lifecycle.json"), JsonSerializer.Serialize(new { Passed = false, Error = exception.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task<int> VerifyThumbnailRefreshAsync(string directory)
	{
		// Exercise both the first viewport and recycled rows, without reading
		// an unbounded number of pages on arbitrary engineering fixtures.
		int count = Math.Min(6, _thumbs.Count);
		await CaptureDialogAsync(ThumbList, Path.Combine(directory, "sidebar.png"));
		for (int page = 0; page < count; page++)
		{
			ThumbList.ScrollIntoView(_thumbs[page], Microsoft.UI.Xaml.Controls.ScrollIntoViewAlignment.Leading);
			ThumbList.UpdateLayout();
			await WaitForZoomProbeAsync(() => InView(page) && VisibleThumbnailsComplete(),
				"scrolled thumbnails populate and bind", 25);
		}
		await CaptureDialogAsync(ThumbList, Path.Combine(directory, "sidebar-last.png"));
		ThumbList.ScrollIntoView(_thumbs[0], Microsoft.UI.Xaml.Controls.ScrollIntoViewAlignment.Leading);
		ThumbList.UpdateLayout();
		await WaitForZoomProbeAsync(() => InView(0) && VisibleThumbnailsComplete() && !BackgroundRasterDeferred,
			"first thumbnail is ready after scrolling back", 25);

		// Stall the native worker. Duplicate notifications for the same
		// viewport must not keep invalidating it before it can publish.
		RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "hold gate for thumbnail scheduling");
		try
		{
			_thumbContentVersion++;
			_thumbGen++;
			_thumbs[0].Image = null;
			RenderVisibleThumbnails();
			int generation = _thumbGen;
			for (int i = 0; i < 4; ++i)
			{
				RenderVisibleThumbnails();
				QueueVisibleThumbRender();
			}
			RegionCheck(_activeThumbnailRequest?.Generation == generation && generation == _thumbGen,
				"duplicate notifications preserve the active thumbnail request");
		}
		finally { _gate.Release(); }
		await WaitForZoomProbeAsync(VisibleThumbnailsComplete, "blank rows repaint without user input", 25);
		await CaptureDialogAsync(ThumbList, Path.Combine(directory, "sidebar-retry.png"));
		return count;

		bool InView(int index)
		{
			var view = VisibleThumbnails();
			return index >= view.First && index <= view.Last;
		}
	}

	private bool VisibleThumbnailsComplete()
	{
		var range = VisibleThumbnails();
		if (_thumbs == null || range.First < 0 || range.Last < range.First || range.Last >= _thumbs.Count ||
			_sidePanelCollapsed || PanelPageHost.Visibility != Visibility.Visible)
			return false;
		for (int i = range.First; i <= range.Last; i++)
		{
			var item = _thumbs[i];
			if (item.RenderVersion != _thumbContentVersion || item.Image is not { PixelWidth: > 0, PixelHeight: > 0 } ||
				ThumbList.ContainerFromIndex(i) is not Microsoft.UI.Xaml.Controls.GridViewItem container ||
				FindDescendant<Microsoft.UI.Xaml.Controls.Image>(container) is not { ActualWidth: > 0, ActualHeight: > 0 } view ||
				!ReferenceEquals(item.Image, view.Source))
				return false;
		}
		return true;
	}

	private async Task VerifyPdfLoadingFeedbackAsync(string path, string missing)
	{
		await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(25));
		RegionCheck(PdfLoadingNotice.Visibility == Visibility.Collapsed, "initial startup render finished");
		foreach (bool valid in new[] { true, false })
		{
			RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "hold the gate before opening");
			Task<bool> opening;
			try
			{
				opening = valid ? OpenPdfAsync(path) : OpenRecentFileAsync(missing);
				await RegionWaitAsync(() => !opening.IsCompleted && PdfLoadingNotice.Visibility == Visibility.Visible &&
					PdfLoadingRing.IsActive && PdfLoadingNotice.ActualHeight > 0, "opening shows a visible loading notice");
				RegionCheck(PdfLoadingText.Text == UiText.L("正在加载 PDF…") && !PdfLoadingNotice.IsHitTestVisible,
					"the document loading notice is localized and leaves input available");
			}
			finally
			{
				_gate.Release();
			}

			RegionCheck(await opening.WaitAsync(TimeSpan.FromSeconds(25)) == valid, "opening reports correct success or failure");
			await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(25));
			RegionCheck(PdfLoadingNotice.Visibility == Visibility.Collapsed && !PdfLoadingRing.IsActive &&
				_viewSession is { WaitingForFirstPage: false }, "loading notice clears after initial page or open failure");
			if (valid)
				RegionCheck(_viewSession?.FilePath == path && PageImage.Source != null, "the opened PDF has a visible first page");
			else
				RegionCheck(TxtStatus.Text == UiText.LF($"文件不存在或当前无法访问：{missing}。最近记录已保留。"),
					"opening an unavailable recent file retains its actionable message");
		}
	}

	private async Task VerifyComparisonLoadingFeedbackAsync(string baseline, string comparison)
	{
		RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "hold open while preparing the comparison baseline");
		Task<bool> opening;
		try
		{
			opening = OpenPdfAsync(baseline);
			await RegionWaitAsync(() => !opening.IsCompleted && PdfLoadingNotice.Visibility == Visibility.Visible &&
				PdfLoadingRing.IsActive, "opening an external comparison baseline shows the loading notice");
		}
		finally
		{
			_gate.Release();
		}
		RegionCheck(await opening.WaitAsync(TimeSpan.FromSeconds(25)), "new comparison baseline opens");
		// The comparison can replace the ordinary first frame when the user starts it from an external baseline.
		CancelPageRenderWork();
		TabSession session = _s;
		RegionCheck(session.WaitingForFirstPage && PdfLoadingRing.IsActive, "baseline still awaits a first frame on entering comparison");
		_ovlKeepPixels = true;
		try
		{
			await EnterOverlayAsync(comparison).WaitAsync(TimeSpan.FromSeconds(25));
			RegionCheck(_overlayOn && _overlaySession == session, "comparison starts on the new external baseline");
			RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "hold rendering until the comparison is the first eligible view");
			try
			{
				// Recreate the pending first-view state after any incidental ordinary rendering during source loading.
				_ovlLastPixels = null;
				session.WaitingForFirstPage = true;
				UpdatePdfLoadingNotice();
				RequestRender("CompareFirstViewProbe");
				await RegionWaitAsync(() => PdfLoadingRing.IsActive && _ovlLastPixels == null,
					"comparison still shows loading while the render is queued");
			}
			finally
			{
				_gate.Release();
			}
			await RegionWaitAsync(() => _overlayOn && _overlaySession == session && _ovlLastPixels is { Length: > 0 } &&
				PageImage.Source != null, "comparison publishes real pixels as the baseline's first view");
			RegionCheck(!session.WaitingForFirstPage && PdfLoadingNotice.Visibility == Visibility.Collapsed &&
				!PdfLoadingRing.IsActive, "the first rendered comparison clears the loading notice");
		}
		finally
		{
			_ovlKeepPixels = false;
			await ExitOverlayAsync().WaitAsync(TimeSpan.FromSeconds(25));
			await CloseSessionAsync(session, activateAfter: true).WaitAsync(TimeSpan.FromSeconds(25));
		}
	}
}
