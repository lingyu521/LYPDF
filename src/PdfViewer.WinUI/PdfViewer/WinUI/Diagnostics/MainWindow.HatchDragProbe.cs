#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record HatchDragState(string Id, FillStyles Style, uint Foreground, uint Background,
		double Opacity, double Percent, bool Highlight, PdfPoint[] Points)
	{
		internal static HatchDragState Capture(AnnotSpec annotation) => new(annotation.Id, annotation.FillStyle,
			annotation.HatchColor, annotation.FillColor, annotation.FillOpacity, 100 * annotation.FillScaleRatio,
			annotation.IsFillHighlight, annotation.Pts.ToArray());

		internal bool MatchesStyle(AnnotSpec annotation) => Id == annotation.Id && Style == annotation.FillStyle &&
			Foreground == annotation.HatchColor && Background == annotation.FillColor && Highlight == annotation.IsFillHighlight &&
			Math.Abs(Opacity - annotation.FillOpacity) < 1E-5 && Math.Abs(Percent - 100 * annotation.FillScaleRatio) < .005;

		internal bool Matches(AnnotSpec annotation) => MatchesStyle(annotation) &&
			Points.Length == annotation.Pts.Count && Points.Zip(annotation.Pts).All(pair => Distance(pair.First, pair.Second) < .025);
	}

	private async Task RunHatchDragProbeAsync(string directory)
	{
		const int updateCount = 18;
		const int repeats = 3;
		var cases = new List<object>();
		string fixture = Path.Combine(directory, "hatch-drag-input.pdf");
		string evidence = Path.Combine(directory, "hatch-drag.json");
		string? originalSha256 = null;
		object? saved = null;
		bool expectIncremental = Environment.GetEnvironmentVariable("LYPDF_EXPECT_INCREMENTAL_HATCH_DRAG") == "1";
		bool explicitZoom = double.TryParse(Environment.GetEnvironmentVariable("LYPDF_HATCH_DRAG_ZOOM"),
			NumberStyles.Number, CultureInfo.InvariantCulture, out double requestedZoom) && requestedZoom is >= .25 and <= 8;
		try
		{
			RegionCheck(File.Exists(fixture) && string.Equals(Path.GetFullPath(_doc.FilePath), Path.GetFullPath(fixture),
				StringComparison.OrdinalIgnoreCase), "use the disposable Revu hatch PDF as the startup document");
			originalSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixture)));
			SetAnnotTool(null);
			SetCursorMode(CursorMode.Select);
			SetContinuousReading(false);
			if (_annotationDockBottom) SetBottomAnnotationOpen(false);
			SelectPanelTab(0);
			await SetContentSnapEnabledAsync(enabled: false);
			_gridSnapEnabled = false;
			GoToFitPage(0);
			await RegionWaitAsync(() => _page == 0 && AnnotsHere.Count >= 11 &&
				AnnotsHere.Any(annotation => annotation.FillStyle == FillStyles.StandardDots30 && InContentBox(ToDip(annotation.Pts[0]))),
				"display the supplied Revu hatch sample at fit-page scale");
			var marks = AnnotsHere.Where(annotation => annotation.Type == "rect" &&
				StandardHatchMatrixStyles.Contains(annotation.FillStyle)).ToArray();
			RegionCheck(marks.Length == 11 && marks.All(annotation => !annotation.Locked), "eleven editable Revu hatch rectangles");
			if (explicitZoom)
			{
				SetZoom(requestedZoom);
				await RegionWaitAsync(() => Math.Abs(_zoom - requestedZoom) < 1E-6,
					"apply the requested drag benchmark zoom");
			}
			await Task.Delay(400);
			var dots30 = marks.Single(annotation => annotation.FillStyle == FillStyles.StandardDots30);
			var weave = marks.Single(annotation => annotation.FillStyle == FillStyles.Weave);
			var dots = marks.Where(annotation => HatchLibrary.IsStandardDotPattern(annotation.FillStyle.ToString())).ToArray();
			await MeasureAsync("dots-30-resize", dots30, [dots30], GeomDrag.Resize);
			await MeasureAsync("dots-30-move", dots30, [dots30], GeomDrag.Move);
			await MeasureAsync("weave-move", weave, [weave], GeomDrag.Move);
			await MeasureAsync("three-dot-markups-move", dots30, dots, GeomDrag.Move);

			SelectAnnotationSet([dots30], dots30);
			var savedOrigin = GetHandlePoints(dots30)[4];
			CenterContentPoint(ToDip(savedOrigin));
			await Task.Delay(100);
			RegionCheck(TryBeginGeomDrag(ToDip(savedOrigin)) && _geomDrag == GeomDrag.Resize &&
				UpdateGeomDrag(ToDip(savedOrigin.Offset(12, 8))), "start resize used by save and reopen verification");
			EndGeomDrag(ToDip(savedOrigin.Offset(22, 15)));
			RegionCheck(Distance(GetHandlePoints(dots30)[4], savedOrigin.Offset(22, 15)) < .08,
				"saved resize takes the final release point");
			var expected = marks.Select(HatchDragState.Capture).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), "save the edited disposable PDF");
			using (await PdfiumGate.EnterAsync())
			{
				using var document = new PdfDocument(fixture);
				var reopened = AnnotPdfReader.Read(document)[0].Where(annotation =>
					StandardHatchMatrixStyles.Contains(annotation.FillStyle)).ToArray();
				RegionCheck(reopened.Length == expected.Length && reopened.Zip(expected).All(pair => pair.Second.Matches(pair.First)),
					"reopen preserves hatch order, identity, geometry, ratio, color and opacity");
			}
			saved = new { Passed = true, Markups = marks.Length, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixture))) };
			Record(true);
			Environment.Exit(0);

			async Task MeasureAsync(string name, AnnotSpec target, AnnotSpec[] selected, GeomDrag mode)
			{
				var selectedIds = selected.Select(annotation => annotation.Id).ToHashSet(StringComparer.Ordinal);
				var initial = marks.Select(HatchDragState.Capture).ToArray();
				var runs = new List<object>();
				for (int repeat = -1; repeat < repeats; repeat++)
				{
					SelectAnnotationSet(mode == GeomDrag.Resize || selected.Length > 1 ? selected : [], target);
					var origin = mode == GeomDrag.Resize ? GetHandlePoints(target)[4] :
						new PdfPoint(target.Pts.Average(point => point.X), target.Pts.Average(point => point.Y));
					CenterContentPoint(ToDip(origin));
					await Task.Delay(100);
					long pressed = Stopwatch.GetTimestamp();
					RegionCheck(TryBeginGeomDrag(ToDip(origin)) && _geomDrag == mode && _selSpec?.Id == target.Id,
						$"start normal geometry drag ({name})");
					double downMs = Stopwatch.GetElapsedTime(pressed).TotalMilliseconds;
					var unrelated = AnnotLayer.Children.OfType<FrameworkElement>()
						.Where(element => element.Tag is string tag && tag.StartsWith("hl-band:", StringComparison.Ordinal) &&
							marks.Any(annotation => !selectedIds.Contains(annotation.Id) && tag == "hl-band:" + annotation.Id))
						.GroupBy(element => (string)element.Tag).ToDictionary(group => group.Key, group => group.ToArray());
					int Retained()
					{
						var current = AnnotLayer.Children.ToHashSet();
						return unrelated.Values.Count(group => group.All(current.Contains));
					}

					var updates = new List<double>(updateCount);
					var frameGaps = new List<double>(updateCount);
					var inputToRendering = new List<double>(updateCount);
					var allocations = new List<long>(updateCount);
					long lastInput = 0, lastFrame = 0;
					void ObserveAppRendering(object? sender, object args)
					{
						long time = Stopwatch.GetTimestamp();
						if (lastFrame != 0) frameGaps.Add(Stopwatch.GetElapsedTime(lastFrame, time).TotalMilliseconds);
						if (lastInput != 0) inputToRendering.Add(Stopwatch.GetElapsedTime(lastInput, time).TotalMilliseconds);
						lastFrame = time;
						lastInput = 0;
					}

					using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000d / 60));
					CompositionTarget.Rendering += ObserveAppRendering;
					try
					{
						for (int step = 0; step < updateCount; step++)
						{
							await timer.WaitForNextTickAsync();
							Point next = ToDip(origin.Offset(6 + .8 * step, 4 + .55 * step));
							long bytes = GC.GetAllocatedBytesForCurrentThread();
							long updateStarted = lastInput = Stopwatch.GetTimestamp();
							RegionCheck(UpdateGeomDrag(next), "process timed geometry update");
							updates.Add(Stopwatch.GetElapsedTime(updateStarted).TotalMilliseconds);
							allocations.Add(GC.GetAllocatedBytesForCurrentThread() - bytes);
						}
						await Task.Delay(40);
					}
					finally { CompositionTarget.Rendering -= ObserveAppRendering; }
					int retainedDuringDrag = Retained();
					var delta = new PdfPoint(22, 15);
					long released = Stopwatch.GetTimestamp();
					var releaseFrame = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
					void ObserveRelease(object? sender, object args) =>
						releaseFrame.TrySetResult(Stopwatch.GetElapsedTime(released).TotalMilliseconds);
					CompositionTarget.Rendering += ObserveRelease;
					double commitMs;
					try
					{
						EndGeomDrag(ToDip(origin.Offset(delta.X, delta.Y)));
						commitMs = Stopwatch.GetElapsedTime(released).TotalMilliseconds;
						await Task.WhenAny(releaseFrame.Task, Task.Delay(600));
					}
					finally { CompositionTarget.Rendering -= ObserveRelease; }
					int retainedAfterRelease = Retained();
					if (expectIncremental)
						RegionCheck(unrelated.Count == marks.Length - selected.Length && retainedDuringDrag == unrelated.Count &&
							retainedAfterRelease == unrelated.Count, "unselected hatch visuals are retained during and after the drag");

					RegionCheck(_geomDrag == GeomDrag.None && _undo.CanUndo &&
						marks.Zip(initial).All(pair => selectedIds.Contains(pair.First.Id) ? pair.Second.MatchesStyle(pair.First) : pair.Second.Matches(pair.First)),
						"release preserves hatch styles and unrelated markup geometry");
					if (mode == GeomDrag.Resize)
						RegionCheck(Distance(GetHandlePoints(target)[4], origin.Offset(delta.X, delta.Y)) < .08, "resize includes release beyond the final update");
					else
						RegionCheck(marks.Zip(initial).Where(pair => selectedIds.Contains(pair.First.Id)).All(pair => pair.Second.Points
							.Zip(pair.First.Pts).All(points => Distance(points.First.Offset(delta.X, delta.Y), points.Second) < .08)),
							"move includes release beyond the final update for every selected markup");
					var changed = marks.Select(HatchDragState.Capture).ToArray();
					await _undo.UndoAsync();
					RegionCheck(!_undo.CanUndo && marks.Zip(initial).All(pair => pair.Second.Matches(pair.First)), "one undo restores original hatch geometry");
					await _undo.RedoAsync();
					RegionCheck(marks.Zip(changed).All(pair => pair.Second.Matches(pair.First)), "redo restores committed hatch geometry");
					await _undo.UndoAsync();
					_undo.Clear();
					if (repeat >= 0)
						runs.Add(new { Repeat = repeat, DownMs = downMs, UpdateMs = updates, UpdateAllocatedBytes = allocations,
							RenderingCallbackGapsMs = frameGaps, InputToRenderingCallbackMs = inputToRendering,
							CommitMs = commitMs, ReleaseToRenderingCallbackMs = releaseFrame.Task.IsCompletedSuccessfully ? releaseFrame.Task.Result : (double?)null,
							UnrelatedVisualGroups = unrelated.Count, RetainedDuringDrag = retainedDuringDrag, RetainedAfterRelease = retainedAfterRelease });
				}

				SelectAnnotationSet(selected, target);
				var cancelOrigin = mode == GeomDrag.Resize ? GetHandlePoints(target)[4] :
					new PdfPoint(target.Pts.Average(point => point.X), target.Pts.Average(point => point.Y));
				CenterContentPoint(ToDip(cancelOrigin));
				await Task.Delay(100);
				RegionCheck(TryBeginGeomDrag(ToDip(cancelOrigin)) && _geomDrag == mode && UpdateGeomDrag(ToDip(cancelOrigin.Offset(12, 8))) &&
					CancelGeomDrag() && !_undo.CanUndo && marks.Zip(initial).All(pair => pair.Second.Matches(pair.First)), "cancel leaves geometry and history untouched");
				cases.Add(new { Name = name, Kind = mode.ToString(), Markups = marks.Length, MovedMarkups = selected.Length, Zoom = _zoom,
					ViewportDip = new[] { Scroller.ViewportWidth, Scroller.ViewportHeight }, Dpi = Scroller.XamlRoot.RasterizationScale, Runs = runs });
				Record(false);
			}
		}
		catch (Exception error)
		{
			Record(false, error.ToString());
			Environment.Exit(1);
		}

		void Record(bool passed, string? error = null)
		{
			File.WriteAllText(evidence + ".tmp", JsonSerializer.Serialize(new { Passed = passed, Error = error,
				Windows = Environment.OSVersion.Version.ToString(), FixtureSha256 = originalSha256, UpdatesPerRun = updateCount,
				Repeats = repeats, RequestedZoom = explicitZoom ? requestedZoom : (double?)null,
				ExpectIncremental = expectIncremental, Cases = cases, Saved = saved }));
			File.Move(evidence + ".tmp", evidence, overwrite: true);
		}
	}
}
#endif
