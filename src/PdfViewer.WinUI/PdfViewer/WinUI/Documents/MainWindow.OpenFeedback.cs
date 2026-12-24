using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private DispatcherQueueTimer? _pdfLoadingDelay;

	private bool IsPdfLoading =>
		!_shutdownRequested && (_pendingOpenRequests > 0 || _viewSession is { WaitingForFirstPage: true });

	private void UpdatePdfLoadingNotice()
	{
		if (!IsPdfLoading)
		{
			_pdfLoadingDelay?.Stop();
			PdfLoadingRing.IsActive = false;
			PdfLoadingNotice.Visibility = Visibility.Collapsed;
			return;
		}

		if (PdfLoadingNotice.Visibility == Visibility.Visible || _pdfLoadingDelay?.IsRunning == true)
			return;

		if (_pdfLoadingDelay == null)
		{
			_pdfLoadingDelay = DispatcherQueue.CreateTimer();
			_pdfLoadingDelay.Interval = TimeSpan.FromMilliseconds(200);
			_pdfLoadingDelay.IsRepeating = false;
			_pdfLoadingDelay.Tick += (_, _) =>
			{
				if (!IsPdfLoading)
					return;

				PdfLoadingNotice.Visibility = Visibility.Visible;
				PdfLoadingRing.IsActive = true;
				if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
				{
					FrameworkElementAutomationPeer.CreatePeerForElement(PdfLoadingText)?
						.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
				}
			};
		}
		_pdfLoadingDelay.Start();
	}

	// Only postpone speculative full-page previews. A visible neighbour or
	// active wheel input must always win over the sidebar.
	private bool OpeningThumbnailsPending()
	{
		if (_continuousWheelInProgress || Environment.TickCount64 >= _s.OpeningThumbnailUntil ||
			_sidePanelCollapsed || PanelPageHost.Visibility != Visibility.Visible || _thumbs == null ||
			_thumbSourceDoc != _doc || !_autoFit || !_autoFitWholePage || _page != 0 ||
			!SharpPageHasCurrentCoverage(VisiblePageRectangle()))
			return false;
		var visible = VisibleThumbnails();
		for (int i = Math.Max(0, visible.First); i <= visible.Last && i < _thumbs.Count; i++)
			if (_thumbs[i].DisplayImage == null)
				return true;
		return false;
	}

	// Show the fitted page while the native thumbnail is still queued. This
	// transient image never participates in edit, cache or save decisions.
	private async Task PreviewOpeningThumbnailAsync(PdfDocument document, int page)
	{
		if (Environment.TickCount64 >= _s.OpeningThumbnailUntil || _thumbSourceDoc != document ||
			_thumbs == null || page < 0 || page >= _thumbs.Count)
			return;
		var item = _thumbs[page];
		var session = _s;
		int content = document.ContentVersion;
		long revision = session.AnnotationPreviewRevision;
		bool showAnnotations = _annotationsVisible;
		bool Current() => showAnnotations == _annotationsVisible && !_shutdownRequested && !document.IsDisposed && _s == session && _doc == document &&
			document.ContentVersion == content && session.AnnotationPreviewRevision == revision &&
			_thumbs != null && page < _thumbs.Count && _thumbs[page] == item &&
			item.DisplayImage == null && !_sidePanelCollapsed && PanelPageHost.Visibility == Visibility.Visible;
		bool Fitted() => _page == page && _autoFit && _autoFitWholePage && !_anchorPending &&
			_rotation == 0 && !_facingPages && !_overlayOn && _selSpec == null && _textSel.Count == 0 &&
			ContentHost.ActualWidth > 0 && ContentHost.ActualHeight > 0 &&
			ContentHost.ActualWidth <= Scroller.ViewportWidth + 1 && ContentHost.ActualHeight <= Scroller.ViewportHeight + 1 &&
			SharpPageHasCurrentCoverage(VisiblePageRectangle());

		if (item.PreviewPending || !Current() || !Fitted() || _thumbRenderW <= 0 || item.DisplayWidth <= 0 || item.DisplayHeight <= 0)
			return;
		double scale = Math.Min(_thumbRenderW / item.DisplayWidth, 1024 / item.DisplayHeight);
		int width = Math.Max(1, (int)Math.Round(item.DisplayWidth * scale));
		int height = Math.Max(1, (int)Math.Round(item.DisplayHeight * scale));
		item.PreviewPending = true;
		try
		{
			var frame = new RenderTargetBitmap();
			await frame.RenderAsync(ContentHost, width, height);
			// Window layout can change the fit zoom immediately after the first
			// frame. The captured page is still valid if its content is unchanged.
			if (Current() && _page == page && _rotation == 0 && !_facingPages && !_overlayOn &&
				frame.PixelWidth > 0 && frame.PixelHeight > 0)
				item.Preview = frame;
		}
		finally { item.PreviewPending = false; }
	}

	private void FinishInitialPdfView(PdfDocument document)
	{
		if (_viewSession is { WaitingForFirstPage: true } session && session.Doc == document)
		{
			session.WaitingForFirstPage = false;
			UpdatePdfLoadingNotice();
			session.OpeningThumbnailUntil = Environment.TickCount64 + 1800;
			QueueVisibleThumbRender();
			// Text and embedded-object discovery can each parse the source page.
			// Give the first frame priority. Explicit tool requests stay eager.
			int page = _page, version = document.ContentVersion;
			DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
			{
				if (_shutdownRequested || _viewSession != session || _doc != document || document.IsDisposed)
					return;
				if (_page == page && document.ContentVersion == version)
					_ = ObserveReaderWorkAsync(PreviewOpeningThumbnailAsync(document, page), "OPEN-THUMBNAIL");
				RefreshAnnotationRows();
				if (_page != page || document.ContentVersion != version || CursorModeNow != CursorMode.Select)
					return;
				_ = ObserveReaderWorkAsync(WarmSelectionAsync(), "FIRST-PAGE-SELECTION");

				async Task WarmSelectionAsync()
				{
					bool Current() => !_shutdownRequested && _viewSession == session && _doc == document &&
						!document.IsDisposed && _page == page && document.ContentVersion == version &&
						CursorModeNow == CursorMode.Select;
					// Only speculative discovery yields. Clicks and tool requests bypass
					// this wait and populate the same caches on demand.
					while (Current() && BackgroundRasterDeferred) await Task.Delay(40);
					if (!Current()) return;
					await EnsureTextSnapshotAsync(background: true);
					while (Current() && BackgroundRasterDeferred) await Task.Delay(40);
					if (Current()) await EnsureEmbeddedImageIndexAsync();
				}
			});
		}
	}
}
