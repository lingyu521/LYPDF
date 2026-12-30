// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace PdfViewer.WinUI;

// Enabled only by the isolated zoom self-test. No input injection, user paths or persistent telemetry.
internal static class ReadingSpeedProbe
{
	internal static long Launch;
	internal static ConcurrentDictionary<string, long>? Steps;

	internal static void Start()
	{
		if (Environment.GetEnvironmentVariable("LYPDF_READING_SPEED") != "1") return;
		long now = Stopwatch.GetTimestamp();
		if (!long.TryParse(Environment.GetEnvironmentVariable("LYPDF_READING_START"), out Launch) ||
			Launch <= 0 || Launch > now || Stopwatch.GetElapsedTime(Launch, now).TotalSeconds > 60)
			Launch = now;
		Steps = new();
		Mark("main");
	}

	internal static void Mark(string name) => Steps?.TryAdd(name, Stopwatch.GetTimestamp());
}

public sealed partial class MainWindow
{
	private long _openingSharpFrame;

	private void ObserveFirstSharpFrame(object? sender, object args)
	{
		if (_doc == null || _page != 0 || _anchorPending || _s.WaitingForFirstPage ||
			!SharpPageHasCurrentCoverage(VisiblePageRectangle()) || _annotationVisualScene == null) return;
		_openingSharpFrame = Stopwatch.GetTimestamp();
		CompositionTarget.Rendering -= ObserveFirstSharpFrame;
	}

