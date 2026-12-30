// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private double _lastSharpBatchMs;
	private int _fittedWarmCompleted;
	private string? _fittedWarmStage;
	private CancellationTokenSource? _fittedWarmCancel;
	private Task _fittedWarmTask = Task.CompletedTask;

	// One adjacent stop only, for slow, fully fitted pages. Never evict the
	// current frame, create a second native document, or paint ahead on screen.
	private void QueueFittedZoomWarmup(SharpPageKey source)
	{
		_fittedWarmStage = "eligibility";
		if (_facingPages || EditingReview != null || source.Zoom >= 1 ||
			ContentHost.Width > Scroller.ViewportWidth || ContentHost.Height > Scroller.ViewportHeight ||
			!SharpPageHasCurrentCoverage(new Rect(0, 0, ContentHost.Width, ContentHost.Height))) return;
		_fittedWarmCancel?.Cancel();
		var cancel = _fittedWarmCancel = new CancellationTokenSource();
		_fittedWarmTask = ObserveReaderWorkAsync(WarmAsync(), "FIT-ZOOM-WARM", cancel.Token);

		async Task WarmAsync()
		{
			bool Current() => !cancel.IsCancellationRequested &&
				!_facingPages && EditingReview == null && !_anchorPending && !ReadingViewportResizePending &&
				CurrentSharpPageKey() == source && _sharpPresentedKey == source;
			try
			{
				_fittedWarmStage = "idle";
				await Task.Delay(750, cancel.Token);
				if (!Current()) return;
				_fittedWarmStage = "sizing";
				var key = source with { Zoom = ZoomStops.Next(source.Zoom, 1) };
				var (pw, ph) = key.Document.GetPageSize(key.Page);
				var (width, height) = ContentSize(pw, ph, key.Zoom);
				double w = Math.Ceiling(width * key.Scale), h = Math.Ceiling(height * key.Scale);
				if (!(w > 0 && h > 0 && w <= 2048 && h <= 2048 && w * h <= 2_000_000)) return;
				// A fitted prediction draws the whole next page. If the viewport can
				// omit an entire edge cell, its native clip (and hence antialiasing)
				// can differ. Leave that zoom to the exact visible-cell request.
				if (!CanWarmFullGrid(w, Scroller.ViewportWidth * key.Scale) ||
					!CanWarmFullGrid(h, Scroller.ViewportHeight * key.Scale))
				{
					_fittedWarmStage = "partial-grid";
					return;
				}
				bool Fits() => w * h * 4 <= _sharpRegionCache.BudgetBytes - _sharpRegionCache.Bytes;
				if (!Fits()) return;
				var cells = SharpCellsForSize(key, new Rect(0, 0, width, height), width, height);
				if (cells.Count == 0 || cells.Any(c => _sharpRegionCache.Contains(SharpCacheKey(key, c)))) return;

				// Yield to visible thumbnails, then join the existing queue instead of
				// racing the thumbnail worker between every two pages. A new render
				// cancels even a queued wait before it can enter native code.
				_fittedWarmStage = "thumbnails";
				while (Current() && OpeningThumbnailsPending()) await Task.Delay(75, cancel.Token);
				if (!Current() || BackgroundRasterDeferred) return;
				_fittedWarmStage = "gate";
				// Speculative work must not join the foreground queue.
				if (!_gate.Wait(0)) { _fittedWarmStage = "busy"; return; }
				RenderedBitmap raster = default;
				var bounds = new SharpNativeRenderBounds(0, 0, w / key.Scale, h / key.Scale);
				try
				{
					if (!Current() || BackgroundRasterDeferred || OpeningThumbnailsPending()) return;
					_fittedWarmStage = "native";
					await Task.Run(() => key.Document.RenderRegionsWithMatrixIndexed(
						key.Page, 96 * key.Zoom * key.Scale, key.Rotation, key.Scale,
						new[] { (0d, 0d, bounds.DipW, bounds.DipH) },
						(_, bitmap) => { raster = bitmap; return false; }, null, cancel.Token,
						showExternalAnnotations: _annotationsVisible), cancel.Token);
				}
				finally { _gate.Release(); }

				_fittedWarmStage = "publish";
				if (!Current() || !Fits() || raster.Pixels == null || raster.Width < w || raster.Height < h)
					return;
				var full = new SharpCell(0, 0, (int)w, (int)h);
				foreach (var cell in cells)
					_sharpRegionCache.Put(SharpCacheKey(key, cell), ExtractSharpCell(raster, full, cell), bounds);
				_fittedWarmStage = "completed";
				_fittedWarmCompleted++;
			}
			finally
			{
				if (_fittedWarmCancel == cancel) _fittedWarmCancel = null;
				cancel.Dispose();
			}
		}
	}
}
