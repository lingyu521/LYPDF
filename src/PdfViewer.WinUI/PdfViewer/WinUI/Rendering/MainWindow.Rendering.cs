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
	private CancellationTokenSource? _pageRenderCancellation;

	private CancellationToken PageRenderToken =>
		(_pageRenderCancellation ??= new CancellationTokenSource()).Token;

	private void CancelPageRenderWork()
	{
		_fittedWarmCancel?.Cancel();
		Interlocked.Increment(ref _tileGen);
		_pendingRender = false;
		CancellationTokenSource? previous = _pageRenderCancellation;
		_pageRenderCancellation = null;
		if (previous != null)
		{
			previous.Cancel();
			previous.Dispose();
		}
	}

	private async Task ObserveReaderWorkAsync(Task work, string operation, CancellationToken cancellationToken = default)
	{
		try
		{
			await work;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception exception)
		{
			Logger.Warn($"[{operation}] {exception}");
		}
	}

	private void TrackPageRender(Task work)
	{
		_pageRenderTask = _pageRenderTask.IsCompleted ? work : Task.WhenAll(_pageRenderTask, work);
	}

	private void ScheduleRender(int debounceMs)
	{
		if (EditingReview is { } review) { review.ReaderRefresh(); return; }
		if (_doc == null)
		{
			return;
		}
		if (debounceMs <= 0)
		{
			_zoomDebounce?.Stop();
			_zoomDebounceFirstMs = 0L;
			RenderNow("ScheduleRender");
			return;
		}
		if ((object)_zoomDebounce == null)
		{
			_zoomDebounce = CreateZoomDebounceTimer();
		}
		long tickCount = Environment.TickCount64;
		if (_zoomDebounceFirstMs == 0L)
		{
			_zoomDebounceFirstMs = tickCount;
		}
		if (tickCount - _zoomDebounceFirstMs >= 300)
		{
			_zoomDebounce.Stop();
			_zoomDebounceFirstMs = 0L;
			RenderNow("ScheduleRender");
		}
		else
		{
			_zoomDebounce.Stop();
			_zoomDebounce.Start();
		}
	}

	private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateZoomDebounceTimer()
	{
		Microsoft.UI.Dispatching.DispatcherQueueTimer dispatcherQueueTimer = DispatcherQueue.CreateTimer();
		dispatcherQueueTimer.Interval = TimeSpan.FromMilliseconds(120L);
		dispatcherQueueTimer.IsRepeating = false;
		dispatcherQueueTimer.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
		{
			if (_zoomDebounceFirstMs != 0L)
			{
				_zoomDebounceFirstMs = 0L;
				RenderNow("CreateZoomDebounceTimer");
			}
		};
		return dispatcherQueueTimer;
	}

	private void RenderNow([CallerMemberName] string trigger = "")
	{
		if (EditingReview is { } review) { review.ReaderRefresh(); return; }
		if (_doc is not { IsDisposed: false } document || _shutdownRequested)
		{
			return;
		}
		if (_stOn && _stTiles)
		{
			_stLog.Add($"RENDER-NOW phase={_stPhase} trigger={trigger} firstMs={_zoomDebounceFirstMs}");
		}

		int page = _page;
		double zoom = _zoom;
		double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		var (pageWidth, pageHeight) = document.GetPageSize(page);
		var (contentWidth, contentHeight, useTiles) = ComputeLayout(pageWidth, pageHeight, zoom);
		_renderCount++;
		CancelPageRenderWork();
		_pendingRender = true;
		TrackPageRender(RunRenderAsync(_tileGen, document, page, zoom, scale, pageWidth, pageHeight,
			contentWidth, contentHeight, useTiles, PageRenderToken));
	}

	private (double ContentW, double ContentH, bool UseTiles) ComputeLayout(double pageWidth, double pageHeight, double zoom)
	{
		if (_overlayOn && _docB is { } compareDocument)
		{
			int pageB = Math.Min(_ovlPageB, Math.Max(0, compareDocument.PageCount - 1));
			var (widthB, heightB) = compareDocument.GetPageSize(pageB);
			double zoomB = OverlayZoomB(pageWidth, pageHeight, widthB, heightB, zoom, _ovlAlign);
			var (width, height) = OverlayTiles.CanvasDip((pageWidth, pageHeight), zoom, (widthB, heightB), zoomB, _rotation);
			return (width, height, OverlayTiles.NeedTiles(Math.Max(pageWidth, widthB), Math.Max(pageHeight, heightB), zoom, _rotation));
		}
		var (contentWidth, contentHeight) = ContentSize(pageWidth, pageHeight, zoom);
		double dpiScale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		return (contentWidth, contentHeight, RenderMath.ShouldUseRegion(pageWidth, zoom, 0)
			|| NeedsBaseResolutionTiles(pageWidth, pageHeight, zoom, dpiScale));
	}

	private static bool NeedsBaseResolutionTiles(double widthPt, double heightPt, double zoom, double dpiScale)
	{
		return Math.Max(ViewportZoomMath.PtToDip(widthPt), ViewportZoomMath.PtToDip(heightPt)) * zoom * dpiScale > 4096.0;
	}

	private async Task RunRenderAsync(int gen, PdfDocument doc, int page, double zoom, double scale, double pw, double ph, double contentW, double contentH, bool useTiles, CancellationToken cancellationToken)
	{
		using var operation = ReliabilityDiagnostics.Begin(DiagnosticKind.Render);
		try
		{
			await ObserveReaderWorkAsync(RenderAndRecordAsync(), "PAGE-RENDER", cancellationToken);
		}
		finally
		{
			if (gen == _tileGen)
			{
				_pendingRender = false;
				if (DenseRasterP2Enabled && _lastSharpBatchMs >= 90 &&
					CurrentSharpPageKey() is { } source && source == _sharpPresentedKey)
					QueueFittedZoomWarmup(source);
			}
		}
		async Task RenderAndRecordAsync()
		{
			try
			{
				await RenderBaseAsync(gen, doc, page, zoom, scale, pw, ph, contentW, contentH, useTiles, cancellationToken);
				if (cancellationToken.IsCancellationRequested) operation?.Cancel();
				else operation?.Complete();
			}
			catch (OperationCanceledException)
			{
				operation?.Cancel();
				throw;
			}
			catch (Exception error)
			{
				operation?.Fail(error.HResult);
				throw;
			}
		}
	}

	private (double W, double H) ContentSize(double pwPt, double phPt, double zoom)
	{
		bool flag = (_rotation % 360 + 360) % 360 % 180 != 0;
		return (W: ViewportZoomMath.PtToDip(flag ? phPt : pwPt) * zoom, H: ViewportZoomMath.PtToDip(flag ? pwPt : phPt) * zoom);
	}

	private void PlacePageImage(double contentW, double contentH)
	{
		if (!(contentW > 0.0) || !(contentH > 0.0))
		{
			return;
		}
		BitmapSource bitmapSource = PageImage.Source as BitmapSource;
		if (bitmapSource == null || bitmapSource.PixelWidth <= 0 || bitmapSource.PixelHeight <= 0)
		{
			PageImage.Width = contentW;
			PageImage.Height = contentH;
			PageImage.RenderTransform = null;
			return;
		}
		if (!KeepBaseOnRotate)
		{
			PageImage.Width = contentW;
			PageImage.Height = contentH;
			PageImage.RenderTransform = null;
			return;
		}
		int num = ((_rotation - _pageImageRot) % 360 + 360) % 360;
		double num2 = (double)bitmapSource.PixelWidth / (double)bitmapSource.PixelHeight;
		double num3 = contentW / contentH;
		bool flag = Math.Abs(num2 - num3) <= num3 * 0.001;
		if ((num == 0) & flag)
		{
			PageImage.Width = contentW;
			PageImage.Height = contentH;
			PageImage.RenderTransform = null;
			return;
		}
		double num4 = bitmapSource.PixelWidth;
		double num5 = bitmapSource.PixelHeight;
		bool flag2 = num % 180 != 0;
		double num6 = (flag2 ? num5 : num4);
		double num7 = (flag2 ? num4 : num5);
		double num8 = Math.Min(contentW / num6, contentH / num7);
		if (!(num8 > 0.0) || double.IsInfinity(num8))
		{
			num8 = 1.0;
		}
		PageImage.Width = num4 * num8;
		PageImage.Height = num5 * num8;
		PageImage.RenderTransform = new TransformGroup
		{
			Children = 
			{
				(Transform)new RotateTransform
				{
					Angle = num,
					CenterX = num4 * num8 / 2.0,
					CenterY = num5 * num8 / 2.0
				},
				(Transform)new TranslateTransform
				{
					X = (contentW - num4 * num8) / 2.0,
					Y = (contentH - num5 * num8) / 2.0
				}
			}
		};
	}

	private string? AspectDistortionReason()
	{
		if (!(PageImage.Source is BitmapSource { PixelHeight: >0 } bitmapSource) || PageImage.Height <= 0.0)
		{
			return null;
		}
		double num = PageImage.Width / PageImage.Height;
		double num2 = (double)bitmapSource.PixelWidth / (double)bitmapSource.PixelHeight;
		if (Math.Abs(num - num2) <= num2 * 0.001)
		{
			return null;
		}
		return $"底图被拉变形：显示 {PageImage.Width:F0}x{PageImage.Height:F0}（比 {num:F4}） vs 位图 {bitmapSource.PixelWidth}x{bitmapSource.PixelHeight}（比 {num2:F4}） rot={_rotation}/图={_pageImageRot} zoom={_zoom:F4}";
	}

	private async Task RenderBaseAsync(int gen, PdfDocument doc, int page, double zoom, double scale, double pw, double ph, double contentW, double contentH, bool useTiles, CancellationToken cancellationToken)
	{
		PdfDocument docB = _docB;
		if (_overlayOn && docB != null)
		{
			await RenderOverlayBaseAsync(gen, doc, docB, page, zoom, scale, contentW, contentH, cancellationToken);
			if (!cancellationToken.IsCancellationRequested && useTiles && gen == _tileGen && doc == _doc && docB == _docB)
			{
				await RenderOverlayTilesAsync(doc, docB, contentW, contentH, scale);
			}
			return;
		}
		int rot = _rotation;
		int version = doc.ContentVersion;
		int rasterGeneration = Volatile.Read(in _pageRasterGeneration);
		bool thin = doc.DisableLineWeights;
		bool optimized = !DenseRasterBaselineEnabled;
		try
		{
			if (!CurrentBaseRequest())
			{
				return;
			}
			// The maximum zoom debounce can fire synchronously inside SetZoom,
			// before SizeChanged commits the new scroll anchor. A bounded wait
			// prevents rasterizing the old rectangle at the new zoom.
			if (optimized && _continuousReading && _anchorPending)
			{
				for (int attempt = 0; attempt < 2 && _anchorPending; attempt++)
					await Task.Delay(16, cancellationToken);
				if (!CurrentBaseRequest()) return;
			}
			await EnsureSharpPageAsync();
			if (!CurrentBaseRequest())
			{
				return;
			}
			double zb = zoom * scale;
			double num = Math.Max(ViewportZoomMath.PtToDip(pw), ViewportZoomMath.PtToDip(ph)) * zb;
			if (num > 4096.0)
			{
				zb *= 4096.0 / num;
			}
			BaseRasterKey rasterKey = BaseRasterIdentity(doc, page, rot, zb);
			if (!TryReuseBaseRaster(rasterKey, out WriteableBitmap bitmap))
			{
				if (!DenseRasterBaselineEnabled && TryCreateBaseFromSharp(rasterKey, zb, out bitmap))
				{
					PageImage.Source = bitmap;
					_denseRasterBaseFromSharp++;
				}
				else if ((!DenseRasterBaselineEnabled & useTiles) && TryReuseBasePreview(rasterKey, out bitmap))
				{
					_denseRasterBasePreviewReuses++;
				}
				else
				{
					// A large full-page fallback can occupy the native gate for the
					// entire next wheel notch. Once the viewport is sharp, wait outside
					// the gate and allow a newer zoom to cancel this optional work.
					if (optimized && (long)rasterKey.Width * rasterKey.Height >= 2_000_000 &&
						SharpPageHasCurrentCoverage(VisiblePageRectangle()))
					{
						long remaining = Volatile.Read(ref _backgroundRasterAfter) - Environment.TickCount64;
						if (remaining > 0)
							await Task.Delay((int)Math.Min(remaining, 300), cancellationToken);
						if (!CurrentBaseRequest()) return;
					}
					Stopwatch gateWait = Stopwatch.StartNew();
					await _gate.WaitAsync(cancellationToken);
					_denseRasterGateWaitMs += gateWait.Elapsed.TotalMilliseconds;
					RenderedBitmap value;
					try
					{
						if (!CurrentBaseRequest() || doc.ContentVersion != rasterKey.Version || doc.DisableLineWeights != rasterKey.DisableLineWeights)
						{
							return;
						}
						double nativeMs = 0.0;
						RenderedBitmap? renderedBitmap = await Task.Run(() =>
						{
							if (!CurrentBaseRequest())
							{
								return (RenderedBitmap?)null;
							}
							Stopwatch stopwatch = Stopwatch.StartNew();
							try
							{
								return doc.RenderCachedPage(page, zb, rot, showExternalAnnotations: rasterKey.ShowAnnotations);
							}
							finally
							{
								nativeMs = stopwatch.Elapsed.TotalMilliseconds;
							}
						});
						if (!renderedBitmap.HasValue)
						{
							return;
						}
						value = renderedBitmap.Value;
						_denseRasterBaseCalls++;
						_denseRasterBasePixels += (long)value.Width * (long)value.Height;
						_denseRasterNativeMs += nativeMs;
					}
					finally
					{
						_gate.Release();
					}
					if (!CurrentBaseRequest() || doc.ContentVersion != rasterKey.Version || doc.DisableLineWeights != rasterKey.DisableLineWeights)
					{
						return;
					}
					bitmap = new WriteableBitmap(value.Width, value.Height);
					PixelWriter.Copy(bitmap, value.Pixels);
					if (CurrentPageHasMultiplyFill())
					{
						SeedBackdrop(bitmap, value.Pixels);
					}
					RememberBaseRaster(bitmap, rasterKey);
					PageImage.Source = bitmap;
				}
			}
			_pageImageRot = rot;
			PlacePageImage(ContentHost.Width, ContentHost.Height);
			FinishInitialPdfView(doc);
			if (CurrentPageHasMultiplyFill() && (object)PageImage.Source != _lastMulSource)
			{
				_lastMulSource = PageImage.Source;
				if (_sharpNativeKey == CurrentSharpPageKey())
				{
					RebuildAnnotLayer();
				}
			}
			_lastPxW = bitmap.PixelWidth;
			_lastPxH = bitmap.PixelHeight;
			_lastZoom = zoom;
			_lastScale = scale;
			_lastBaseCapped = (double)(bitmap.PixelWidth + 1) < ContentHost.Width * scale || (double)(bitmap.PixelHeight + 1) < ContentHost.Height * scale;
		}
		catch (Exception ex)
		{
			if (CurrentBaseRequest())
			{
				FinishInitialPdfView(doc);
				TxtStatus.Text = UiText.L("底图渲染失败：") + ex.Message;
			}
			return;
		}
		if (CurrentBaseRequest())
		{
			if (useTiles)
			{
				await RenderTilesAsync(doc, page, contentW, contentH, pw, ph, scale, cancellationToken);
				return;
			}
			await EnsureSharpPageAsync();
			UpdateStatus();
		}
		bool CurrentBaseRequest()
		{
			if (!cancellationToken.IsCancellationRequested && gen == Volatile.Read(ref _tileGen) && !_shutdownRequested && !doc.IsDisposed && doc == _doc)
			{
				if (optimized)
				{
					if (!_shutdownRequested && !_overlayOn && page == _page && zoom == _zoom && rot == _rotation && version == doc.ContentVersion && thin == doc.DisableLineWeights)
					{
						return IsPageRasterBatchCurrent(rasterGeneration, scale);
					}
					return false;
				}
				return true;
			}
			return false;
		}
	}

	private async Task RenderTilesAsync(PdfDocument doc, int page, double contentW, double contentH, double pw, double ph, double scale, CancellationToken cancellationToken)
	{
		int generation = _tileGen;
		(PdfDocument? Doc, int Page, int Ver, int Rot, double Tier) originalKey = _layerKey;
		double originalZoom = _zoom;
		await EnsureSharpPageAsync();
		if (cancellationToken.IsCancellationRequested || generation != _tileGen || !object.Equals(originalKey, _layerKey) || originalZoom != _zoom || doc.IsDisposed || doc != _doc || _shutdownRequested)
		{
			return;
		}
		int rasterGeneration = Volatile.Read(in _pageRasterGeneration);
		if (!IsPageRasterBatchCurrent(rasterGeneration, scale) || FinishSharpViewportInsteadOfTiles())
		{
			return;
		}
		double tier = _layerTier;
		if (tier < 0.0)
		{
			return;
		}
		double num = RenderMath.TierScale(_zoom, tier);
		(PdfDocument? Doc, int Page, int Ver, int Rot, double Tier) batchKey = _layerKey;
		double value = contentW / num;
		double value2 = contentH / num;
		List<TileSpec> list = ComputeTiles(contentW, contentH, pw, ph, tier, num);
		_lastTileTotal = list.Count;
		if (list.Count == 0)
		{
			UpdateStatus();
			return;
		}
		_fillVw = Scroller.ViewportWidth;
		_fillVh = Scroller.ViewportHeight;
		int tierI = (int)Math.Round(tier);
		List<TileSpec> pending = new List<TileSpec>();
		int num2 = 0;
		foreach (TileSpec item2 in list)
		{
			WriteableBitmap value3;
			if (_tileImages.ContainsKey((item2.Col, item2.Row)))
			{
				_tileUse[(item2.Col, item2.Row)] = ++_tileUseSeq;
			}
			else if (_tileCache.TryGetValue((tierI, item2.Col, item2.Row), out value3))
			{
				PlaceTile(tierI, item2, value3);
				num2++;
			}
			else
			{
				pending.Add(item2);
			}
		}
		_lastTileHits = num2;
		_tileCacheHitsTotal += num2;
		_lastPendingTiles = pending.Count;
		_lastTileRotated = (_rotation % 360 + 360) % 360 != 0;
		_lastTileDiag = $"need=[{Fmt(list.Select((TileSpec x) => (Col: x.Col, Row: x.Row)))}] miss=[{Fmt(pending.Select((TileSpec x) => (Col: x.Col, Row: x.Row)))}] cached{tierI}=[{Fmt(from k in _tileCache.Keys
			where k.Tier == tierI
			select (Col: k.Col, Row: k.Row))}] full={value:F0}x{value2:F0} viewport={Scroller.ViewportWidth / num:F0}x{Scroller.ViewportHeight / num:F0} offset={Scroller.HorizontalOffset / num:F0},{Scroller.VerticalOffset / num:F0}";
		if (pending.Count == 0)
		{
			_lastTileTotal = _tileImages.Count;
			FinishTiles(tier, batchKey);
			return;
		}
		bool thin = doc.DisableLineWeights;
		pending = pending.Where((TileSpec t) => _tileRasterReservations.Add((batchKey, rasterGeneration, thin, t.Col, t.Row))).ToList();
		if (pending.Count == 0)
		{
			return;
		}
		((PdfDocument Doc, int Page, int Ver, int Rot, double Tier) batchKey, int rasterGeneration, bool thin, int Col, int Row)[] reservations = pending.Select((TileSpec t) => (batchKey: batchKey, rasterGeneration: rasterGeneration, thin: thin, Col: t.Col, Row: t.Row)).ToArray();
		int viewRot = (_rotation % 360 + 360) % 360;
		double rdpi = 96.0 * tier * scale;
		_tilesInFlight++;
		try
		{
			Stopwatch gateWait = Stopwatch.StartNew();
			await _gate.WaitAsync(cancellationToken);
			_denseRasterGateWaitMs += gateWait.Elapsed.TotalMilliseconds;
			try
			{
				if (!CurrentBatch())
				{
					return;
				}
				pending.RemoveAll((TileSpec t) =>
				{
					if (_tileImages.ContainsKey((t.Col, t.Row)))
					{
						return true;
					}
					if (!_tileCache.TryGetValue((tierI, t.Col, t.Row), out WriteableBitmap value4))
					{
						return false;
					}
					PlaceTile(tierI, t, value4);
					_lastTileHits++;
					_tileCacheHitsTotal++;
					return true;
				});
				_lastPendingTiles = pending.Count;
				if (pending.Count == 0)
				{
					FinishTiles(tier, batchKey);
					return;
				}
				List<(double PdfX, double PdfY, double PdfW, double PdfH)> srcRegions = pending.Select((TileSpec t) => (PdfX: t.PdfX, PdfY: t.PdfY, PdfW: t.PdfW, PdfH: t.PdfH)).ToList();
				List<(double DipX, double DipY, double DipW, double DipH)> dipRegions = pending.Select((TileSpec t) => (DipX: t.DipX, DipY: t.DipY, DipW: t.DipW, DipH: t.DipH)).ToList();
				double nativeMs = 0.0;
				await Task.Run(() =>
				{
					if (!CurrentBatch())
					{
						return;
					}
					Stopwatch stopwatch = Stopwatch.StartNew();
					try
					{
						if (viewRot == 0)
						{
							doc.RenderRegions(page, rdpi, srcRegions, OnTile, showExternalAnnotations: _annotationsVisible);
						}
						else
						{
							doc.RenderRegionsWithMatrix(page, rdpi, viewRot, scale, dipRegions, OnTile, showExternalAnnotations: _annotationsVisible);
						}
					}
					finally
					{
						nativeMs = stopwatch.Elapsed.TotalMilliseconds;
					}
				});
				_denseRasterNativeMs += nativeMs;
			}
			finally
			{
				_gate.Release();
			}
		}
		finally
		{
			((PdfDocument, int, int, int, double), int, bool, int, int)[] array = reservations;
			foreach (((PdfDocument, int, int, int, double), int, bool, int, int) item in array)
			{
				_tileRasterReservations.Remove(item);
			}
			_tilesInFlight--;
		}
		DispatcherQueue.TryEnqueue(() =>
		{
			if (CurrentBatch())
			{
				FinishTiles(tier, batchKey);
			}
		});
		if (!CurrentBatch())
		{
			return;
		}
		UpdateStatus();
		if (_zoom >= 1.0)
		{
			MaybeScheduleZoomWarm();
		}
		static string Fmt(IEnumerable<(int C, int R)> xs)
		{
			return string.Join(" ", from x in xs.Take(8)
				select $"({x.C},{x.R})");
		}
		bool CurrentBatch()
		{
			return !cancellationToken.IsCancellationRequested && generation == Volatile.Read(ref _tileGen)
				&& !_shutdownRequested && !doc.IsDisposed && doc == _doc && doc.ContentVersion == batchKey.Ver
				&& object.Equals(batchKey, _layerKey) && doc.DisableLineWeights == thin
				&& IsPageRasterBatchCurrent(rasterGeneration, scale);
		}

		bool OnTile(int i, RenderedBitmap rb)
		{
			Interlocked.Increment(ref _denseRasterTileCalls);
			Interlocked.Add(ref _denseRasterTilePixels, (long)rb.Width * (long)rb.Height);
			if (!CurrentBatch())
			{
				return false;
			}
			TileSpec t = pending[i];
			byte[] px = rb.Pixels;
			int bw = rb.Width;
			int bh = rb.Height;
			DispatcherQueue.TryEnqueue(() =>
			{
				if (CurrentBatch())
				{
					PlaceTile((int)Math.Round(batchKey.Tier), t, bw, bh, px);
				}
			});
			return true;
		}
	}

	private List<TileSpec> ComputeTiles(double contentW, double contentH, double pw, double ph, double tier, double tierK)
	{
		Windows.Foundation.Point point = Scroller.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(0f, 0f));
		return TileGrid.ComputeNeeded(contentW / tierK, contentH / tierK, Scroller.ViewportWidth / tierK, Scroller.ViewportHeight / tierK, point.X / tierK, point.Y / tierK, pw, ph, tier, _rotation);
	}

	// A wheel zoom uses a deadline from the input event. Anchor/layout events may
	// rearm the same timer without restarting the full scroll debounce.
	// The first tick only inspects the live viewport after the anchor has settled.
	// A complete hit needs no native work. During a burst, postpone misses until
	// the last notch, keeping the regular render as the fallback.
	private (SharpPageKey Key, long InputTime, long QuietMs)? _wheelSharpRequest;
	private WheelCadence _wheelCadence;
	private int _lastWheelQuietMs;
	private static long WheelClockMs => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

	private void ScheduleWheelSharpPreview(long inputTime)
	{
		if (!DenseRasterP2Enabled || CurrentSharpPageKey() is not { } key)
			return;
		_lastWheelQuietMs = _wheelCadence.Next(inputTime, _lastZoomDir, key.Page, key.Version, key.Rotation, _lastSharpBatchMs);
		_wheelSharpRequest = (key, inputTime, _lastWheelQuietMs);
		ScheduleTileFill();
		// A dispatcher tick can cost an extra display frame on a cache hit.
		// Check after layout, never from inside a ScrollViewer change callback.
		DispatcherQueue.TryEnqueue(() =>
		{
			if (_wheelSharpRequest?.InputTime != inputTime || _wheelSharpRequest?.Key != key || !TryGetWheelSharpRequest(out long wait) ||
				_anchorPending || ReadingViewportResizePending || (wait > 0 && !WheelViewportCached()))
				return;
			_wheelSharpRequest = null;
			TrackPageRender(ObserveReaderWorkAsync(EnsureSharpPageAsync(), "SHARP-WHEEL"));
		});
	}

	private bool TryGetWheelSharpRequest(out long wait)
	{
		if (_wheelSharpRequest is { } request && CurrentSharpPageKey() == request.Key
			&& !_facingPages && WheelClockMs - request.InputTime <= 120)
		{
			wait = request.QuietMs - (WheelClockMs - request.InputTime);
			return true;
		}
		_wheelSharpRequest = null;
		wait = 0;
		return false;
	}

	private bool WheelViewportCached()
	{
		if (_wheelSharpRequest is not { } request || _sharpRegionCache.Count == 0)
			return false;
		var cells = SharpVisibleCells(request.Key, VisiblePageRectangle());
		return cells.Count != 0 && cells.All(cell => _sharpRegionCache.Contains(SharpCacheKey(request.Key, cell)));
	}

	private void ScheduleTileFill()
	{
		if (_doc != null && !_shutdownRequested)
		{
			_warmTierI = int.MinValue;
			if ((object)_tileScrollTimer == null)
			{
				_tileScrollTimer = CreateTileScrollTimer();
			}
			_tileScrollTimer.Stop();
			long delay = TryGetWheelSharpRequest(out _) ? 1L : 60L;
			_tileScrollTimer.Interval = TimeSpan.FromMilliseconds(delay);
			_tileScrollTimer.Start();
		}
	}

	private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateTileScrollTimer()
	{
		Microsoft.UI.Dispatching.DispatcherQueueTimer dispatcherQueueTimer = DispatcherQueue.CreateTimer();
		dispatcherQueueTimer.Interval = TimeSpan.FromMilliseconds(60L);
		dispatcherQueueTimer.IsRepeating = false;
		dispatcherQueueTimer.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
		{
			PdfDocument doc = _doc;
			if (doc != null && !_shutdownRequested)
			{
				if (_continuousReading && _anchorPending &&
					Environment.TickCount64 < Volatile.Read(ref _backgroundRasterAfter))
				{
					sender.Interval = TimeSpan.FromMilliseconds(16);
					sender.Start();
					return;
				}
				if (TryGetWheelSharpRequest(out long wait))
				{
					if (_anchorPending || ReadingViewportResizePending || (wait > 0 && !WheelViewportCached()))
					{
						sender.Interval = TimeSpan.FromMilliseconds(Math.Max(8L, wait));
						sender.Start();
						return;
					}
					_wheelSharpRequest = null;
					TrackPageRender(ObserveReaderWorkAsync(EnsureSharpPageAsync(), "SHARP-RENDER"));
					return;
				}
				if (_layerTier < 0.0)
				{
					TrackPageRender(ObserveReaderWorkAsync(EnsureSharpPageAsync(), "SHARP-RENDER"));
				}
				else
				{
					(double Width, double Height) pageSize = doc.GetPageSize(_page);
					double item = pageSize.Width;
					double item2 = pageSize.Height;
					double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
					if (_overlayOn)
					{
						PdfDocument docB = _docB;
						if (docB != null && !docB.IsDisposed)
						{
							TrackPageRender(ObserveReaderWorkAsync(RenderOverlayTilesAsync(doc, docB, ContentHost.Width, ContentHost.Height, scale), "OVERLAY-RENDER"));
							return;
						}
					}
					CancellationToken token = PageRenderToken;
					TrackPageRender(ObserveReaderWorkAsync(RenderTilesAsync(doc, _page, ContentHost.Width, ContentHost.Height, item, item2, scale, token), "TILE-RENDER", token));
				}
			}
		};
		return dispatcherQueueTimer;
	}

	private void PlaceTile(int tierI, TileSpec t, WriteableBitmap wb)
	{
		if (!_tileImages.ContainsKey((t.Col, t.Row)))
		{
			Microsoft.UI.Xaml.Controls.Image image = new Microsoft.UI.Xaml.Controls.Image
			{
				Source = wb,
				Stretch = Stretch.Fill,
				Width = t.DipW,
				Height = t.DipH,
				HorizontalAlignment = HorizontalAlignment.Left,
				VerticalAlignment = VerticalAlignment.Top
			};
			Canvas.SetLeft(image, t.DipX);
			Canvas.SetTop(image, t.DipY);
			TileLayer.Children.Add(image);
			_tileImages[(t.Col, t.Row)] = image;
			_tileUse[(t.Col, t.Row)] = ++_tileUseSeq;
			_tileCache[(tierI, t.Col, t.Row)] = wb;
			_lastTilePlaced = _tileImages.Count;
			TrimTiles();
		}
	}

	private void PlaceTile(int tierI, TileSpec t, int bw, int bh, byte[] px)
	{
		WriteableBitmap wb = new WriteableBitmap(bw, bh);
		PixelWriter.Copy(wb, px);
		PlaceTile(tierI, t, wb);
	}

	private void TrimTiles()
	{
		if (_tileImages.Count <= 96)
		{
			TrimCache();
			return;
		}
		int count = _tileImages.Count - 96;
		foreach (var item in (from kv in _tileUse.OrderBy((KeyValuePair<(int Col, int Row), long> kv) => kv.Value).Take(count)
			select kv.Key).ToList())
		{
			_tileUse.Remove(item);
			if (_tileImages.Remove(item, out Microsoft.UI.Xaml.Controls.Image value))
			{
				TileLayer.Children.Remove(value);
			}
		}
		TrimCache();
	}

	private void TrimCache()
	{
		if (_tileCache.Count <= 96)
		{
			return;
		}
		foreach (var item in _tileCache.Keys.Take(_tileCache.Count - 96).ToList())
		{
			_tileCache.Remove(item);
		}
	}

	private void ClearTiles(bool invalidateSharp = true)
	{
		if (invalidateSharp)
		{
			InvalidateSharpPage();
		}
		_editedPresentationKey = null;
		RemoveStaleTiles();
		TileLayer.Children.Clear();
		_tileImages.Clear();
		_tileUse.Clear();
		_lastTilePlaced = 0;
	}

	private void DemoteTilesToStale(double ratio, double kNew, double oldContentW, double oldContentH, double newContentW, double newContentH, Windows.Foundation.Point previousCenter)
	{
		List<Microsoft.UI.Xaml.Controls.Image> list = TileLayer.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().ToList();
		if (list.Count == 0)
		{
			return;
		}
		foreach (Microsoft.UI.Xaml.Controls.Image item in list)
		{
			Canvas.SetLeft(item, Canvas.GetLeft(item) * ratio);
			Canvas.SetTop(item, Canvas.GetTop(item) * ratio);
			item.Width *= ratio;
			item.Height *= ratio;
		}
		foreach (Microsoft.UI.Xaml.Controls.Image value in _tileImages.Values)
		{
			if (!_staleTiles.Contains(value))
			{
				_staleTiles.Add(value);
			}
		}
		_tileImages.Clear();
		_tileUse.Clear();
		double num = double.MaxValue;
		double num2 = double.MaxValue;
		double num3 = double.MinValue;
		double num4 = double.MinValue;
		foreach (Microsoft.UI.Xaml.Controls.Image item2 in list)
		{
			double num5 = Canvas.GetLeft(item2) * kNew;
			double num6 = Canvas.GetTop(item2) * kNew;
			double num7 = item2.Width * kNew;
			double num8 = item2.Height * kNew;
			num = Math.Min(num, num5);
			num2 = Math.Min(num2, num6);
			num3 = Math.Max(num3, num5 + num7);
			num4 = Math.Max(num4, num6 + num8);
		}
		_staleCount = list.Count;
		_staleRatio = ratio;
		_staleMinX = num;
		_staleMinY = num2;
		_staleMaxX = num3;
		_staleMaxY = num4;
		double viewportWidth = Scroller.ViewportWidth;
		double viewportHeight = Scroller.ViewportHeight;
		double num9 = ((oldContentW > 0.0) ? (previousCenter.X / oldContentW) : 0.0);
		double num10 = ((oldContentH > 0.0) ? (previousCenter.Y / oldContentH) : 0.0);
		double num11 = num9 * newContentW;
		double num12 = num10 * newContentH;
		_staleExpX0 = num11 - viewportWidth / 2.0;
		_staleExpY0 = num12 - viewportHeight / 2.0;
		_staleExpX1 = num11 + viewportWidth / 2.0;
		_staleExpY1 = num12 + viewportHeight / 2.0;
		double num13 = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		_stalePxPerDip = ((ratio * kNew > 1E-09) ? (num13 / (ratio * kNew)) : 0.0);
		_staleBasePxPerDip = Math.Min(num13, 4096.0 / Math.Max(1.0, Math.Max(newContentW, newContentH)));
	}

	private void RemoveStaleTiles()
	{
		if (_staleTiles.Count == 0)
		{
			return;
		}
		foreach (Microsoft.UI.Xaml.Controls.Image staleTile in _staleTiles)
		{
			TileLayer.Children.Remove(staleTile);
		}
		_staleTiles.Clear();
	}

	private void FinishTiles(double batchTier, (PdfDocument? Doc, int Page, int Ver, int Rot, double Tier)? batchKey = null)
	{
		if (Math.Abs(_layerTier - batchTier) > 1E-06 || (batchKey.HasValue && !object.Equals(batchKey.Value, _layerKey)))
		{
			return;
		}
		if (_editedPresentationKey.HasValue)
		{
			if (!object.Equals(_editedPresentationKey.Value, _contentKey))
			{
				return;
			}
			var (pw, ph) = _doc.GetPageSize(_page);
			if (ComputeTiles(ContentHost.Width, ContentHost.Height, pw, ph, _layerTier, _layerTierK).Any((TileSpec t) => !_tileImages.ContainsKey((t.Col, t.Row))))
			{
				return;
			}
			_editedPresentationKey = null;
		}
		RemoveStaleTiles();
		UpdateStatus();
	}

	private void RecordSharpIndexStatistics(PdfRenderIndexStatistics stats)
	{
		if (stats.Built)
		{
			_sharpIndexBuilds++;
		}
		if (stats.IndexUsed)
		{
			_sharpIndexUsed++;
		}
		else
		{
			_sharpIndexFallbacks++;
		}
		_sharpIndexCandidates += checked((long)stats.CandidateObjects);
		_sharpIndexObjects += checked((long)stats.TotalObjects);
		_sharpIndexBboxTests += checked((long)stats.BboxTests);
		_sharpIndexNodesVisited += checked((long)stats.NodesVisited);
		_sharpIndexBytesPeak = Math.Max(_sharpIndexBytesPeak, checked((long)stats.IndexBytes));
		_sharpIndexBuildMs += stats.BuildMs;
		_sharpIndexQueryMs += stats.QueryMs;
	}

	private bool SharpPageHasCurrentCoverage(Rect bounds)
	{
		SharpPageKey sharpPageKey = CurrentSharpPageKey();
		if ((object)sharpPageKey != null && sharpPageKey == _sharpPresentedKey && sharpPageKey == _sharpNativeKey && _sharpNativeChunks.Count > 0)
		{
			return SharpBoundsCover(_sharpPresentedBounds, bounds);
		}
		return false;
	}

	private void PruneSharpRegionCache()
	{
		if (_shutdownRequested)
		{
			_sharpRegionCache.Clear();
			return;
		}
		int rasterGeneration = Volatile.Read(in _pageRasterGeneration);
		_sharpRegionCache.Prune((SharpCellKey key) => key.RasterGeneration == rasterGeneration && key.Document.Document.TryGetTarget(out PdfDocument target) && !target.IsDisposed && target.ContentVersion == key.Version);
	}

	private SharpPageKey? CurrentSharpPageKey()
	{
		PdfDocument doc = _doc;
		if (doc == null || doc.IsDisposed || _overlayOn || _shutdownRequested)
		{
			return null;
		}
		return new SharpPageKey(doc, _page, doc.ContentVersion, _rotation, _zoom, _pageRasterScale, _pageRasterGeneration, doc.DisableLineWeights);
	}

	private void InvalidateSharpPage()
	{
		_fittedWarmCancel?.Cancel();
		_sharpRenderCancel?.Cancel();
		_sharpGeneration++;
		_sharpPresentedKey = null;
		_sharpPendingKey = null;
		_sharpNativeKey = null;
		_sharpNativeChunks = Array.Empty<SharpNativeChunk>();
		InvalidateMultiplyPresentation();
		SharpPageLayer.Children.Clear();
		_sharpVisibleCells.Clear();
		_sharpVisibleCellSources.Clear();
		_sharpVisualKey = null;
		PruneSharpRegionCache();
	}

	private void SyncSharpPageGeometry()
	{
		SharpPageKey sharpPageKey = CurrentSharpPageKey();
		if ((_sharpPresentedKey != null && sharpPageKey != _sharpPresentedKey) || (_sharpPendingKey != null && sharpPageKey != _sharpPendingKey) || (_sharpVisualKey != null && sharpPageKey != _sharpVisualKey))
		{
			InvalidateSharpPage();
		}
		SharpPageLayer.Width = ContentHost.Width;
		SharpPageLayer.Height = ContentHost.Height;
		SharpPageLayer.Clip = new RectangleGeometry
		{
			Rect = new Rect(0.0, 0.0, ContentHost.Width, ContentHost.Height)
		};
	}

	private static bool SharpBoundsCover(Rect outer, Rect inner)
	{
		if (inner.Width > 0.0 && inner.Height > 0.0 && outer.Left <= inner.Left + 0.001 && outer.Top <= inner.Top + 0.001 && outer.Right >= inner.Right - 0.001)
		{
			return outer.Bottom >= inner.Bottom - 0.001;
		}
		return false;
	}
}
