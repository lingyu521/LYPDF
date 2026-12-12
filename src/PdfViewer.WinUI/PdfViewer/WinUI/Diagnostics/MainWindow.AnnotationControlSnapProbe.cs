using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyAnnotationControlSnappingAsync(string directory)
	{
		RegionCheck(await OpenPdfAsync(Path.Combine(directory, "annotation-control-snap.pdf")), "open the vector snap fixture");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Select);
		SetAnnotTool(null);
		GoToFitPage(0);
		await WaitForZoomProbeAsync(() => InContentBox(ToDip(new PdfPoint(350, 170))), "the snap fixture is laid out", 8);

		SnapSensitivity.Value = 14;
		SnapEndpoints.IsChecked = true;
		SnapMidpoints.IsChecked = false;
		SnapEdges.IsChecked = false;
		SnapIntersections.IsChecked = true;
		_annotationControlSnapSetting!.IsChecked = true;
		_gridSnapEnabled = false;
		await SetContentSnapEnabledAsync(enabled: true);
		RegionCheck(_contentSnap is { SegmentCount: >= 2 }, "the native page vector index is ready");

		var line = Add("line", new(130, 150), new(220, 160));
		SelectAnnot(line);
		var start = line.Pts[1];
		var pickup = start.Offset(3, 1);
		var crossing = new PdfPoint(350, 170);
		RegionCheck(TryBeginGeomDrag(ToDip(pickup)) && _geomDrag == GeomDrag.Vertex && _geomVertex == 1,
			"pointer grabs the existing endpoint slightly off its center");
		UpdateGeomDrag(ToDip(crossing.Offset(-1, 3)));
		RegionCheck(Near(line.Pts[1], crossing) && _snapKind == "交点" &&
			_snapIndicator is { } intersectionMarker && Near(intersectionMarker, line.Pts[1]) && _drawingSnapVisual != null,
			"endpoint snaps to an actual PDF vector intersection and shows a marker");
		UpdateGeomDrag(ToDip(crossing.Offset(-35, 45)));
		RegionCheck(_snapIndicator == null, "leaving the tolerance clears the marker");
		EndGeomDrag(ToDip(crossing.Offset(1, -1)));
		RegionCheck(Near(line.Pts[1], crossing) && _snapIndicator == null && _drawingSnapVisual == null,
			"the release position is snapped even after the last move left the tolerance");
		await _undo.UndoAsync();
		RegionCheck(Near(line.Pts[1], start), "undo restores the original endpoint");
		await _undo.RedoAsync();
		RegionCheck(Near(line.Pts[1], crossing), "redo restores the snapped endpoint");

		var guide = Add("rect", new(530, 360), new(580, 435));
		guide.Locked = true;
		var polygon = Add("polygon", new(392, 250), new(474, 240), new(474, 305), new(395, 320));
		polygon.LineStyle = LineStyles.RevisionCloud;
		SelectAnnot(polygon);
		start = polygon.Pts[2];
		RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.Vertex && _geomVertex == 2,
			"the cloud polygon vertex is directly editable");
		UpdateGeomDrag(ToDip(start.Offset(4, -3)));
		RegionCheck(Near(polygon.Pts[2], start.Offset(4, -3)) && _snapIndicator == null,
			"the selected annotation is excluded from its own snap candidates");
		UpdateGeomDrag(ToDip(guide.Pts[0].Offset(1, -2)));
		RegionCheck(Near(polygon.Pts[2], guide.Pts[0]) && _snapKind == "批注控制点" && _drawingSnapVisual != null,
			"the existing polygon vertex snaps to a locked annotation control point");
		RegionCheck(CancelGeomDrag() && Near(polygon.Pts[2], start) && _snapIndicator == null && _drawingSnapVisual == null,
			"cancel restores the original vertex and clears the marker");

		var rectangle = Add("rect", new(280, 262), new(388, 335));
		rectangle.LineStyle = LineStyles.RevisionCloud;
		SelectAnnot(rectangle);
		start = rectangle.Pts[1];
		RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.Resize && _geomHandle == 4,
			"the rectangle cloud corner uses the normal resize command");
		UpdateGeomDrag(ToDip(guide.Pts[0].Offset(2, 0)));
		var snapIndex = _annotationControlSnap;
		UpdateGeomDrag(ToDip(guide.Pts[0].Offset(-2, 1)));
		RegionCheck(snapIndex != null && ReferenceEquals(snapIndex, _annotationControlSnap) &&
			Near(rectangle.Pts[1], guide.Pts[0]), "resize previews reuse the reference index and snap the corner");
		EndGeomDrag();
		RegionCheck(Near(rectangle.Pts[1], guide.Pts[0]) && RevisionCloudGeometry.IsCloud(rectangle),
			"the snapped resize preserves the revision cloud style");

		var sideGuide = Add("line", new(530, 473), new(563, 500));
		sideGuide.Locked = true;
		var ellipse = Add("ellipse", new(355, 420), new(465, 510));
		SelectAnnot(ellipse);
		start = GetHandlePoints(ellipse)[3];
		RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.Resize && _geomHandle == 3,
			"the ellipse side handle begins a resize");
		UpdateGeomDrag(ToDip(sideGuide.Pts[0].Offset(-2, 1)));
		var actual = new PdfPoint(sideGuide.Pts[0].X, start.Y);
		RegionCheck(Near(GetHandlePoints(ellipse)[3], actual) && _snapIndicator is { } marker && Near(marker, actual),
			"the side handle snaps along its editable axis");
		EndGeomDrag();

		await SetContentSnapEnabledAsync(enabled: false);
		_gridSpacingMillimetres = 10;
		_gridSnapEnabled = true;
		var polyline = Add("polyline", new(90, 395), new(146, 425), new(170, 470));
		SelectAnnot(polyline);
		start = polyline.Pts[1];
		var raw = new PdfPoint(230, 460);
		var grid = CadDrawingMath.SnapGrid(raw, 10 * 72.0 / 25.4);
		RegionCheck(TryBeginGeomDrag(ToDip(start)) && _geomDrag == GeomDrag.Vertex, "the polyline node is available for editing");
		UpdateGeomDrag(ToDip(raw));
		RegionCheck(Near(polyline.Pts[1], grid) && _snapKind == "格栅点",
			"grid snap works independently of page content snapping");
		CancelGeomDrag();
		_gridSnapEnabled = false;
		RegionCheck(TryBeginGeomDrag(ToDip(start)), "restart the node drag without snapping");
		EndGeomDrag(ToDip(raw));
		RegionCheck(Near(polyline.Pts[1], raw) && _snapIndicator == null, "disabled snap preserves the unsnapped input");
		await CloseSessionAsync(_s, activateAfter: true, force: true);

		AnnotSpec Add(string type, params PdfPoint[] points)
		{
			var annotation = new AnnotSpec { Type = type, Color = 0xFF174EB3, Thickness = 1.5, Pts = points.ToList() };
			CommitSpec(annotation);
			return annotation;
		}

		static bool Near(PdfPoint a, PdfPoint b) => Distance(a, b) <= 0.005;
	}
}
