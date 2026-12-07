using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record AnnotationPixelComparison(int Changed, int NonEdgeChanges, int MaximumDelta, int TotalDelta, int Colored);

	private async Task CheckContinuousAnnotationViewportAsync(string directory, Action<object> record)
	{
		CancelContinuousPositionForInput();
		SetZoom(0.4);
		RootGrid.UpdateLayout();
		await WaitForZoomProbeAsync(() => !_anchorPending, "continuous annotation test settles its zoom", 8);

		await MoveViewportAsync(4, 0.5, 0.5);
		await MoveViewportAsync(5, 0.4, 0.12);
		var scene = _annotationVisualScene!;
		RegionCheck(scene?.Viewport?.Deferred.Count > 0, "crossing into the dense page leaves offscreen objects deferred");
		int startingDeferred = scene!.Viewport!.Deferred.Count;
		var previouslyDrawn = scene.Objects.Values.SelectMany(elements => elements).ToHashSet();
		CheckViewportCoverage("entry");

		await MoveViewportAsync(5, 0.69, 0.65);
		RegionCheck(ReferenceEquals(_annotationVisualScene, scene) && scene.Viewport.Deferred.Count < startingDeferred &&
			previouslyDrawn.All(AnnotLayer.Children.Contains), "pan draws newly visible objects and reuses prior visuals");
		CheckViewportCoverage("horizontal and vertical pan");
		await CheckPixelsAsync("zero-degree viewport");

		SetRotation(90);
		RootGrid.UpdateLayout();
		await WaitForZoomProbeAsync(() => !ContinuousPositionPending && !_anchorPending,
			"rotation commits its continuous geometry", 10);
		await MoveViewportAsync(6, 0.5, 0.5);
		await MoveViewportAsync(5, 0.57, 0.8);
		RegionCheck(_annotationVisualScene?.Viewport?.Deferred.Count > 0,
			"scrolling back into a rotated dense page defers offscreen objects");
		CheckViewportCoverage("rotated reverse scroll");
		var rotatedScene = _annotationVisualScene!;
		Rect area = ActualPageArea();
		AnnotSpec? target = rotatedScene.Annotations.FirstOrDefault(spec => spec.Type == "rect" &&
			TryGetDeferredAnnotationBounds(spec, out Rect bounds) && AnnotationAreaContains(area, bounds));
		RegionCheck(target != null, "there is a visible rectangle available to edit");
		SelectAnnot(target);
		RegionCheck(_selSpec == target && _annotationVisualScene?.Viewport == null &&
			_annotationVisualScene.Objects[target!].Length > 0,
			"selecting a visible annotation enters the full editable layer");
		SelectAnnot(null);
		record(new { step = "selection restores the complete editable scene", page = _page + 1, rotation = _rotation });
		SetRotation(0);

		async Task MoveViewportAsync(int page, double xRatio, double yRatio)
		{
			CancelContinuousPositionForInput();
			Rect bounds = _continuousRects[page];
			double x = Math.Clamp(bounds.X + bounds.Width * xRatio - Scroller.ViewportWidth / 2, 0, Scroller.ScrollableWidth);
			double y = Math.Clamp(bounds.Y + bounds.Height * yRatio - Scroller.ViewportHeight / 2, 0, Scroller.ScrollableHeight);
			Scroller.ChangeView(x, y, null, disableAnimation: true);
			await WaitForZoomProbeAsync(() => _page == page && Math.Abs(Scroller.HorizontalOffset - x) < 0.75 &&
				Math.Abs(Scroller.VerticalOffset - y) < 0.75, "real scroll viewer positions the requested viewport", 10);
			RootGrid.UpdateLayout();
		}

		Rect ActualPageArea()
		{
			Rect view = ReadingViewportRectangle();
			var project = Scroller.TransformToVisual(SelectionLayer);
			var a = project.TransformPoint(new Point(view.X, view.Y));
			var b = project.TransformPoint(new Point(view.Right, view.Bottom));
			return new Rect(ViewportZoomMath.DipToPt(Math.Min(a.X, b.X)), ViewportZoomMath.DipToPt(Math.Min(a.Y, b.Y)),
				ViewportZoomMath.DipToPt(Math.Abs(b.X - a.X)), ViewportZoomMath.DipToPt(Math.Abs(b.Y - a.Y)));
		}

		void CheckViewportCoverage(string step)
		{
			var current = _annotationVisualScene!;
			Rect area = ActualPageArea();
			int visible = current.Annotations.Count(spec => TryGetDeferredAnnotationBounds(spec, out Rect bounds) &&
				AnnotationAreasOverlap(area, bounds));
			RegionCheck(visible > 0 && current.Viewport!.Deferred.Values.All(bounds => !AnnotationAreasOverlap(area, bounds)),
				step + " includes the annotations that intersect the actual visible region");
			var ordered = current.Annotations.SelectMany(spec => current.Objects[spec]).ToArray();
			RegionCheck(ordered.SequenceEqual(AnnotLayer.Children.Skip(current.Viewport.FirstElement).Take(ordered.Length)),
				step + " preserves the original annotation stacking order");
			record(new { step, page = _page + 1, rotation = _rotation, visible, drawn = ordered.Length,
				remaining = current.Viewport.Deferred.Count, total = current.Annotations.Count });
		}

		async Task CheckPixelsAsync(string step)
		{
			await WaitForStablePixelsAsync();
			var originalSource = PageImage.Source;
			var first = await CaptureAsync();
			RebuildAnnotLayer();
			var full = await CaptureAsync();
			var repeat = await CaptureAsync();
			bool sameBaseRaster = ReferenceEquals(PageImage.Source, originalSource);
			await MoveViewportAsync(5, 0.4, 0.12);
			RebuildAnnotLayer();
			await MoveViewportAsync(5, 0.69, 0.65);
			await WaitForStablePixelsAsync();
			var fullAfterSamePan = await CaptureAsync();
			foreach (var frame in new[] { full, repeat, fullAfterSamePan })
				RegionCheck(first.Width == frame.Width && first.Height == frame.Height && first.Width > 100 && first.Height > 100,
					"all viewport captures are valid");
			const int margin = 32;
			int compared = (first.Width - 2 * margin) * (first.Height - 2 * margin);
			var optimizedVsFull = Compare(first.Pixels, fullAfterSamePan.Pixels, first.Width, first.Height, margin);
			var fullRedrawVsPanned = Compare(full.Pixels, fullAfterSamePan.Pixels, first.Width, first.Height, margin);
			var stableFull = Compare(full.Pixels, repeat.Pixels, first.Width, first.Height, margin);
			record(new { step, first.Width, first.Height, compared, optimizedVsFull, fullRedrawVsPanned, stableFull, sameBaseRaster });
			// WinUI can antialias a stroke edge differently when its visual was created
			// before panning. Check the edge variation against the same full-layer control.
			bool passed = stableFull.Changed == 0 && sameBaseRaster && optimizedVsFull.Colored > 100 &&
				optimizedVsFull.Changed <= compared / 1000 && optimizedVsFull.NonEdgeChanges == 0 &&
				fullRedrawVsPanned.NonEdgeChanges == 0 &&
				optimizedVsFull.TotalDelta <= 2 * fullRedrawVsPanned.TotalDelta + compared / 10000;
			if (!passed)
			{
				File.WriteAllBytes(Path.Combine(directory, "viewport-optimized.bgra"), first.Pixels);
				File.WriteAllBytes(Path.Combine(directory, "viewport-full.bgra"), full.Pixels);
				File.WriteAllBytes(Path.Combine(directory, "viewport-repeat.bgra"), repeat.Pixels);
				File.WriteAllBytes(Path.Combine(directory, "viewport-full-after-pan.bgra"), fullAfterSamePan.Pixels);
			}
			RegionCheck(passed, "the visible annotation appearance agrees with full drawing within the edge antialias tolerance");

			Task WaitForStablePixelsAsync() => WaitForZoomProbeAsync(() => !_continuousRendering &&
				_continuousTimer?.IsRunning != true && _tilesInFlight == 0 && !_pendingRender &&
				(PageImage.Source is WriteableBitmap image && _baseRasterKeys.TryGetValue(image, out var key) &&
					key.Document == _doc && key.Page == _page ||
					_sharpNativeKey == CurrentSharpPageKey() && SharpPageHasCurrentCoverage(VisiblePageRectangle())),
				"viewport reaches stable sharp pixels before comparison", 24);
		}

		static AnnotationPixelComparison Compare(
			byte[] first, byte[] second, int width, int height, int margin)
		{
			int changed = 0, nonEdgeChanges = 0, maximumDelta = 0, totalDelta = 0, colored = 0;
			for (int y = margin; y < height - margin; y++)
			{
				for (int x = margin; x < width - margin; x++)
				{
					int at = (y * width + x) * 4;
					int delta = Delta(first, at, second, at);
					if (delta > 0)
					{
						changed++;
						totalDelta += delta;
						maximumDelta = Math.Max(maximumDelta, delta);
						if (Gradient(first, at, width) < delta || Gradient(second, at, width) < delta)
							nonEdgeChanges++;
					}
					if (Math.Max(first[at], first[at + 2]) - first[at + 1] > 35)
						colored++;
				}
			}
			return new(changed, nonEdgeChanges, maximumDelta, totalDelta, colored);

			static int Delta(byte[] a, int x, byte[] b, int y)
			{
				int delta = 0;
				for (int channel = 0; channel < 4; channel++)
					delta = Math.Max(delta, Math.Abs(a[x + channel] - b[y + channel]));
				return delta;
			}

			static int Gradient(byte[] pixels, int index, int width)
			{
				int stride = width * 4;
				return Math.Max(Math.Max(Delta(pixels, index, pixels, index - 4), Delta(pixels, index, pixels, index + 4)),
					Math.Max(Delta(pixels, index, pixels, index - stride), Delta(pixels, index, pixels, index + stride)));
			}
		}

		async Task<(int Width, int Height, byte[] Pixels)> CaptureAsync()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			var bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(Scroller);
			return (bitmap.PixelWidth, bitmap.PixelHeight, (await bitmap.GetPixelsAsync()).ToArray());
		}
	}
}
