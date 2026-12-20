// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunStyleRefreshProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "style-refresh.json");
		var timings = new List<object>();
		int capture = 0;
		var comparisons = new List<object>();
		try
		{
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			SelectPanelTab(3);
			double w, h;
			using (await PdfiumGate.EnterAsync()) (w,h) = _doc.GetPageSize(_page);
			var marks = Enumerable.Range(0, 1000).Select(i =>
			{
				double x = (.04 + .023 * (i % 40)) * w, y = (.04 + .036 * (i / 40)) * h;
				return new AnnotSpec { Id = "local-" + i, Type = "rect", Color = 0xff224477,
					FillColor = 0xffee6633, Pts = [new(x,y),new(x+.018*w,y+.026*h)] };
			}).ToList();
			AnnotsHere.Clear();
			AnnotsHere.AddRange(marks);
			var target = marks[500];
			// At low fit zoom, resize handles can obscure the entire fill. Use the
			// empty strip below the last row so both the fill and stroke stay visible.
			if (Math.Min(.018 * w, .026 * h) * _zoom * 96 / 72 < 18)
				target.Pts = [new(.46 * w, .936 * h), new(.54 * w, .994 * h)];
			SelectAnnot(target);
			await Task.Delay(500);
			RebuildAnnotLayer();
			var before = await Pixels();
			var scene = _annotationVisualScene!;
			var untouched = marks.Where(a => a != target).ToDictionary(a => a, a => scene.Objects[a]);
			var zOrder = Order();
			ApplyStyleEdit(s => s with { Thickness = 2.25 }, "width");
			ApplyStyleEdit(s => s with { Color = 0xffcc0022, FillColor = 0xff008855 }, "color");
			RegionCheck(_pendingStyles?.Members.Count == 1, "coalesce edits to one target");
			await Settled();
			RegionCheck(ReferenceEquals(scene, _annotationVisualScene) &&
				untouched.All(pair => pair.Value.Length > 0 && ReferenceEquals(pair.Value, scene.Objects[pair.Key])),
				"unchanged visual references");
			RegionCheck(zOrder.SequenceEqual(Order()), "unchanged visual stacking order");
			var local = await Pixels();
			RegionCheck(target.Color == 0xffcc0022 && target.FillColor == 0xff008855 && target.Thickness == 2.25 &&
				Difference("edited", before, local) > 100, "edit visibly changes pixels");
			RebuildAnnotLayer();
			var full = await Pixels();
			RebuildAnnotLayer();
			var control = await Pixels();
			RegionCheck(Difference("full-control", full, control) == 0, "full redraw control");
			RegionCheck(Difference("local-full", local, full) == 0, "local pixels match a full rebuild");

			ApplyFillHighlight(true);
			await Settled();
			var highlight = await Pixels();
			RebuildAnnotLayer();
			RegionCheck(Difference("highlight-full", highlight, await Pixels()) == 0, "highlight pixels match a full rebuild");
			int fragments = _multiplyFragmentCount;
			await ChangeHistoryAsync(false);
			await Settled();
			RegionCheck(!target.IsFillHighlight && _multiplyFragmentCount == 0 &&
				Difference("undo", local, await Pixels()) == 0, "undo removes highlight fragments and restores pixels");
			await ChangeHistoryAsync(true);
			await Settled();
			RegionCheck(target.IsFillHighlight && fragments == _multiplyFragmentCount &&
				Difference("redo", highlight, await Pixels()) == 0, "redo restores highlight pixels");
			ApplyFillHighlight(false);
			await Settled();

			// Interleave synchronous work on the same scene. Exclude dispatcher and compositor wait times.
			for (int i = 0; i < 6; i++)
			{
				double Measure(bool all)
				{
					long start = Stopwatch.GetTimestamp();
					if (all) RebuildAnnotLayer(refreshPanels: false);
					else RegionCheck(TryRefreshAnnotationVisuals([target]), "targeted redraw");
					return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				}
				bool reverse = i % 2 != 0;
				double first = Measure(reverse), second = Measure(!reverse);
				if (i > 0) timings.Add(new { LocalMs = reverse ? second : first, FullMs = reverse ? first : second });
			}
			var oldScene = _annotationVisualScene;
			QueueStylePresentation(marks.Take(64).ToArray());
			await Settled();
			RegionCheck(!ReferenceEquals(oldScene, _annotationVisualScene), "large selection falls back to full rebuild");
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, Count = marks.Count, Retained = untouched.Count,
				PixelBytes = full.Length, MatchingPixels = true, fragments, timings, comparisons }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), timings, comparisons }));
			Environment.Exit(1);
		}

		// Independent WinUI captures can round antialiased edges a few levels apart.
		// Check every BGRA channel and record the unfiltered maximum as well.
		int Difference(string name, byte[] left, byte[] right)
		{
			RegionCheck(left.Length == right.Length, "capture dimensions");
			int max = 0, changed = 0, significant = 0;
			for (int i = 0; i < left.Length; i += 4)
			{
				int delta = 0;
				for (int j = i; j < i + 4; ++j)
					delta = Math.Max(delta, Math.Abs(left[j] - right[j]));
				max = Math.Max(max, delta);
				if (delta > 0) changed++;
				if (delta > 3) significant++;
			}
			comparisons.Add(new { name, max, changed, significant });
			return significant;
		}

		Task Settled() => RegionWaitAsync(() => !_stylePresentationQueued, "style presentation");
		string[] Order() => AnnotLayer.Children.OfType<Microsoft.UI.Xaml.FrameworkElement>()
			.Select(e => e.Tag as string).OfType<string>().Where(s => s.StartsWith("hl-band:")).ToArray();
		async Task<byte[]> Pixels()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			var image = new RenderTargetBitmap();
			await image.RenderAsync(AnnotLayer);
			var pixels = (await image.GetPixelsAsync()).ToArray();
			RegionCheck(pixels.Length > 0 && pixels.Any(v => v != 0), "nonempty annotation capture");
			File.WriteAllBytes(Path.Combine(directory, $"layer-{++capture}.png"),
				await NativeAnnotationClipboard.EncodePngAsync(pixels, image.PixelWidth, image.PixelHeight, 96, 96));
			return pixels;
		}
	}
}