	private async Task RunReadingSpeedProbeAsync(string directory)
	{
		var entries = new List<object>();
		string output = Path.Combine(directory, "reading-speed.json");
		object? firstView = null, reopenedView = null;
		try
		{
			await WaitForZoomProbeAsync(() => _openingSharpFrame > 0, "opening sharp frame", 40);
			var steps = ReadingSpeedProbe.Steps!.ToDictionary(s => s.Key, s => Elapsed(ReadingSpeedProbe.Launch, s.Value));
			double openMs = Elapsed(ReadingSpeedProbe.Launch, _openingSharpFrame);
			var opening = new { openMs, steps, runtime = Environment.Version.ToString(),
				uiFont = UiFonts.State.FontId, editorFontListLoaded = _contentEditFont?.ItemsSource != null, zoom = _zoom, _continuousReading, _sharpNativeMs, _sharpGateWaitMs,
				width = Scroller.ViewportWidth, height = Scroller.ViewportHeight, scale = _pageRasterScale,
				marks = AnnotsHere.Count, pages = _doc.PageCount, hash = Digest() };
			firstView = opening;
			ReadingSpeedProbe.Steps = null;
			File.WriteAllText(output, JsonSerializer.Serialize(new { Passed = false, opening, entries }));
			bool all = Environment.GetEnvironmentVariable("LYPDF_READING_ALL_PAGES") == "1";
			for (int index = 0; index < (all ? _doc.PageCount : 1); index++)
			{
				if (index != 0) GoToFitPage(index);
				await Settle(index);
				await Wheel("fit-in", 1);
				SetZoom(1.0);
				ScheduleRender(0);
				await Settle(index);
				_sharpRegionCache.Clear();
				_tileCache.Clear();
				await Wheel("in", 1);
				await Wheel("out", -1);
				await Wheel("burst-in", 1, 1, 1);
				await Wheel("burst-out", -1, -1);
				await Wheel("return", -1);
				await Wheel("repeat", 1);
			}
			// Also exercise File > Open from an existing reader. Release the first
			// session and all its native data so tab activation cannot count as open.
			string file = _s.FilePath!;
			var first = _doc;
			await CloseAllAsync().WaitAsync(TimeSpan.FromSeconds(25));
			await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(15));
			RegionCheck(_book.Count == 0 && first.IsDisposed, "fresh document required");
			var previousWarms = _fittedWarmCompleted;
			_fittedWarmStage = null;
			_openingSharpFrame = 0;
			CompositionTarget.Rendering += ObserveFirstSharpFrame;
			long start = Stopwatch.GetTimestamp();
			RegionCheck(await OpenPdfAsync(file), "reopen in running window");
			await WaitForZoomProbeAsync(() => _openingSharpFrame > 0, "reopened sharp frame", 40);
			double readerOpenMs = Elapsed(start, _openingSharpFrame);
			await Settle(0);
			reopenedView = new { readerOpenMs, zoom = _zoom, width = Scroller.ViewportWidth,
				height = Scroller.ViewportHeight, marks = AnnotsHere.Count, pages = _doc.PageCount, hash = Digest() };
			RegionCheck(_doc != first && _doc.PageCount == opening.pages && AnnotsHere.Count == opening.marks,
				"reopened document and mark count");
			// Measure the idle case separately from the immediate wheel series.
			long idleStart = Stopwatch.GetTimestamp();
			await Task.Delay(800);
			await Settle(0);
			await _fittedWarmTask.WaitAsync(TimeSpan.FromSeconds(10));
			var fitted = new { idleMs = Elapsed(idleStart, Stopwatch.GetTimestamp()), _autoFit, _autoFitWholePage, _zoom, _lastSharpBatchMs, _fittedWarmStage,
				completed = _fittedWarmCompleted - previousWarms, cache = _sharpCacheBytes,
				cw = ContentHost.Width, ch = ContentHost.Height,
				vw = Scroller.ViewportWidth, vh = Scroller.ViewportHeight };
			await Wheel("idle-fit-in", 1);
			var afterIdle = entries[^1];
			entries.RemoveAt(entries.Count - 1);
			await Settle(0);
			string idleHash = Digest();
			InvalidateSharpPage();
			_sharpRegionCache.Clear();
			await EnsureSharpPageAsync();
			RegionCheck(SharpPageHasCurrentCoverage(VisiblePageRectangle()) && Digest() == idleHash,
				"next stop matches fresh native draw");
			if (_zoom != opening.zoom)
			{
				// Toolbars can wrap differently after the first layout. Compare pixels at
				// the original physical zoom, outside the normal opening measurement.
				SetZoom(opening.zoom);
				ScheduleRender(0);
				await Settle(0);
			}
			RegionCheck(_zoom == opening.zoom && Digest() == opening.hash, "reopened first page matches");
			await ShutdownDocumentsAsync();
			File.WriteAllText(output, JsonSerializer.Serialize(new { Passed = true, opening, readerOpenMs, reopenedView, fitted, afterIdle, entries }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			CompositionTarget.Rendering -= ObserveFirstSharpFrame;
			File.WriteAllText(output, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), opening = firstView, reopenedView, entries }));
			Environment.Exit(1);
		}

		async Task Settle(int index)
		{
			await Task.Delay(220);
			await WaitForZoomProbeAsync(() => _page == index && !_anchorPending && !_pendingRender &&
				_sharpInFlight == 0 && SharpPageHasCurrentCoverage(VisiblePageRectangle()), "stable starting view", 30);
		}

		string Digest()
		{
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			var cells = SharpVisibleCells(CurrentSharpPageKey()!, VisiblePageRectangle());
			RegionCheck(cells.Count != 0, "nonempty visible area");
			foreach (var cell in cells)
			{
				RegionCheck(_sharpVisibleCellSources.TryGetValue(cell, out var pixels), "all visible cells are present");
				hash.AppendData(pixels!);
			}
			return Convert.ToHexString(hash.GetHashAndReset());
		}

		async Task Wheel(string scenario, params int[] notches)
		{
			var doc = _doc;
			int page = _page;
			double target = _zoom;
			foreach (int step in notches) target = ZoomStops.Next(target, step);
			var timing = new ZoomTiming { ExpectedZoom = target, Document = doc };
			long calls = _sharpRegionCalls, hits = _sharpCacheHits, stale = _sharpStaleBatches;
			double gate = _sharpGateWaitMs, native = _sharpNativeMs;
			var center = new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
			void Frame(object? sender, object args)
			{
				if (timing.FullFrame == 0 && timing.Full != 0 && !_anchorPending && _page == page &&
					_zoom == target && SharpPageHasCurrentCoverage(VisiblePageRectangle()))
					timing.FullFrame = Stopwatch.GetTimestamp();
			}
			_zoomTiming = timing;
			CompositionTarget.Rendering += Frame;
			try
			{
				var quiet = new List<int>();
				foreach (int delta in notches)
				{
					if (timing.InputCount != 0) await Task.Delay(35);
					RegionCheck(HandleReadingWheel(delta * 120, 0, center), "wheel handled");
					quiet.Add(_lastWheelQuietMs);
				}
				await WaitForZoomProbeAsync(() => timing.FullFrame != 0 && SharpPageHasCurrentCoverage(VisiblePageRectangle()),
					scenario + " fully sharp", 30);
				RegionCheck(timing.InputCount == notches.Length && timing.Input > 0 && timing.Work >= timing.Input &&
					timing.FullFrame >= timing.Full && _doc == doc && _page == page, "ordered frame and stable document");
				var rect = VisiblePageRectangle();
				entries.Add(new { page, scenario, quiet, target, x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height,
					dispatch = Elapsed(timing.Input, timing.Work), ready = Elapsed(timing.Input, timing.Full),
					frame = Elapsed(timing.Input, timing.FullFrame), gate = _sharpGateWaitMs - gate, native = _sharpNativeMs - native,
					hits = _sharpCacheHits - hits, calls = _sharpRegionCalls - calls, stale = _sharpStaleBatches - stale, hash = Digest() });
			}
			finally { CompositionTarget.Rendering -= Frame; _zoomTiming = null; }
			await Task.Delay(180);
		}
	}
}
