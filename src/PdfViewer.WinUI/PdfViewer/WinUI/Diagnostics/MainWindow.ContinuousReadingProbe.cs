using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task CheckContinuousPreviewRasterAsync(string file, Action<object> record)
	{
		using (await PdfiumGate.EnterAsync())
		{
			var results = await Task.Run(() =>
			{
				using var document = new PdfDocument(file);
				const int pageIndex = 5;
				const int width = 650;
				const int height = 460;
				nint page = document.AcquirePage(pageIndex);
				RegionCheck(page != IntPtr.Zero, "load the dense preview test page");
				int pauseChecks = 0;
				byte[]? interrupted = RasterExport.RenderInteractivePreview(document, page, width, height, 0,
					() => ++pauseChecks == 12);
				RegionCheck(interrupted == null && pauseChecks == 12, "interruption inside native drawing publishes no pixels");

				int matched = 0;
				foreach (bool thinLines in new[] { false, true })
				{
					document.DisableLineWeights = thinLines;
					page = document.AcquirePage(pageIndex);
					foreach (int rotation in new[] { 0, 90, 180, 270 })
					{
						var (w, h) = rotation % 180 == 0 ? (width, height) : (height, width);
						var plan = new RasterPagePlan(pageIndex, w, h, 0, 0);
						byte[] direct = RasterExport.RenderBlock(page, plan, 0, 0, w, h, RasterColor.Color, rotation, document);
						byte[]? preview = RasterExport.RenderInteractivePreview(document, page, w, h, rotation, static () => false);
						RegionCheck(preview != null && direct.AsSpan().SequenceEqual(preview),
							$"complete native preview pixels match the original path at {rotation} degrees, thin lines {thinLines}");
						matched++;
					}
				}
				return new { step = "native preview after cancellation", pauseChecks, matchedPixelCases = matched };
			});
			record(results);
		}
	}

	private async Task CheckInteractiveThumbnailRasterAsync(string file, Action<object> record)
	{
		using (await PdfiumGate.EnterAsync())
		{
			var result = await Task.Run(() =>
			{
				using var document = new PdfDocument(file);
				int matched = 0;
				foreach (int page in new[] { 0, 3, 5, 6 })
				{
					var direct = document.RenderThumbnail(page, 220);
					var interactive = document.RenderThumbnailInteractive(page, 220, static () => false);
					RegionCheck(direct.Width == interactive.Width && direct.Height == interactive.Height &&
						direct.Pixels.AsSpan().SequenceEqual(interactive.Pixels),
						$"progressive thumbnail preserves all pixels on page {page + 1}");
					matched++;
				}
				int pauseChecks = 0;
				var cancelled = document.RenderThumbnailInteractive(5, 220, () => ++pauseChecks == 15);
				RegionCheck(cancelled.Width == 0 && pauseChecks == 15, "an interrupted thumbnail has no pixels to publish");
				var regenerated = document.RenderThumbnailInteractive(5, 220, static () => false);
				RegionCheck(regenerated.Width == 220, "a thumbnail can be rendered again after interruption");
				return new { step = "thumbnail pixels and progressive cancellation", matched, pauseChecks };
			});
			record(result);
		}
	}

	private async Task RunContinuousReadingProbeAsync(string directory)
	{
		using var log = new StreamWriter(Path.Combine(directory, "continuous-reading-checks.jsonl")) { AutoFlush = true };
		try
		{
			foreach (var opened in _book.Sessions.ToArray())
				await CloseSessionAsync(opened, activateAfter: true);
			RegionCheck(await OpenPdfAsync(Path.Combine(directory, "marks-1000.pdf")) && _continuousReading &&
				_doc.PageCount == 9 && _s.AnnotsByPage.Values.Sum(items => items.Count) == 3000,
				"mixed-size fixture and 3000 editable annotations");
			var session = _s;
			await CheckPageAsync(0, "open");
			foreach (int target in new[] { 5, 1, 3, 8, 6, 5, 0 })
			{
				await ChooseThumbnailAsync(target);
				await CheckPageAsync(target, "thumbnail");
			}
			await ChooseThumbnailAsync(5);
			await ChooseThumbnailAsync(1);
			await ChooseThumbnailAsync(6);
			await CheckPageAsync(6, "last thumbnail selection wins");

			RegionCheck(await OpenPdfAsync(Path.Combine(directory, "source.pdf")), "open the second tab");
			await CheckPageAsync(0, "warm open");
			await ActivateSessionAsync(session);
			await CheckPageAsync(6, "restore the mixed-size document tab");
			await ChooseThumbnailAsync(5);
			await CheckPageAsync(5, "return to heavy page");

			var marker = new AnnotSpec
			{
				Id = Guid.NewGuid().ToString("N"), Type = "rect", Color = 0xFFFF0050, Thickness = 4,
				Pts = [new PdfPoint(160, 150), new PdfPoint(280, 245)]
			};
			await CheckSnapshotAsync(marker.Id, containsMarker: false, "before editing");
			long uneditedRevision = session.AnnotationPreviewRevision;
			int index = AnnotsHere.Count;
			InsertAnnot(_page, marker, index);
			PushAddAnnot(marker, index);
			RegionCheck(session.AnnotationPreviewRevision > uneditedRevision, "adding an annotation changes the preview revision");
			await CheckSnapshotAsync(marker.Id, containsMarker: true, "after adding");

			SetCursorMode(CursorMode.Hand);
			SelectPanelTab(0);
			Rect viewport = ReadingViewportRectangle();
			Point anchor = new(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2);
			const int notchCount = 6;
			double startOffset = Scroller.VerticalOffset;
			double wheelTarget = Math.Min(startOffset + notchCount * 120, Scroller.ScrollableHeight);
			for (int notch = 0; notch < notchCount; notch++)
			{
				CancelContinuousPositionForInput();
				RegionCheck(HandleReadingWheel(-120, VirtualKeyModifiers.Control, anchor), "Ctrl+wheel scroll accepted");
				if (notch == 0)
				{
					_thumbContentVersion++;
					RenderVisibleThumbnails();
					RegionCheck(_thumbnailRenderDeferredForWheel, "thumbnail refresh yields during wheel input");
				}
				await Task.Delay(32);
			}
			await WaitForZoomProbeAsync(() => _page > 5 && _page == ViewportPage() &&
				Math.Abs(Scroller.VerticalOffset - wheelTarget) < 0.5, "wheel applies every notch and activates the actual next page", 10);
			Record(new { step = "wheel after thumbnail", page = _page + 1, selected = ThumbList.SelectedIndex + 1,
				notches = notchCount, travel = Scroller.VerticalOffset - startOffset });
			await WaitForZoomProbeAsync(() => !_thumbnailRenderDeferredForWheel && _thumbs[6].Image != null &&
				_thumbs[6].RenderVersion == _thumbContentVersion, "the new active thumbnail is refreshed after the wheel", 15);
			Record(new { step = "thumbnail catches up after foreground scrolling", page = _page + 1 });
			var sameSnapshot = _continuousSnapshot;
			await CheckSnapshotAsync(marker.Id, containsMarker: true, "after scrolling");
			RegionCheck(session.AnnotationPreviewRevision > uneditedRevision && ReferenceEquals(_continuousSnapshot, sameSnapshot),
				"the same annotation snapshot survives scrolling");
			await session.Undo.UndoAsync();
			await CheckSnapshotAsync(marker.Id, containsMarker: false, "after undo from a different visible page");

			await CheckContinuousAnnotationViewportAsync(directory, Record);
			await CheckContinuousPreviewRasterAsync(Path.Combine(directory, "marks-1000.pdf"), Record);
			await CheckInteractiveThumbnailRasterAsync(Path.Combine(directory, "marks-1000.pdf"), Record);
			await CloseSessionAsync(session, activateAfter: true);
			await CheckPageAsync(0, "close dense tab");
			foreach (CursorMode mode in new[] { CursorMode.Hand, CursorMode.Select })
			{
				SetCursorMode(mode);
				GoToFitPage(0);
				await CheckPageAsync(0, "center the page before testing the wheel");
				double zoomBefore = _zoom;
				RegionCheck(HandleReadingWheel(120, VirtualKeyModifiers.None, anchor) &&
					Math.Abs(_zoom - ZoomStops.Next(zoomBefore, 1)) < 0.001, mode + " wheel zooms in");
				double enlarged = _zoom;
				RegionCheck(HandleReadingWheel(-120, VirtualKeyModifiers.None, anchor) &&
					Math.Abs(_zoom - ZoomStops.Next(enlarged, -1)) < 0.001, mode + " wheel zooms out");
			}
			Record(new { step = "plain wheel zoom in and out for Hand and Select" });
			GoToFitPage(0);
			await CheckPageAsync(0, "center before Ctrl+wheel");
			SetCursorMode(CursorMode.Hand);
			RegionCheck(HandleReadingWheel(-120, VirtualKeyModifiers.Control, anchor), "Ctrl+wheel before thumbnail selection");
			await ChooseThumbnailAsync(5);
			await CheckPageAsync(5, "thumbnail selection cancels the preceding wheel position");
			await CloseCurrentFileAsync();
			await WaitForZoomProbeAsync(() => !_continuousRendering && _continuousTimer?.IsRunning != true &&
				_continuousSnapshot == null && _continuousPreviewKeys.Count == 0 && _continuousHost.Children.Count == 0,
				"closing a document releases the preview snapshot and prevents stale pixels", 12);
			Record(new { step = "release continuous preview on close" });
			await CheckAnnotationMarqueeAsync(directory, Record);
			Record(new { passed = true });
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			Record(new { passed = false, error = error.ToString(), page = _page + 1, viewportPage = ViewportPage() + 1,
				selected = ThumbList.SelectedIndex + 1, pageBox = PageJumpBox.Text, x = Scroller.HorizontalOffset, y = Scroller.VerticalOffset });
			Environment.Exit(1);
		}

		void Record(object entry) => log.WriteLine(JsonSerializer.Serialize(entry));

		int ViewportPage()
		{
			Rect viewport = ReadingViewportRectangle();
			Point center = Scroller.TransformToVisual(WorkspaceHost)
				.TransformPoint(new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2));
			return _continuousRects.FindIndex(rect => center.Y >= rect.Y && center.Y <= rect.Bottom);
		}

		async Task ChooseThumbnailAsync(int page)
		{
			var thumbnail = _thumbs[page];
			ThumbList.ScrollIntoView(thumbnail);
			ThumbList.UpdateLayout();
			await WaitForZoomProbeAsync(() => ThumbList.ContainerFromItem(thumbnail) is GridViewItem && !_thumbSuppress,
				"thumbnail is ready for selection", 8);
			ThumbList.SelectedItem = thumbnail;
		}

		async Task CheckPageAsync(int page, string step)
		{
			await WaitForZoomProbeAsync(() => PageMatches(), step + " positions the requested page", 12);
			await Task.Delay(180);
			RegionCheck(PageMatches(), step + " remains on the requested page");
			Record(new { step, page = page + 1, viewportPage = ViewportPage() + 1, selected = ThumbList.SelectedIndex + 1,
				pageBox = PageJumpBox.Text, x = Scroller.HorizontalOffset, y = Scroller.VerticalOffset, zoom = _zoom });

			bool PageMatches() => _page == page && ViewportPage() == page && ThumbList.SelectedIndex == page &&
				PageJumpBox.Text == (page + 1).ToString() && !ContinuousPositionPending &&
				(PageImage.Source is WriteableBitmap bitmap && _baseRasterKeys.TryGetValue(bitmap, out var key) &&
					key.Document == _doc && key.Page == page && key.Version == _doc.ContentVersion ||
					_sharpNativeKey == CurrentSharpPageKey() && SharpPageHasCurrentCoverage(VisiblePageRectangle()));
		}

		async Task CheckSnapshotAsync(string id, bool containsMarker, string step)
		{
			long revision = _s.AnnotationPreviewRevision;
			await WaitForZoomProbeAsync(() => !_continuousRendering && _continuousTimer?.IsRunning != true &&
				_continuousSnapshot != null && _continuousSnapshotSource == _doc &&
				_continuousSnapshotAnnotationRevision == revision, step + " builds the current preview snapshot", 18);
			await _gate.WaitAsync();
			try
			{
				RegionCheck(AnnotPdfReader.Read(_continuousSnapshot).TryGetValue(5, out var annotations) &&
					annotations.Count == (containsMarker ? 1001 : 1000) &&
					annotations.Any(item => item.Id == id) == containsMarker, step + " has the correct annotations in the preview");
			}
			finally
			{
				_gate.Release();
			}
			Record(new { step, revision, annotationPresent = containsMarker });
		}
	}
}
