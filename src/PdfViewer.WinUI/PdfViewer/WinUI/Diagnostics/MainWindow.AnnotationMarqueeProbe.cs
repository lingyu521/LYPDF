using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task CheckAnnotationMarqueeAsync(string directory, Action<object> record)
	{
		RegionCheck(await OpenPdfAsync(Path.Combine(directory, "startup.pdf")), "open the isolated marquee fixture");
		var fixture = _s;
		try
		{
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			foreach (AnnotSpec annotation in new[]
			{
				Mark("inside", "rect", 104, 109, 127, 134),
				Mark("crossing", "line", 55, 160, 235, 160),
				Mark("bounds-only", "line", 20, 115, 150, 278),
				Mark("outer-outline", "rect", 54, 53, 218, 217),
				Mark("partial-1", "rect", 140, 111, 158, 134, "part"),
				Mark("partial-2", "rect", 224, 107, 247, 130, "part"),
				Mark("complete-1", "rect", 104, 139, 127, 149, "whole"),
				Mark("complete-2", "rect", 144, 174, 165, 184, "whole")
			})
				AnnotsHere.Add(annotation);
			RebuildAnnotLayer();

			string[] inside = ["inside", "complete-1", "complete-2"];
			string[] crossing = ["inside", "crossing", "partial-1", "partial-2", "complete-1", "complete-2"];
			int directions = 0;
			foreach (int rotation in new[] { 0, 90, 180, 270 })
			{
				SetRotation(rotation);
				GoToFitPage(0);
				Point first = default;
				Point last = default;
				await WaitForZoomProbeAsync(() =>
				{
					RootGrid.UpdateLayout();
					var transform = SelectionLayer.TransformToVisual(ContentHost);
					first = transform.TransformPoint(new Point(ViewportZoomMath.PtToDip(90), ViewportZoomMath.PtToDip(90)));
					last = transform.TransformPoint(new Point(ViewportZoomMath.PtToDip(190), ViewportZoomMath.PtToDip(190)));
					return Math.Abs(SelRotate.Angle - rotation) < 0.1 && ContentHost.ActualWidth > 100 &&
						ContentHost.ActualHeight > 100 && InContentBox(first) && InContentBox(last);
				}, $"marquee layout at {rotation} degrees", 8);
				Point topLeft = new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y));
				Point topRight = new(Math.Max(first.X, last.X), topLeft.Y);
				Point bottomLeft = new(topLeft.X, Math.Max(first.Y, last.Y));
				Point bottomRight = new(topRight.X, bottomLeft.Y);
				CheckDrag(topLeft, bottomRight, true, inside);
				CheckDrag(bottomRight, topLeft, false, crossing);
				CheckDrag(topRight, bottomLeft, false, crossing);
				CheckDrag(bottomLeft, topRight, false, crossing);
				directions += 4;

				if (rotation == 0)
				{
					SelectAnnotationSet([AnnotsHere.Find(a => a.Id == "bounds-only")!]);
					CheckDrag(topLeft, bottomRight, true, [.. inside, "bounds-only"], addSelection: true);
					RegionCheck(BeginPointerBlankAction(topLeft, InScroller(topLeft)), "start a cancellable marquee");
					UpdateMarquee(bottomRight);
					RegionCheck(CancelMarquee() && _marqueeBand == null && _annotationSelectedIds.Contains("bounds-only"),
						"cancelling removes the band and keeps the current selection");
					RegionCheck(BeginPointerBlankAction(topLeft, InScroller(topLeft)), "start a blank click");
					UpdateMarquee(topLeft);
					EndMarquee();
					RegionCheck(_annotationSelectedIds.Count == 0, "a blank click clears the current selection");

					var unreadyImages = new TaskCompletionSource<IReadOnlyList<PdfEmbeddedImage>>(TaskCreationOptions.RunContinuationsAsynchronously);
					StartPendingEmbeddedGesture(topLeft, InScroller(topLeft), 1, unreadyImages.Task, shift: false, control: false);
					RegionCheck(UpdatePendingEmbeddedGesture(1, InScroller(bottomRight)) && TryPromoteEmbeddedDrag() &&
						!HasPendingEmbeddedGesture && _marqueeActive, "a drag begins immediately while the embedded-image index is still pending");
					EndMarquee();
					unreadyImages.TrySetResult([]);
					RegionCheck(_annotationSelectedIds.SetEquals(inside), "the promoted drag selects the same objects");

					var image = new PdfEmbeddedImage([0], [new(0, 0), new(300, 0), new(300, 300), new(0, 300)], 300, 300);
					var readyImages = Task.FromResult<IReadOnlyList<PdfEmbeddedImage>>([image]);
					StartPendingEmbeddedGesture(topLeft, InScroller(topLeft), 1, readyImages, shift: false, control: false);
					RegionCheck(FinishPendingEmbeddedGesture(1, InScroller(topLeft)) && !TryPromoteEmbeddedDrag(),
						"click on an embedded image without dragging");
					CompletePendingEmbeddedClick();
					RegionCheck(_embeddedImageSelected == image, "the embedded image is still selectable by click");
					StartPendingEmbeddedGesture(topLeft, InScroller(topLeft), 1, readyImages, shift: false, control: false);
					RegionCheck(UpdatePendingEmbeddedGesture(1, InScroller(bottomRight)) && TryPromoteEmbeddedDrag(),
						"a left drag can start over an embedded image behind the annotations");
					EndMarquee();
					RegionCheck(_annotationSelectedIds.SetEquals(inside), "the marquee also works over scanned pages");

					Point outside = new(-20, -20);
					RegionCheck(!BeginPointerBlankAction(outside, InScroller(outside)) && _dragging && !_marqueeActive,
						"a press beyond the sheet starts reading pan");
					CancelReadingPan();
					SetCursorMode(CursorMode.Hand);
					RegionCheck(BeginHandReadingGesture(topLeft, InScroller(topLeft)) && _dragging && !_marqueeActive,
						"hand mode retains page pan");
					CancelReadingPan();
					SetCursorMode(CursorMode.Select);
				}
			}
			var square = Mark("box", "rect", 60, 60, 110, 110);
			var circle = Mark("circle", "ellipse", 130, 60, 180, 110);
			AnnotsHere.AddRange([square, circle]);
			SelectAnnotationSet([square, circle]);
			RebuildAnnotLayer();
			var frames = AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
				.Where(r => r.Tag as string == "hl-band:seladorn" && r.StrokeDashArray?.Count > 0).ToArray();
			RegionCheck(frames.Length == 2 && frames.Any(r =>
				Math.Abs((r.Width - ViewportZoomMath.PtToDip(50)) * _zoom - 6) < .01),
				"the dashed rectangle selection clears its solid border in a mixed selection");
			record(new { step = "directional pointer marquee", directions, grouped = true, additive = true,
				clickAndCancel = true, embeddedImageClickAndDrag = true, handAndOutsidePan = true });
		}
		finally
		{
			CancelMarquee();
			CancelReadingPan();
			await CloseSessionAsync(fixture, activateAfter: true, force: true);
		}

		static AnnotSpec Mark(string id, string type, double x0, double y0, double x1, double y1, string? group = null) =>
			new() { Id = id, Type = type, Pts = [new(x0, y0), new(x1, y1)], Thickness = 1, GroupId = group };

		Point InScroller(Point point) => ContentHost.TransformToVisual(Scroller).TransformPoint(point);

		void CheckDrag(Point start, Point end, bool isWindow, string[] expected, bool addSelection = false)
		{
			RegionCheck(BeginPointerBlankAction(start, InScroller(start), addSelection), "left drag starts on the PDF page");
			UpdateMarquee(end);
			RegionCheck(_marqueeContainsOnly == isWindow && _marqueeBand != null &&
				_marqueeBand.StrokeDashArray.Count == (isWindow ? 0 : 2), "direction controls the selection rule and the frame");
			EndMarquee();
			RegionCheck(_annotationSelectedIds.SetEquals(expected), "selection matches the visible geometry and group boundaries");
		}
	}
}
