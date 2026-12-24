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
	private Task EnsureSharpPageAsync()
	{
		if (DenseRasterP1Enabled)
		{
			return EnsureCachedSharpPageAsync();
		}
		return EnsureBaselineSharpPageAsync();
	}

	private Task EnsureCachedSharpPageAsync(bool fittedOpening = false)
	{
		SharpPageKey sharpPageKey = CurrentSharpPageKey();
		if (sharpPageKey == null || !double.IsFinite(sharpPageKey.Scale) || sharpPageKey.Scale <= 0.0)
		{
			return Task.CompletedTask;
		}
		// Fit positions the workspace after layout. A transform sampled here may
		// still show a strip of the previous page and cancel the first render.
		Rect rect = fittedOpening ? new Rect(0, 0, ContentHost.Width, ContentHost.Height) : VisiblePageRectangle();
		_fillVw = Scroller.ViewportWidth;
		_fillVh = Scroller.ViewportHeight;
		if (!double.IsFinite(rect.X + rect.Y + rect.Width + rect.Height) || rect.Width <= 0.0 || rect.Height <= 0.0)
		{
			return Task.CompletedTask;
		}
		if (SharpPageHasCurrentCoverage(rect))
		{
			return Task.CompletedTask;
		}
		if (sharpPageKey == _sharpPendingKey && SharpBoundsCover(_sharpPendingBounds, rect))
		{
			return _sharpRenderTask;
		}
		List<SharpCell> list = SharpVisibleCells(sharpPageKey, rect);
		if (list.Count == 0)
		{
			return Task.CompletedTask;
		}
		int num = list.Min((SharpCell cell) => cell.X);
		int num2 = list.Min((SharpCell cell) => cell.Y);
		int num3 = list.Max((SharpCell cell) => cell.X + cell.Width);
		int num4 = list.Max((SharpCell cell) => cell.Y + cell.Height);
		Rect rect2 = new Rect((double)num / sharpPageKey.Scale, (double)num2 / sharpPageKey.Scale, (double)(num3 - num) / sharpPageKey.Scale, (double)(num4 - num2) / sharpPageKey.Scale);
		_fittedWarmCancel?.Cancel();
		_sharpRenderCancel?.Cancel();
		CancellationTokenSource cancel = (_sharpRenderCancel = new CancellationTokenSource());
		int generation = ++_sharpGeneration;
		_sharpPendingKey = sharpPageKey;
		_sharpPendingBounds = rect2;
		_sharpRequestCount++;
		_sharpNativeKey = null;
		_sharpNativeChunks = Array.Empty<SharpNativeChunk>();
		_sharpPresentedKey = null;
		InvalidateMultiplyPresentation();
		return _sharpRenderTask = RenderCachedSharpPageAsync(sharpPageKey, generation, rect2, list, cancel);
	}

	private List<SharpCell> SharpVisibleCells(SharpPageKey key, Rect visible) =>
		SharpCellsForSize(key, visible, ContentHost.Width, ContentHost.Height);

	private static List<SharpCell> SharpCellsForSize(SharpPageKey key, Rect visible, double width, double height)
	{
		double num = Math.Ceiling(width * key.Scale);
		double num2 = Math.Ceiling(height * key.Scale);
		if (!double.IsFinite(num + num2) || num <= 0.0 || num2 <= 0.0 || num > 2147483391.0 || num2 > 2147483391.0)
		{
			return new List<SharpCell>();
		}
		int num3 = (int)num;
		int num4 = (int)num2;
		int num5 = (int)(Math.Floor(Math.Max(0.0, visible.Left * key.Scale) / 256.0) * 256.0);
		int num6 = (int)(Math.Floor(Math.Max(0.0, visible.Top * key.Scale) / 256.0) * 256.0);
		int num7 = (int)Math.Min(num, Math.Ceiling(Math.Min(num, visible.Right * key.Scale) / 256.0) * 256.0);
		int num8 = (int)Math.Min(num2, Math.Ceiling(Math.Min(num2, visible.Bottom * key.Scale) / 256.0) * 256.0);
		if (num7 <= num5 || num8 <= num6 || (long)(num7 - num5) * (long)(num8 - num6) > 32000000)
		{
			return new List<SharpCell>();
		}
		List<SharpCell> list = new List<SharpCell>();
		for (int i = num6; i < num8; i += 256)
		{
			for (int j = num5; j < num7; j += 256)
			{
				list.Add(new SharpCell(j, i, Math.Min(256, num3 - j), Math.Min(256, num4 - i)));
			}
		}
		return list;
	}

	private SharpCellKey SharpCacheKey(SharpPageKey key, SharpCell cell)
	{
		return new SharpCellKey(_sharpDocuments.GetValue(key.Document, (PdfDocument doc) => new SharpDocumentIdentity(doc)), key.Page, key.Version, key.Rotation, key.Zoom, key.Scale, key.RasterGeneration, key.DisableLineWeights, cell);
	}

	private void PrepareSharpCellVisuals(SharpPageKey key, IReadOnlyList<SharpCell> cells)
	{
		if (_sharpVisualKey != key)
		{
			SharpPageLayer.Children.Clear();
			_sharpVisibleCells.Clear();
			_sharpVisibleCellSources.Clear();
			_sharpVisualKey = key;
		}
		HashSet<SharpCell> keep = cells.ToHashSet();
		SharpCell[] array = _sharpVisibleCells.Keys.Where((SharpCell cell) => !keep.Contains(cell)).ToArray();
		foreach (SharpCell key2 in array)
		{
			SharpPageLayer.Children.Remove(_sharpVisibleCells[key2]);
			_sharpVisibleCells.Remove(key2);
			_sharpVisibleCellSources.Remove(key2);
		}
	}

	private void PresentSharpCell(SharpPageKey key, SharpCell cell, RenderedBitmap bitmap)
	{
		if (!_sharpVisibleCells.TryGetValue(cell, out Microsoft.UI.Xaml.Controls.Image value) || !_sharpVisibleCellSources.TryGetValue(cell, out byte[] value2) || value2 != bitmap.Pixels)
		{
			WriteableBitmap writeableBitmap = new WriteableBitmap(bitmap.Width, bitmap.Height);
			PixelWriter.Copy(writeableBitmap, bitmap.Pixels);
			if (value != null)
			{
				value.Source = writeableBitmap;
				_sharpVisibleCellSources[cell] = bitmap.Pixels;
				return;
			}
			Microsoft.UI.Xaml.Controls.Image image = new Microsoft.UI.Xaml.Controls.Image
			{
				Source = writeableBitmap,
				Width = (double)cell.Width / key.Scale,
				Height = (double)cell.Height / key.Scale,
				Stretch = Stretch.Fill,
				UseLayoutRounding = false,
				IsHitTestVisible = false
			};
			Canvas.SetLeft(image, (double)cell.X / key.Scale);
			Canvas.SetTop(image, (double)cell.Y / key.Scale);
			SharpPageLayer.Children.Add(image);
			_sharpVisibleCells.Add(cell, image);
			_sharpVisibleCellSources.Add(cell, bitmap.Pixels);
		}
	}

	private static List<SharpCell> TakeSharpMissingRectangle(List<SharpCell> remaining)
	{
		int num = 8;
		SharpCell item = remaining[0];
		Dictionary<(int, int), SharpCell> dictionary = remaining.ToDictionary((SharpCell cell) => (X: cell.X, Y: cell.Y));
		List<SharpCell> list = new List<SharpCell> { item };
		int num2 = item.Width;
		while (list.Count < num)
		{
			if (list[list.Count - 1].Width != 256 || !dictionary.TryGetValue((item.X + num2, item.Y), out var value) || value.Height != item.Height || num2 + value.Width > 2048)
			{
				break;
			}
			list.Add(value);
			num2 += value.Width;
		}
		List<SharpCell> list2 = new List<SharpCell> { item };
		long num3 = (long)item.Width * (long)item.Height;
		for (int num4 = 1; num4 <= list.Count; num4++)
		{
			List<SharpCell> list3 = list.Take(num4).ToList();
			int num5 = list3.Sum((SharpCell cell) => cell.Width);
			int num6 = item.Height;
			int num7 = 1;
			int height = item.Height;
			for (; num7 < num; num7++)
			{
				if (height != 256)
				{
					break;
				}
				int item2 = item.Y + num6;
				if (!dictionary.TryGetValue((item.X, item2), out var value2) || num6 + value2.Height > 2048)
				{
					break;
				}
				List<SharpCell> list4 = new List<SharpCell>();
				for (int num8 = 0; num8 < num4; num8++)
				{
					SharpCell sharpCell = list[num8];
					if (!dictionary.TryGetValue((sharpCell.X, item2), out var value3) || value3.Width != sharpCell.Width || value3.Height != value2.Height)
					{
						break;
					}
					list4.Add(value3);
				}
				if (list4.Count != num4)
				{
					break;
				}
				list3.AddRange(list4);
				num6 += value2.Height;
				height = value2.Height;
			}
			long num9 = (long)num5 * (long)num6;
			if (num9 > num3 || (num9 == num3 && list3.Count > list2.Count))
			{
				list2 = list3;
				num3 = num9;
			}
		}
		HashSet<SharpCell> selected = list2.ToHashSet();
		remaining.RemoveAll((SharpCell cell) => selected.Contains(cell));
		return list2;
	}

	private static RenderedBitmap ExtractSharpCell(RenderedBitmap source, SharpCell sourceBounds, SharpCell cell)
	{
		if (source.Pixels == null || source.Width < sourceBounds.Width || source.Height < sourceBounds.Height)
		{
			throw new InvalidOperationException("Incomplete sharp raster buffer.");
		}
		if (cell == sourceBounds && source.Width == cell.Width && source.Height == cell.Height)
		{
			return source;
		}
		byte[] array = new byte[checked(cell.Width * cell.Height * 4)];
		int num = cell.X - sourceBounds.X;
		int num2 = cell.Y - sourceBounds.Y;
		for (int i = 0; i < cell.Height; i++)
		{
			System.Buffer.BlockCopy(source.Pixels, checked(((num2 + i) * source.Width + num) * 4), array, i * cell.Width * 4, cell.Width * 4);
		}
		return new RenderedBitmap(cell.Width, cell.Height, source.DpiX, source.DpiY, array);
	}

	private async Task RenderCachedSharpPageAsync(SharpPageKey key, int generation, Rect bounds, List<SharpCell> cells, CancellationTokenSource cancel)
	{
		CancellationToken nativeCancellation = cancel.Token;
		_sharpInFlight++;
		bool complete = false;
		bool firstPiece = false;
		double batchNativeMs = 0;
		try
		{
			if (!Current())
			{
				return;
			}
			MeasureSharpWork(key);
			PruneSharpRegionCache();
			PrepareSharpCellVisuals(key, cells);
			Dictionary<SharpCell, (RenderedBitmap Bitmap, SharpNativeRenderBounds NativeRenderBounds)> ready = new Dictionary<SharpCell, (RenderedBitmap, SharpNativeRenderBounds)>();
			List<SharpCell> missing = new List<SharpCell>();
			foreach (SharpCell cell in cells)
			{
				if (_sharpRegionCache.TryGet(SharpCacheKey(key, cell), out RenderedBitmap bitmap, out object metadata) && metadata is SharpNativeRenderBounds item && double.IsFinite(item.DipX + item.DipY + item.DipW + item.DipH) && item.DipW > 0.0 && item.DipH > 0.0)
				{
					_sharpCacheHits++;
					ready.Add(cell, (bitmap, item));
					PresentSharpCell(key, cell, bitmap);
					MeasureSharpVisual(key, full: false);
				}
				else
				{
					_sharpCacheMisses++;
					missing.Add(cell);
				}
			}
			if (ready.Count > 0)
			{
				_sharpFirstPieceCount++;
				firstPiece = true;
			}
			if (ready.Count > 0 && missing.Count > 0)
			{
				await Task.Delay(1, cancel.Token);
				if (!Current())
				{
					return;
				}
			}
			while (missing.Count > 0)
			{
				if (!Current())
				{
					return;
				}
				List<SharpCell> group = TakeSharpMissingRectangle(missing);
				int num = group.Min((SharpCell cell) => cell.X);
				int num2 = group.Min((SharpCell cell) => cell.Y);
				SharpCell nativeBounds = new SharpCell(num, num2, group.Max((SharpCell cell) => cell.X + cell.Width) - num, group.Max((SharpCell cell) => cell.Y + cell.Height) - num2);
				RenderedBitmap rendered = default;
				double nativeMs = 0.0;
				Stopwatch wait = Stopwatch.StartNew();
				await _gate.WaitAsync(cancel.Token);
				_sharpGateWaitMs += wait.Elapsed.TotalMilliseconds;
				try
				{
					if (!Current())
					{
						return;
					}
					await Task.Run(() =>
					{
						if (!Current())
						{
							return;
						}
						Interlocked.Increment(ref _sharpRegionCalls);
						Stopwatch stopwatch = Stopwatch.StartNew();
						try
						{
							(double, double, double, double)[] regions = new (double, double, double, double)[1] { ((double)nativeBounds.X / key.Scale, (double)nativeBounds.Y / key.Scale, (double)nativeBounds.Width / key.Scale, (double)nativeBounds.Height / key.Scale) };
							if (DenseRasterP2Enabled)
							{
								key.Document.RenderRegionsWithMatrixIndexed(key.Page, 96.0 * key.Zoom * key.Scale, key.Rotation, key.Scale, regions, (int _, RenderedBitmap renderedBitmap2) =>
								{
									rendered = renderedBitmap2;
									return false;
								}, RecordSharpIndexStatistics, nativeCancellation, showExternalAnnotations: _annotationsVisible);
							}
							else
							{
								key.Document.RenderRegionsWithMatrix(key.Page, 96.0 * key.Zoom * key.Scale, key.Rotation, key.Scale, regions, (int _, RenderedBitmap renderedBitmap2) =>
								{
									rendered = renderedBitmap2;
									return false;
								}, showExternalAnnotations: _annotationsVisible);
							}
						}
						finally
						{
							nativeMs = stopwatch.Elapsed.TotalMilliseconds;
						}
					});
				}
				finally
				{
					_sharpNativeMs += nativeMs;
					batchNativeMs += nativeMs;
					_gate.Release();
				}
				if (rendered.Pixels != null)
				{
					_sharpRegionPixels += (long)rendered.Width * (long)rendered.Height;
				}
				if (!Current() || rendered.Pixels == null)
				{
					return;
				}
				SharpNativeRenderBounds sharpNativeRenderBounds = new SharpNativeRenderBounds((double)nativeBounds.X / key.Scale, (double)nativeBounds.Y / key.Scale, (double)nativeBounds.Width / key.Scale, (double)nativeBounds.Height / key.Scale);
				foreach (SharpCell item2 in group)
				{
					RenderedBitmap renderedBitmap = ExtractSharpCell(rendered, nativeBounds, item2);
					_sharpRegionCache.Put(SharpCacheKey(key, item2), renderedBitmap, sharpNativeRenderBounds);
					ready.Add(item2, (renderedBitmap, sharpNativeRenderBounds));
					PresentSharpCell(key, item2, renderedBitmap);
					MeasureSharpVisual(key, full: false);
				}
				if (!firstPiece)
				{
					firstPiece = true;
					_sharpFirstPieceCount++;
				}
				if (missing.Count != 0)
				{
					await Task.Delay(1, cancel.Token);
				}
			}
			if (!Current() || ready.Count != cells.Count)
			{
				return;
			}
			List<SharpNativeChunk> list = new List<SharpNativeChunk>(cells.Count);
			foreach (SharpCell cell2 in cells)
			{
				list.Add(new SharpNativeChunk(new Rect((double)cell2.X / key.Scale, (double)cell2.Y / key.Scale, (double)cell2.Width / key.Scale, (double)cell2.Height / key.Scale), ready[cell2].Bitmap, ready[cell2].NativeRenderBounds));
			}
			_sharpPresentedKey = key;
			_sharpPresentedBounds = bounds;
			_sharpRenderCount++;
			_sharpNativeKey = key;
			_sharpNativeChunks = list;
			_sharpCompletedBatches++;
			DeferBackgroundRaster();
			FinishInitialPdfView(key.Document);
			_lastSharpBatchMs = batchNativeMs;
			MeasureSharpVisual(key, full: true);
			complete = true;
			if (CurrentPageHasMultiplyFill())
			{
				RebuildAnnotLayer(includeDraft: false, refreshPanels: false);
			}
			else
			{
				InvalidateMultiplyPresentation();
			}
			CompleteContentTextCommitPresentation(key.Document);
		}
		catch (OperationCanceledException) when (cancel.IsCancellationRequested)
		{
		}
		catch (Exception ex2)
		{
			Logger.Warn("当前比例清晰视口渲染失败：" + ex2.Message);
		}
		finally
		{
			_sharpInFlight--;
			if (!complete && !Current())
			{
				_sharpStaleBatches++;
			}
			if (generation == _sharpGeneration)
			{
				_sharpPendingKey = null;
			}
			if (_sharpRenderCancel == cancel)
			{
				_sharpRenderCancel = null;
			}
			cancel.Dispose();
		}
		bool Current()
		{
			if (!cancel.IsCancellationRequested && generation == _sharpGeneration && !_shutdownRequested && !key.Document.IsDisposed && key.Document == _doc && key.Page == _page && key.Version == key.Document.ContentVersion && key.Rotation == _rotation && key.Zoom == _zoom && key.DisableLineWeights == key.Document.DisableLineWeights && IsPageRasterBatchCurrent(key.RasterGeneration, key.Scale))
			{
				return !_overlayOn;
			}
			return false;
		}
	}

	private Task EnsureBaselineSharpPageAsync()
	{
		SharpPageKey sharpPageKey = CurrentSharpPageKey();
		if (sharpPageKey == null || !double.IsFinite(sharpPageKey.Scale) || sharpPageKey.Scale <= 0.0)
		{
			return Task.CompletedTask;
		}
		Rect inner = VisiblePageRectangle();
		_fillVw = Scroller.ViewportWidth;
		_fillVh = Scroller.ViewportHeight;
		if (inner.Width <= 0.0 || inner.Height <= 0.0)
		{
			return Task.CompletedTask;
		}
		if (sharpPageKey == _sharpPresentedKey && SharpBoundsCover(_sharpPresentedBounds, inner))
		{
			return Task.CompletedTask;
		}
		if (sharpPageKey == _sharpPendingKey && SharpBoundsCover(_sharpPendingBounds, inner))
		{
			return _sharpRenderTask;
		}
		double scale = sharpPageKey.Scale;
		double num = Math.Floor(Math.Max(0.0, inner.Left * scale - 64.0));
		double num2 = Math.Floor(Math.Max(0.0, inner.Top * scale - 64.0));
		double num3 = Math.Ceiling(Math.Min(ContentHost.Width * scale, inner.Right * scale + 64.0));
		double num4 = Math.Ceiling(Math.Min(ContentHost.Height * scale, inner.Bottom * scale + 64.0));
		double num5 = num3 - num;
		double num6 = num4 - num2;
		if (!double.IsFinite(num + num2 + num5 + num6) || num5 <= 0.0 || num6 <= 0.0 || num5 * num6 > 32000000.0)
		{
			return Task.CompletedTask;
		}
		Rect rect = new Rect(num / scale, num2 / scale, num5 / scale, num6 / scale);
		List<(double, double, double, double)> list = new List<(double, double, double, double)>();
		for (double num7 = num2; num7 < num4; num7 += 2048.0)
		{
			for (double num8 = num; num8 < num3; num8 += 2048.0)
			{
				list.Add((num8 / scale, num7 / scale, Math.Min(2048.0, num3 - num8) / scale, Math.Min(2048.0, num4 - num7) / scale));
			}
		}
		int generation = ++_sharpGeneration;
		_sharpPendingKey = sharpPageKey;
		_sharpPendingBounds = rect;
		_sharpRequestCount++;
		return _sharpRenderTask = RenderBaselineSharpPageAsync(sharpPageKey, generation, rect, list);
	}

	private async Task RenderBaselineSharpPageAsync(SharpPageKey key, int generation, Rect bounds, List<(double DipX, double DipY, double DipW, double DipH)> regions)
	{
		_sharpInFlight++;
		try
		{
			List<(int Index, RenderedBitmap Bitmap)> output = new List<(int, RenderedBitmap)>();
			Stopwatch wait = Stopwatch.StartNew();
			await _gate.WaitAsync();
			_sharpGateWaitMs += wait.Elapsed.TotalMilliseconds;
			try
			{
				if (!Current())
				{
					return;
				}
				double nativeMs = 0.0;
				try
				{
					await Task.Run(() =>
					{
						Stopwatch stopwatch = Stopwatch.StartNew();
						try
						{
							key.Document.RenderRegionsWithMatrix(key.Page, 96.0 * key.Zoom * key.Scale, key.Rotation, key.Scale, regions, (int index, RenderedBitmap bitmap) =>
							{
								_sharpRegionCalls++;
								_sharpRegionPixels += (long)bitmap.Width * (long)bitmap.Height;
								if (!Current())
								{
									return false;
								}
								output.Add((index, bitmap));
								return true;
							}, showExternalAnnotations: _annotationsVisible);
						}
						finally
						{
							nativeMs = stopwatch.Elapsed.TotalMilliseconds;
						}
					});
				}
				finally
				{
					_sharpNativeMs += nativeMs;
				}
			}
			finally
			{
				_gate.Release();
			}
			if (!Current() || output.Count != regions.Count)
			{
				return;
			}
			SharpPageLayer.Children.Clear();
			List<SharpNativeChunk> list = new List<SharpNativeChunk>(output.Count);
			foreach (var item3 in output)
			{
				int item = item3.Index;
				RenderedBitmap item2 = item3.Bitmap;
				(double, double, double, double) tuple = regions[item];
				WriteableBitmap writeableBitmap = new WriteableBitmap(item2.Width, item2.Height);
				PixelWriter.Copy(writeableBitmap, item2.Pixels);
				Microsoft.UI.Xaml.Controls.Image image = new Microsoft.UI.Xaml.Controls.Image
				{
					Source = writeableBitmap,
					Width = (double)item2.Width / key.Scale,
					Height = (double)item2.Height / key.Scale,
					Stretch = Stretch.Fill,
					UseLayoutRounding = false,
					IsHitTestVisible = false
				};
				Canvas.SetLeft(image, tuple.Item1);
				Canvas.SetTop(image, tuple.Item2);
				SharpPageLayer.Children.Add(image);
				list.Add(new SharpNativeChunk(new Rect(tuple.Item1, tuple.Item2, (double)item2.Width / key.Scale, (double)item2.Height / key.Scale), item2, new SharpNativeRenderBounds(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4)));
			}
			_sharpPresentedKey = key;
			_sharpPresentedBounds = bounds;
			_sharpRenderCount++;
			_sharpNativeKey = key;
			_sharpNativeChunks = list;
			_sharpFirstPieceCount++;
			_sharpCompletedBatches++;
			DeferBackgroundRaster();
			FinishInitialPdfView(key.Document);
			if (CurrentPageHasMultiplyFill())
			{
				RebuildAnnotLayer(includeDraft: false, refreshPanels: false);
			}
			else
			{
				InvalidateMultiplyPresentation();
			}
			CompleteContentTextCommitPresentation(key.Document);
		}
		catch (Exception ex)
		{
			Logger.Warn("当前比例清晰视口渲染失败：" + ex.Message);
		}
		finally
		{
			_sharpInFlight--;
			if (generation == _sharpGeneration)
			{
				_sharpPendingKey = null;
			}
		}
		bool Current()
		{
			if (generation == _sharpGeneration && !_shutdownRequested && !key.Document.IsDisposed && key.Document == _doc && key.Page == _page && key.Version == key.Document.ContentVersion && key.Rotation == _rotation && key.Zoom == _zoom && key.DisableLineWeights == key.Document.DisableLineWeights && IsPageRasterBatchCurrent(key.RasterGeneration, key.Scale))
			{
				return !_overlayOn;
			}
			return false;
		}
	}
}
