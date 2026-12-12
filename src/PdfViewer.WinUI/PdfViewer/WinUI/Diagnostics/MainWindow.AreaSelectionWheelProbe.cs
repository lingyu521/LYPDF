using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyAreaSelectionWheelAsync(string directory)
	{
		string fixture = Path.Combine(directory, "annotation-control-snap.pdf");
		RegionCheck(await OpenPdfAsync(fixture), "open the area selection wheel fixture");
		SetContinuousReading(false);
		GoToFitPage(0);
		await RegionWaitAsync(() => ContentHost.ActualWidth > 120 && ContentHost.ActualHeight > 120,
			"area selection fixture viewport");
		int originalVersion = _doc!.ContentVersion;
		Point viewport = new(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);

		RegionCheck(!HandleAreaSelectionWheel(120, VirtualKeyModifiers.None, viewport),
			"the area wheel handler ignores ordinary browsing");
		foreach (RegionColorMode mode in new[] { RegionColorMode.WithinRegion, RegionColorMode.TouchingObjects })
		{
			Task command = RegionColorAsync(mode);
			await RegionWaitAsync(() => _regionColorCursorActive && _bookmarkPick != null, "color selection begins");
			try
			{
				Point center = Scroller.TransformToVisual(ContentHost).TransformPoint(viewport);
				RegionCheck(BeginBookmarkPick(center) && _bookmarkPickStart.HasValue, "color range anchor is established");
				var start = _bookmarkPickStart;
				VerifyZoom();
				RegionCheck(_bookmarkPickStart == start && _bookmarkPick != null, "color range anchor survives magnification");
				Point current = Scroller.TransformToVisual(ContentHost).TransformPoint(viewport);
				RegionCheck(MoveBookmarkPick(new Point(current.X + 14, current.Y + 14)),
					"color selection continues after the zoom");
			}
			finally
			{
				CancelBookmarkPick();
				await command;
			}
		}

		foreach (string tool in new[] { "erase", "erasepolygon" })
		{
			SetAnnotTool(tool);
			try
			{
				RegionCheck(AnnotPointerPressed((28, 36)), "start the erase selection");
				if (tool == "erasepolygon")
					RegionCheck(AnnotPointerPressed((70, 36)), "record the second polygon vertex");
				PdfPoint start = _annotFrom;
				PdfPoint[] vertices = _polyPts.ToArray();
				VerifyZoom();
				RegionCheck(_annotTool == tool && _annotFrom.Equals(start) && vertices.SequenceEqual(_polyPts),
					"the erase gesture and its page-space points survive magnification");
			}
			finally
			{
				CancelEraseDrawing();
			}
		}
		RegionCheck(_doc!.ContentVersion == originalVersion, "wheel tests leave the fixture content unchanged");
		File.WriteAllText(Path.Combine(directory, "area-selection-wheel.json"), JsonSerializer.Serialize(new
		{
			Passed = true,
			Checks = new[] { "within", "touching", "rectangle", "polygon" },
			ZoomInAndOut = true,
			SelectionAnchorsPreserved = true,
			FixtureUnchanged = true
		}));
		await CloseSessionAsync(_s, activateAfter: true);

		void VerifyZoom()
		{
			double before = _zoom;
			RegionCheck(!HandleAreaSelectionWheel(120, VirtualKeyModifiers.Shift, viewport) &&
				!HandleAreaSelectionWheel(120, VirtualKeyModifiers.Control, viewport),
				"modifier wheel gestures stay with the ordinary reading handler");
			RegionCheck(HandleAreaSelectionWheel(120, VirtualKeyModifiers.None, viewport) && _zoom > before,
				"positive plain wheel zooms exactly one step");
			RegionCheck(_zoom == ZoomStops.Next(before, 1), "a single wheel event zooms once");
			RegionCheck(HandleAreaSelectionWheel(-120, VirtualKeyModifiers.None, viewport) && _zoom < ZoomStops.Next(before, 1),
				"negative plain wheel zooms out");
		}
	}
}
