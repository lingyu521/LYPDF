using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed class ZoomTiming
	{
		public long Input;
		public long Work;
		public long First;
		public long Full;
		public long FirstFrame;
		public long FullFrame;
		public long FirstInput;
		public int InputCount;
		public double ExpectedZoom;
		public PdfDocument Document = null!;

		public bool IsFor(SharpPageKey key) =>
			Input != 0 && key.Document == Document && key.Zoom == ExpectedZoom;
	}

	private ZoomTiming? _zoomTiming;

	private void MeasureWheelInput(double targetZoom)
	{
		if (_zoomTiming is { } timing && _doc == timing.Document)
		{
			long stamp = Stopwatch.GetTimestamp();
			if (timing.InputCount++ == 0)
			{
				timing.FirstInput = stamp;
			}
			if (targetZoom == timing.ExpectedZoom)
			{
				timing.Input = stamp;
			}
		}
	}

	private void MeasureSharpWork(SharpPageKey key)
	{
		ReadingSpeedProbe.Mark("sharpWork");
		if (_zoomTiming is { Work: 0 } timing && timing.IsFor(key))
		{
			timing.Work = Stopwatch.GetTimestamp();
		}
	}

	private void MeasureSharpVisual(SharpPageKey key, bool full)
	{
		if (full) ReadingSpeedProbe.Mark("sharpReady");
		if (_zoomTiming is { } timing && timing.IsFor(key))
		{
			long stamp = Stopwatch.GetTimestamp();
			if (timing.First == 0)
			{
				timing.First = stamp;
			}
			if (full)
			{
				timing.Full = stamp;
			}
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProbeScreenPoint
	{
		public int X;
		public int Y;
	}

	[DllImport("user32.dll", EntryPoint = "ClientToScreen", SetLastError = true)]
	private static extern bool ProbeClientToScreen(nint window, ref ProbeScreenPoint point);

	[DllImport("user32.dll", EntryPoint = "GetCursorPos")]
	private static extern bool ProbeGetCursorPos(out ProbeScreenPoint point);

	[DllImport("user32.dll", EntryPoint = "SetCursorPos")]
	private static extern bool ProbeSetCursorPos(int x, int y);

	[DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
	private static extern nint ProbeWindowFromPoint(ProbeScreenPoint point);

	[DllImport("user32.dll", EntryPoint = "GetAncestor")]
	private static extern nint ProbeGetAncestor(nint window, uint flags);

	[DllImport("user32.dll", EntryPoint = "mouse_event")]
	private static extern void ProbeMouseEvent(uint flags, uint x, uint y, uint data, nuint extraInfo);

	private async Task InjectZoomWheelAsync(ZoomTiming timing)
	{
		nint window = WindowNative.GetWindowHandle(this);
		RegionCheck(GetForegroundWindow() == window, "zoom probe window must be in the foreground");
		double scale = Scroller.XamlRoot.RasterizationScale;
		Point dip = Scroller.TransformToVisual(null).TransformPoint(new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2));
		var target = new ProbeScreenPoint { X = (int)Math.Round(dip.X * scale), Y = (int)Math.Round(dip.Y * scale) };
		RegionCheck(ProbeClientToScreen(window, ref target) && ProbeGetAncestor(ProbeWindowFromPoint(target), 2) == window,
			"wheel anchor must be on the test window");
		RegionCheck(ProbeGetCursorPos(out var original), "read cursor position");
		int count = timing.InputCount;
		try
		{
			RegionCheck(ProbeSetCursorPos(target.X, target.Y), "move cursor to test viewport");
			ProbeMouseEvent(0x0800, 0, 0, 120, 0);
			await WaitForZoomProbeAsync(() => timing.InputCount > count, "WinUI pointer wheel routed to reading viewport", 2);
		}
		finally
		{
			if (ProbeGetCursorPos(out var current) && current.X == target.X && current.Y == target.Y)
			{
				ProbeSetCursorPos(original.X, original.Y);
			}
		}
	}

	private async Task WaitForZoomProbeAsync(Func<bool> condition, string label, int seconds = 18)
	{
		long start = Stopwatch.GetTimestamp();
		while (!condition())
		{
			if (Stopwatch.GetElapsedTime(start).TotalSeconds > seconds)
			{
				throw new TimeoutException(label + " " + DiagOneLine());
			}
			await Task.Delay(12);
		}
	}

	private async Task RunZoomLatencyProbeAsync(string directory)
	{
		string output = Path.Combine(directory, "zoom-latency.json");
		var entries = new List<object>();
		try
		{
			string[] drawings = Directory.GetFiles(directory, "*.pdf").OrderBy(path => path, StringComparer.Ordinal).ToArray();
			RegionCheck(drawings.Length == 4, "four zoom fixtures");
			bool quick = Environment.GetEnvironmentVariable("LYPDF_ZOOM_LATENCY_QUICK") == "1";
			int burstDelay = int.TryParse(Environment.GetEnvironmentVariable("LYPDF_ZOOM_LATENCY_BURST_DELAY"), out int delay) ? Math.Clamp(delay, 0, 1000) : 35;
			BringToFront();
			await Task.Delay(150);
			nint window = WindowNative.GetWindowHandle(this);
			foreach (string drawing in drawings)
			{
				RegionCheck(await OpenPdfAsync(drawing), "zoom fixture opens");
				SetCursorMode(CursorMode.Select);
				SetContinuousReading(value: false);
				PdfDocument doc = _doc!;
				int repetitions = quick ? 1 : 7;
				for (int iteration = 0; iteration < repetitions + (quick ? 1 : 3); iteration++)
				{
					bool burst = iteration >= repetitions;
					SetZoom(1.0);
					ScheduleRender(0);
					await WaitForZoomProbeAsync(() => _pageRenderTask.IsCompleted && !_pendingRender, "initial 100% render");
					Scroller.ChangeView(Scroller.ScrollableWidth / 2, Scroller.ScrollableHeight / 2, null, disableAnimation: true);
					await Task.Delay(85);
					await WaitForZoomProbeAsync(() => SharpPageHasCurrentCoverage(VisiblePageRectangle()) && _sharpInFlight == 0 && _tilesInFlight == 0, "initial viewport settled");
					_sharpRegionCache.Clear();
					_tileCache.Clear();
					var timing = new ZoomTiming { ExpectedZoom = burst ? 1.5 : 1.25, Document = doc };
					_zoomTiming = timing;
					double gate0 = _sharpGateWaitMs;
					double native0 = _sharpNativeMs;
					long calls0 = _sharpRegionCalls;
					long render0 = _renderCount;
					long stale0 = _sharpStaleBatches;
					double viewportWidth = Scroller.ViewportWidth;
					double viewportHeight = Scroller.ViewportHeight;
					double scale = Scroller.XamlRoot.RasterizationScale;
					void OnFrame(object? sender, object args)
					{
						long stamp = Stopwatch.GetTimestamp();
						if (timing.First != 0 && timing.FirstFrame == 0)
						{
							timing.FirstFrame = stamp;
						}
						if (timing.Full != 0 && timing.FullFrame == 0 && SharpPageHasCurrentCoverage(VisiblePageRectangle()))
						{
							timing.FullFrame = stamp;
						}
					}

					CompositionTarget.Rendering += OnFrame;
					try
					{
						await InjectZoomWheelAsync(timing);
						if (burst)
						{
							await Task.Delay(burstDelay);
							await InjectZoomWheelAsync(timing);
						}
						await WaitForZoomProbeAsync(() => timing.FullFrame != 0 && SharpPageHasCurrentCoverage(VisiblePageRectangle()), "target visible sharp");
						RegionCheck(_zoom == timing.ExpectedZoom && timing.FirstFrame >= timing.First && timing.FullFrame >= timing.Full
							&& GetForegroundWindow() == window, "foreground, requested zoom and frame timings");
						RegionCheck(timing.Work >= timing.Input && timing.First >= timing.Work && timing.Full >= timing.First, "ordered zoom timestamps");
						using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
						var visible = VisiblePageRectangle();
						foreach (var cell in SharpVisibleCells(CurrentSharpPageKey()!, visible))
						{
							RegionCheck(_sharpVisibleCellSources.TryGetValue(cell, out var pixels), "visible cell has pixels");
							hash.AppendData(pixels!);
						}
						entries.Add(new
						{
							drawing = Path.GetFileName(drawing), trial = iteration, scenario = burst ? "burst" : "notch",
							targetZoom = timing.ExpectedZoom, viewportWidth, viewportHeight, scale, x = visible.X, y = visible.Y,
							width = visible.Width, height = visible.Height,
							dispatchMs = Elapsed(timing.Input, timing.Work), firstReadyMs = Elapsed(timing.Input, timing.First),
							fullReadyMs = Elapsed(timing.Input, timing.Full), firstFrameMs = Elapsed(timing.Input, timing.FirstFrame),
							fullFrameMs = Elapsed(timing.Input, timing.FullFrame), fullFromFirstInputMs = Elapsed(timing.FirstInput, timing.FullFrame),
							gateMs = _sharpGateWaitMs - gate0, nativeMs = _sharpNativeMs - native0,
							regionCalls = _sharpRegionCalls - calls0, pageRequests = _renderCount - render0,
							staleBatches = _sharpStaleBatches - stale0, pixelSha256 = Convert.ToHexString(hash.GetHashAndReset())
						});
					}
					finally
					{
						CompositionTarget.Rendering -= OnFrame;
						_zoomTiming = null;
					}
				}
				await CloseCurrentFileAsync();
			}
			await ShutdownDocumentsAsync();
			File.WriteAllText(output, JsonSerializer.Serialize(new { Passed = true, entries }));
			Environment.Exit(0);
		}
		catch (Exception exception)
		{
			File.WriteAllText(output, JsonSerializer.Serialize(new { Passed = false, Error = exception.ToString(), entries }));
			Environment.Exit(1);
		}
	}

	private static double Elapsed(long first, long last) => Stopwatch.GetElapsedTime(first, last).TotalMilliseconds;
}
