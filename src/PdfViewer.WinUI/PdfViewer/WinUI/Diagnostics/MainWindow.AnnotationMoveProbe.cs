#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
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
	private sealed record MoveProbeCase(string Name, int Count, bool Mixed, int Members = 1, int Rotation = 0);

	private async Task RunAnnotationMoveProbeAsync(string directory)
	{
		var result = new List<object>();
		object? saved = null;
		bool expectRetained = Environment.GetEnvironmentVariable("LYPDF_MOVE_PROBE_RETAINED") == "1";
		string output = Path.Combine(directory, "annotation-move.json");
		string fixture = Path.Combine(directory, "批注拖动样本.pdf");
		try
		{
			RegionCheck(Path.GetDirectoryName(_doc.FilePath) == directory && File.Exists(fixture), "private move fixture");
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			SetContinuousReading(false);
			if (_annotationDockBottom) SetBottomAnnotationOpen(false);
			SelectPanelTab(0);
			GoToFitPage(0);
			await Task.Delay(750);

			MoveProbeCase[] cases =
			[
				new("simple-200", 200, false), new("simple-500", 500, false), new("simple-1000", 1000, false),
				new("mixed-200", 200, true), new("mixed-500", 500, true), new("mixed-1000", 1000, true),
				new("group-32", 200, true, 32), new("rotated-90", 200, true, 1, 90)
			];
			bool reverse = Environment.GetEnvironmentVariable("LYPDF_MOVE_PROBE_REVERSE") == "1";
			int repeats = Environment.GetEnvironmentVariable("LYPDF_MOVE_PROBE_QUICK") == "1" ? 1 : 5;
			foreach (var scenario in (reverse ? cases.Reverse() : cases))
			{
				SetRotation(scenario.Rotation);
				GoToFitPage(0);
				var annotations = MoveProbeAnnotations(scenario.Count, scenario.Mixed);
				if (scenario.Members > 1)
					foreach (var item in annotations.Take(scenario.Members)) item.GroupId = "move-fixture-group";
				AnnotsHere.Clear();
				AnnotsHere.AddRange(annotations);
				SelectAnnotationSet(Array.Empty<AnnotSpec>());
				_undo.Clear();
				await Task.Delay(350);

				var primary = annotations[0];
				var selection = annotations.Take(scenario.Members).ToArray();
				var start = primary.Pts[0].Offset(80, 66);
				SelectAnnotationSet(selection, primary);
				var before = selection.Select(AnnotationGrouping.Geometry.Capture).ToArray();
				var unaffected = annotations[^1];
				var rest = unaffected.Pts.ToArray();
				var runs = new List<object>();
				for (int repeat = 0; repeat < repeats; repeat++)
				{
					// Exercise the expensive click-to-select path in the single-object samples.
					if (selection.Length == 1)
						SelectAnnotationSet(Array.Empty<AnnotSpec>());
					var retained = AnnotationMoveProbeObject(unaffected.Id);
					long pressedAt = Stopwatch.GetTimestamp();
					RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.Move && _selSpec == primary,
						"hit and start the annotation move");
					double pressMs = Stopwatch.GetElapsedTime(pressedAt).TotalMilliseconds;
					var updates = new List<double>(25);
					var visible = new List<double>(25);
					var intervals = new List<double>(25);
					var allocations = new List<long>(25);
					long latestInput = 0, previousFrame = 0;
					void OnFrame(object? _, object __)
					{
						long now = Stopwatch.GetTimestamp();
						if (previousFrame != 0) intervals.Add(Stopwatch.GetElapsedTime(previousFrame, now).TotalMilliseconds);
						previousFrame = now;
						if (latestInput != 0)
						{
							visible.Add(Stopwatch.GetElapsedTime(latestInput, now).TotalMilliseconds);
							latestInput = 0;
						}
					}

					PdfPoint delta = default;
					using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000d / 60));
					CompositionTarget.Rendering += OnFrame;
					try
					{
						for (int step = 0; step < 25; step++)
						{
							await timer.WaitForNextTickAsync();
							delta = new(12 + 2.5 * step, 9 + step);
							var next = ToDip(start.Offset(delta.X, delta.Y));
							long bytes = GC.GetAllocatedBytesForCurrentThread();
							long updateStarted = latestInput = Stopwatch.GetTimestamp();
							RegionCheck(UpdateGeomDrag(next), "move through normal geometry update");
							updates.Add(Stopwatch.GetElapsedTime(updateStarted).TotalMilliseconds);
							allocations.Add(GC.GetAllocatedBytesForCurrentThread() - bytes);
						}
						await Task.Delay(20);
					}
					finally { CompositionTarget.Rendering -= OnFrame; }

					if (expectRetained)
					{
						RegionCheck(retained != null && ReferenceEquals(retained, AnnotationMoveProbeObject(unaffected.Id)) &&
							GeometryMatches(selection, before, default) && MoveProbeHasGhost(), "non-selected visuals and model stay in place during preview");
					}
					long releasedAt = Stopwatch.GetTimestamp();
					var releaseFrame = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
					void OnReleaseFrame(object? _, object __) => releaseFrame.TrySetResult(Stopwatch.GetElapsedTime(releasedAt).TotalMilliseconds);
					CompositionTarget.Rendering += OnReleaseFrame;
					double releaseMs;
					try
					{
						EndGeomDrag();
						releaseMs = Stopwatch.GetElapsedTime(releasedAt).TotalMilliseconds;
						await Task.WhenAny(releaseFrame.Task, Task.Delay(850));
					}
					finally { CompositionTarget.Rendering -= OnReleaseFrame; }

					RegionCheck(GeometryMatches(selection, before, delta) && unaffected.Pts.SequenceEqual(rest) &&
						!MoveProbeHasGhost(), "final position, unrelated geometry, and cleared ghost");
					if (expectRetained)
						RegionCheck(ReferenceEquals(retained, AnnotationMoveProbeObject(unaffected.Id)), "release preserves unselected visual");
					RegionCheck(_undo.CanUndo, "one committed move has history");
					await _undo.UndoAsync();
					RegionCheck(GeometryMatches(selection, before, default) && !_undo.CanUndo, "one undo restores every member");
					await _undo.RedoAsync();
					RegionCheck(GeometryMatches(selection, before, delta), "redo restores every member");
					await _undo.UndoAsync();
					_undo.Clear();
					runs.Add(new { Repeat = repeat, DownMs = pressMs, FirstUpdateMs = updates[0], UpdateMs = updates.Skip(1),
						AllocatedBytes = allocations.Skip(1), AppRenderingGapsMs = intervals, InputToAppRenderingMs = visible,
						ReleaseMs = releaseMs, ReleaseToAppRenderingMs = releaseFrame.Task.IsCompletedSuccessfully ? releaseFrame.Task.Result : (double?)null });
				}

				RegionCheck(TryBeginGeomDrag(ToDip(start)) && UpdateGeomDrag(ToDip(start.Offset(65, 27))) &&
					CancelGeomDrag() && GeometryMatches(selection, before, default) && !MoveProbeHasGhost() && !_undo.CanUndo,
					"cancel does not write geometry or add history");
				if (scenario.Members > 1)
				{
					selection[^1].Locked = true;
					RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.None && GeometryMatches(selection, before, default),
						"locked group member blocks the whole move");
					selection[^1].Locked = false;
				}
				result.Add(new { scenario.Name, scenario.Count, scenario.Members, scenario.Rotation, Zoom = _zoom,
					ViewportDip = new[] { Scroller.ViewportWidth, Scroller.ViewportHeight }, DpiScale = Scroller.XamlRoot.RasterizationScale, Runs = runs });
				Record(false);
			}

			var plan = MoveProbeAnnotations(1000, mixed: true);
			foreach (var item in plan.Take(32)) item.GroupId = "saved-group";
			SetRotation(0);
			GoToFitPage(0);
			await Task.Delay(300);
			AnnotsHere.Clear();
			AnnotsHere.AddRange(plan);
			var moved = plan.Take(32).ToArray();
			SelectAnnotationSet(moved, moved[0]);
			var original = moved.Select(AnnotationGrouping.Geometry.Capture).ToArray();
			var down = moved[0].Pts[0].Offset(80, 66);
			RegionCheck(TryBeginGeomDrag(ToDip(down)) && UpdateGeomDrag(ToDip(down.Offset(18, 9))), "start the saved group move");
			if (expectRetained)
			{
				// The pointer release can carry a position newer than the last coalesced move event.
				var end = GetType().GetMethod("EndGeomDrag", BindingFlags.Instance | BindingFlags.NonPublic)!;
				end.Invoke(this, [ToDip(down.Offset(47, 31))]);
			}
			else
			{
				UpdateGeomDrag(ToDip(down.Offset(47, 31)));
				EndGeomDrag();
			}
			RegionCheck(GeometryMatches(moved, original, new(47, 31)), "release commits the final pointer location");
			RegionCheck(await SaveCurrentPdfAsync(), "save the 1000-annotation file through the normal save flow");
			using (await PdfiumGate.EnterAsync())
			{
				using var pdf = new PdfDocument(fixture);
				var reopened = AnnotPdfReader.Read(pdf)[0];
				RegionCheck(reopened.Count == plan.Count && reopened.Zip(plan).All(pair =>
					pair.First.Id == pair.Second.Id && pair.First.Type == pair.Second.Type && pair.First.GroupId == pair.Second.GroupId &&
					pair.First.Text == pair.Second.Text && pair.First.Pts.SequenceEqual(pair.Second.Pts)),
					"reopen preserved annotation order, IDs, geometry, text and group membership");
			}
			saved = new { Passed = true, Count = plan.Count, Group = moved.Length, ReleasePoint = true };
			Record(true);
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			Record(false, error.ToString());
			Environment.Exit(1);
		}

		void Record(bool passed, string? error = null)
		{
			File.WriteAllText(output + ".tmp", JsonSerializer.Serialize(new { Passed = passed, Error = error, ExpectedRetained = expectRetained,
				Windows = Environment.OSVersion.Version.ToString(), Cases = result, Saved = saved }));
			File.Move(output + ".tmp", output, true);
		}
	}

	private FrameworkElement? AnnotationMoveProbeObject(string id) =>
		AnnotLayer.Children.OfType<FrameworkElement>().FirstOrDefault(element => (string?)element.Tag == "hl-band:" + id);

	private bool MoveProbeHasGhost() =>
		AnnotLayer.Children.OfType<FrameworkElement>().Any(element => (string?)element.Tag == "hl-band:ghost");

	private static bool GeometryMatches(AnnotSpec[] items, AnnotationGrouping.Geometry[] original, PdfPoint move) =>
		items.Select((spec, i) => spec.Pts.Count == original[i].Points.Count &&
			spec.Pts.Zip(original[i].Points).All(pair => Math.Abs(pair.First.X - pair.Second.X - move.X) < 0.1 &&
				Math.Abs(pair.First.Y - pair.Second.Y - move.Y) < 0.1)).All(matches => matches);

	private List<AnnotSpec> MoveProbeAnnotations(int count, bool mixed)
	{
		const double width = 2384, height = 1684;
		var result = new List<AnnotSpec>(count);
		for (int i = 0; i < count; i++)
		{
			bool target = i == 0;
			double x = target ? width * .025 : width * (.22 + i % 31 * .023);
			double y = target ? height * .035 : height * (.22 + i / 31 % 33 * .022);
			double w = target ? 170 : Math.Min(width * .02, 52), h = target ? 145 : Math.Min(height * .018, 36);
			var spec = new AnnotSpec
			{
				Id = $"perf-{i:0000}", Type = "rect", Pts = [new(x, y), new(x + w, y + h)], FillOpacity = .85,
				FillColor = target ? 0xFF2349B8 : 0, Color = 0xFF2349B8, Created = new DateTime(2026, 12, 4)
			};
			if (mixed && !target)
			{
				switch (i % 7)
				{
					case 1: spec.Type = "line"; break;
					case 2:
						spec.Type = "pen";
						spec.Pts = Enumerable.Range(0, 28).Select(n => new PdfPoint(x + w * n / 27, y + h / 2 + Math.Sin(n / 3d) * h / 4)).ToList();
						break;
					case 3:
						spec.Type = "polygon";
						spec.Pts.Add(new(x, y + h));
						spec.FillStyle = FillStyles.Hatch;
						break;
					case 4:
						spec.Type = "text"; spec.FontFamily = "Microsoft YaHei"; spec.FontSize = 12; spec.Text = $"图纸复核 {i:000}";
						RegionCheck(RegenerateText(spec), "regenerate the previous Chinese test fixture");
						break;
					case 5: spec.Type = "ellipse"; spec.Color = 0xFF8E3059; break;
					case 6: spec.Type = "highlight"; spec.FillColor = 0xFFFFD43F; spec.FillOpacity = .45; break;
				}
			}
			result.Add(spec);
		}
		return result;
	}
}
#endif
