using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const long MemoryProbeMebibyte = 1024L * 1024;
	[DllImport("user32.dll", EntryPoint = "GetGuiResources")]
	private static extern uint TabProbeGuiResources(nint process, uint kind);
	private Action<Exception>? _reportTabOpenFailure;
	private sealed record MemorySample(
		int Cycle, string Phase, double Seconds, int Tabs, long PrivateBytes,
		long WorkingSet, long PeakWorkingSet, long ManagedBytes, int Handles, long SharpCacheBytes, int TileEntries,
		int TileReservations, int TilesInFlight, int GateCount, bool PendingRender,
		int TabVisualsCreated, uint GdiObjects, uint UserObjects, long ManagedCommittedBytes);

	private async Task RunTabMemoryProbeAsync(string directory, int minutes)
	{
		string result = Path.Combine(directory, "tab-memory.json");
		string sampled = Path.Combine(directory, "tab-memory-samples.jsonl");
		var watch = Stopwatch.StartNew();
		using Process process = Process.GetCurrentProcess();
		var closedSamples = new List<MemorySample>();
		var closedSessions = new List<WeakReference<TabSession>>();
		var closedDocuments = new List<WeakReference<PdfDocument>>();
		int documentsDisposed = 0;
		int switches = 0;
		int zooms = 0;
		int queuedCancellations = 0;
		int nativeDrawCancellations = 0;
		int cycles = 0;
		int peakTabs = 0;
		int interruptedBatchDraws = 0;
		int rowsObserved = 0, swatchesObserved = 0, detachedImages = 0;
		DispatcherQueueTimer? sampler = null;
		Exception? samplerFailure = null;
		Exception? lastOpenFailure = null;
		_reportTabOpenFailure = error => lastOpenFailure = error;
		try
		{
			string[] fixtures = Directory.GetFiles(directory, "*.pdf").OrderBy(path => path, StringComparer.Ordinal).ToArray();
			RegionCheck(int.TryParse(Environment.GetEnvironmentVariable("LYPDF_TAB_MEMORY_FIXTURE_COUNT"), out int expected) &&
				expected is >= 12 and <= TabBook.MaxTabs && fixtures.Length == expected, "at least twelve engineering drawing copies");
			double viewportWidth = Scroller.ViewportWidth;
			double viewportHeight = Scroller.ViewportHeight;
			double dpi = Scroller.XamlRoot.RasterizationScale * 96;
			RegionCheck(viewportWidth > 0 && viewportHeight > 0 && dpi >= 96, "actual window viewport and DPI are available");

			Sample("first-open");
			sampler = DispatcherQueue.CreateTimer();
			sampler.Interval = TimeSpan.FromSeconds(5);
			sampler.IsRepeating = true;
			sampler.Tick += (_, _) =>
			{
				try { Sample("periodic"); }
				catch (Exception error) { samplerFailure = error; sampler.Stop(); }
			};
			sampler.Start();
			// Three identical warm-up cycles fill the normal pools before measuring retention.
			for (; cycles < 3; ++cycles)
			{
				await ExerciseTabsAsync();
				await Task.Delay(TimeSpan.FromSeconds(2));
				Sample("warm-closed");
			}
			var measured = Stopwatch.StartNew();
			do
			{
				await ExerciseTabsAsync();
				await Task.Delay(TimeSpan.FromSeconds(3));
				closedSamples.Add(Sample("idle-closed"));
				cycles++;
				if (samplerFailure != null) throw new IOException("Periodic resource sampling failed.", samplerFailure);
			}
			while (measured.Elapsed < TimeSpan.FromMinutes(minutes));

			measured.Stop();
			await ShutdownDocumentsAsync().WaitAsync(TimeSpan.FromSeconds(20));
			sampler.Stop();
			RegionCheck(_gate.CurrentCount == 1 && _pageRenderTask.IsCompleted && _sharpRenderTask.IsCompleted &&
				_tilesInFlight == 0 && _tileRasterReservations.Count == 0 && !_pendingRender,
				"render queues are drained and PDFium gate is available after shutdown");
			RegionCheck(queuedCancellations >= cycles && nativeDrawCancellations > 0, "queued and active native drawing cancellation exercised");
			Sample("shutdown-idle");
			// Keep natural process samples. One final collection shows how much was managed garbage.
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
			MemorySample final = Sample("shutdown-after-gc");
			int window = Math.Min(3, closedSamples.Count / 2);
			RegionCheck(window >= 1, "multiple measured closing cycles completed");
			long firstPrivate = Median(closedSamples.Take(window).Select(sample => sample.PrivateBytes));
			long lastPrivate = Median(closedSamples.TakeLast(window).Select(sample => sample.PrivateBytes));
			long firstHandles = Median(closedSamples.Take(window).Select(sample => (long)sample.Handles));
			long lastHandles = Median(closedSamples.TakeLast(window).Select(sample => (long)sample.Handles));
			const long privateBudget = 128 * MemoryProbeMebibyte;
			const int handleBudget = 48;
			bool passed = lastPrivate - firstPrivate <= privateBudget &&
				final.PrivateBytes - firstPrivate <= privateBudget && lastHandles - firstHandles <= handleBudget;
			File.WriteAllText(result, JsonSerializer.Serialize(new
			{
				Passed = passed, RequestedMinutes = minutes, MeasuredSeconds = measured.Elapsed.TotalSeconds,
				TotalSeconds = watch.Elapsed.TotalSeconds, WarmupCycles = 3, MeasuredCycles = closedSamples.Count,
				PeakTabs = peakTabs, DrawingsDisposed = documentsDisposed, TabSwitches = switches, ZoomRequests = zooms,
				QueuedCancellations = queuedCancellations, NativeDrawCancellations = nativeDrawCancellations,
				PeriodicSampleSeconds = 5, Final = final,
				ViewportWidth = viewportWidth, ViewportHeight = viewportHeight, Dpi = dpi, MedianWindowSize = window,
				FirstClosedPrivateBytes = firstPrivate, LastClosedPrivateBytes = lastPrivate, FinalPrivateBytes = final.PrivateBytes,
				PeakWorkingSet = final.PeakWorkingSet, FirstClosedHandles = firstHandles, LastClosedHandles = lastHandles,
				AllowedClosedPrivateGrowth = privateBudget, AllowedClosedHandleGrowth = handleBudget,
				AnnotationRowsObserved = rowsObserved, MaterializedSwatchesObserved = swatchesObserved,
				DetachedAnnotationImages = detachedImages, InterruptedBatchDraws = interruptedBatchDraws,
				AllDocumentsDisposed = true, GateReleased = true,
				RetainedSessions = closedSessions.Count(r => r.TryGetTarget(out _)),
				RetainedDocuments = closedDocuments.Count(r => r.TryGetTarget(out _))
			}, new JsonSerializerOptions { WriteIndented = true }));
			Environment.Exit(passed ? 0 : 1);

			async Task ExerciseTabsAsync()
			{
				int visualsBefore = _tabVisualsCreated;
				foreach (string fixture in fixtures)
				{
					lastOpenFailure = null;
					if (!await OpenPdfAsync(fixture).WaitAsync(TimeSpan.FromSeconds(40)))
					{
						Sample("open-failed");
						throw new InvalidOperationException("Open " + Path.GetFileName(fixture) + " failed: " + TxtStatus.Text,
							lastOpenFailure);
					}
					if (_annotationVisualScene is { } scene)
					{
						int captured = scene.Objects.Values.Sum(elements => elements.Length) + scene.GroupSelection.Length;
						RegionCheck(captured == AnnotLayer.Children.Count && _appendedAnnotationElements == null,
							$"all annotation elements registered after open ({captured}/{AnnotLayer.Children.Count})");
					}
				}
				TabSession[] sessions = _book.Sessions.ToArray();
				RegionCheck(sessions.Length == fixtures.Length, "all tabs are open");
				peakTabs = Math.Max(peakTabs, sessions.Length);
				for (int index = 0; index < sessions.Length; ++index)
				{
					TabSession session = sessions[index];
					int expectedPage = session.CurrentPage;
					await ActivateSessionAsync(session).WaitAsync(TimeSpan.FromSeconds(35));
					RegionCheck(_book.Active == session && _viewSession == session, "selected tab owns the view");
					RegionCheck(_tabHosts.Count == sessions.Length && _tabHosts[index].Session == session &&
						_tabHosts[index].Host.Tag is true && _tabHosts.Count(x => x.Host.Tag is true) == 1 &&
						TabStrip.Children[index] == _tabHosts[index].Host, "exactly one active tab in document order");
					if (cycles == 0)
					{
						var close = ReaderXaml.Element<Button>(_tabHosts[index].Host, "TabClose");
						RegionCheck(close.Content is PathIcon { Data: not null }, "the authored tab close icon is loaded");
					}
					SetZoom((index + cycles) % 2 == 0 ? 1.25 : 2.0);
					ScheduleRender(0);
					++zooms;
					try
					{
						await WaitForZoomProbeAsync(() =>
							_book.Active == session && _viewSession == session && _doc == session.Doc && _page == expectedPage &&
							_ownedBaseRaster?.Key.Document == session.Doc &&
							SharpPageHasCurrentCoverage(VisiblePageRectangle()), "the active drawing has a current sharp viewport");
					}
					catch (TimeoutException)
					{
						var key = CurrentSharpPageKey();
						var visible = VisiblePageRectangle();
						File.WriteAllText(Path.Combine(directory, "viewport-timeout.json"), JsonSerializer.Serialize(new
						{
							cycles, index, expectedPage, page = _page, zoom = _zoom, continuous = _continuousReading,
							active = _book.Active == session, view = _viewSession == session, document = _doc == session.Doc,
							ownedBase = _ownedBaseRaster?.Key.Document == session.Doc,
							presented = key == _sharpPresentedKey, native = key == _sharpNativeKey,
							chunks = _sharpNativeChunks.Count, pending = _pendingRender,
							viewport = new[] { visible.X, visible.Y, visible.Width, visible.Height },
							coverage = new[] { _sharpPresentedBounds.X, _sharpPresentedBounds.Y, _sharpPresentedBounds.Width, _sharpPresentedBounds.Height },
							covered = SharpPageHasCurrentCoverage(visible)
						}));
						throw;
					}
					++switches;
				}
				rowsObserved += _allAnnotationRows.Count;
				swatchesObserved += _allAnnotationRows.Count(row => row.HasMaterializedSwatch);
				Sample("open-rendered");
				await CancelDuringSwitchAsync(sessions[0], sessions[1]);
				RegionCheck(_tabVisualsCreated - visualsBefore <= fixtures.Length, "reused live tab controls during activation");
				var documents = sessions.Select(session => session.Doc!).ToArray();
				closedSessions.AddRange(sessions.Select(s => new WeakReference<TabSession>(s)));
				closedDocuments.AddRange(documents.Select(d => new WeakReference<PdfDocument>(d)));
				int beforeClose = _tabActivationGeneration;
				var pending = _pendingRender ? _pageRenderCancellation?.Token : null;
				Task closing = CloseAllAsync();
				if (pending?.IsCancellationRequested == true) interruptedBatchDraws++;
				await closing.WaitAsync(TimeSpan.FromSeconds(40));
				RegionCheck(_tabActivationGeneration - beforeClose <= 1, "bulk close never activates intermediate drawings");
				await _pageRenderTask.WaitAsync(TimeSpan.FromSeconds(30));
				await _sharpRenderTask.WaitAsync(TimeSpan.FromSeconds(30));
				RegionCheck(_book.Count == 0 && _tabHosts.Count == 0 && documents.All(document => document.IsDisposed),
					"every closed tab visual and document was released");
				RegionCheck(_annotationRows.Count == 0 && _allAnnotationRows.Count == 0 &&
					_annotationRowExternalItems is not { Count: > 0 } && _annotationVisualScene == null && _annotationPaneViewport == null &&
					(_annotationRowSession == null || _annotationRowSession == EmptySession),
					"closing all tabs leaves no bound annotation rows, external rows or image scene");
				RegionCheck(sessions.All(s => s.AnnotsByPage.Count == 0 && s.Undo.UndoCount == 0) &&
					_snapshotRasterCache.Count == 0, "closed tabs release image payloads and undo history");
				RegionCheck(_vectorDocuments.Count == 0 && _snapshotTiles.Count == 0 && _snapshotTileComposites.Count == 0 &&
					_vectorSnapshotCache.Count == 0 && _backdropSrc == null && _backdropBuf == null && _lastMulSource == null &&
					_mulBdBmp == null && _mulBdPixels == null && !_mulBdPending,
					"last tab released all vector preview documents, tiles and multiply surfaces");
				RegionCheck(_doc == null && _viewSession == null && PageImage.Source == null &&
					SharpPageLayer.Children.Count == 0 && _tileRasterReservations.Count == 0 &&
					_ownedBaseRaster == null && _sharpCacheBytes == 0 && _tileCache.Count == 0,
					"closed tabs leave no pages, raster ownership or cached tiles");
				documentsDisposed += documents.Length;
			}

			async Task CancelDuringSwitchAsync(TabSession target, TabSession next)
			{
				// The last zoomed tab is leaving. Only keep old controls through this switch.
				var images = _annotationVisualScene?.Objects.Values.SelectMany(elements => elements)
					.OfType<Image>().Where(image => image.Source != null).ToArray() ?? [];
				await ActivateSessionAsync(target);
				RegionCheck(images.All(image => image.Source == null), "retired annotation images release their sources on switch");
				detachedImages += images.Length;
				images = [];
				++switches;
				RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "acquire the serial gate for the queued drawing");
				try
				{
					SetZoom(2.15);
					ScheduleRender(0);
					++zooms;
					Task queued = _pageRenderTask;
					var token = PageRenderToken;
					RegionCheck(!queued.IsCompleted, "a render is waiting for the serial gate");
					await ActivateSessionAsync(next);
					++switches;
					await queued.WaitAsync(TimeSpan.FromSeconds(8));
					RegionCheck(token.IsCancellationRequested && queued.IsCompletedSuccessfully, "the previous queued request was cancelled");
					++queuedCancellations;
				}
				finally { _gate.Release(); }

				await ActivateSessionAsync(target);
				++switches;
				long before = _sharpRegionCalls;
				SetZoom(2.37);
				ScheduleRender(0);
				++zooms;
				Task active = _pageRenderTask;
				var activeToken = PageRenderToken;
				var deadline = Stopwatch.StartNew();
				while (_sharpRegionCalls == before && !active.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(12))
					await Task.Delay(3);
				if (_sharpRegionCalls > before && !active.IsCompleted && !_sharpRenderTask.IsCompleted && _gate.CurrentCount == 0)
				{
					await ActivateSessionAsync(next);
					++switches;
					await active.WaitAsync(TimeSpan.FromSeconds(20));
					RegionCheck(activeToken.IsCancellationRequested && active.IsCompletedSuccessfully, "the in-flight drawing was cancelled");
					++nativeDrawCancellations;
				}
			}

			MemorySample Sample(string phase)
			{
				process.Refresh();
				var sample = new MemorySample(cycles, phase, watch.Elapsed.TotalSeconds, _book.Count,
					process.PrivateMemorySize64, process.WorkingSet64, process.PeakWorkingSet64,
					GC.GetTotalMemory(false), process.HandleCount, _sharpCacheBytes, _tileCache.Count,
					_tileRasterReservations.Count, _tilesInFlight, _gate.CurrentCount, _pendingRender,
					_tabVisualsCreated, TabProbeGuiResources(process.Handle, 0), TabProbeGuiResources(process.Handle, 1),
					GC.GetGCMemoryInfo().TotalCommittedBytes);
				File.AppendAllText(sampled, JsonSerializer.Serialize(sample) + Environment.NewLine);
				return sample;
			}

			static long Median(IEnumerable<long> values)
			{
				long[] ordered = values.Order().ToArray();
				return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
			}
		}
		catch (Exception error)
		{
			sampler?.Stop();
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, TotalSeconds = watch.Elapsed.TotalSeconds,
				Error = error.ToString(), OpenErrorType = lastOpenFailure?.GetType().FullName,
				OpenHResult = lastOpenFailure?.HResult.ToString("X8"), Cycle = cycles, Tabs = _book.Count }));
			Environment.Exit(1);
		}
	}
}
