using System;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private PdfPoint _geometryControlStart;
	private uint? _geometryControlPointer;

	private static bool HasAnnotationVertexHandles(AnnotSpec annotation) =>
		annotation.Type is "line" or "polyline" or "polygon" or "pen";

	private static int AnnotationVertexHandleCount(AnnotSpec annotation) =>
		annotation.Type == "line" ? Math.Min(2, annotation.Pts.Count) : annotation.Pts.Count;

	private bool LineEndpointAt(Windows.Foundation.Point point) =>
		_doc is { IsDisposed: false, HasSignatures: false } && !_pageEditInFlight &&
		_selSpec is { Type: "line" } && HitTestVertex(point) >= 0;

	private bool HitLineAnnotation(AnnotSpec annotation, double x, double y)
	{
		var start = annotation.Pts[0];
		var end = annotation.Pts[1];
		double tolerance = Math.Max(4.0, 5.0 / Math.Max(0.01, DrawingPixelsPerPoint));
		double wave = annotation.LineStyle == LineStyles.Wavy ? Math.Max(2.0, annotation.Thickness * 1.5) : 0.0;
		if (DistToSeg(x, y, start, end) <= tolerance + annotation.Thickness / 2.0 + wave)
			return true;
		return HitEnding(start, end, annotation.Arrow) || HitEnding(end, start, annotation.ArrowTail);

		bool HitEnding(PdfPoint origin, PdfPoint tip, ArrowStyles style)
		{
			if (style == ArrowStyles.None || Math.Abs(x - tip.X) > Math.Max(10.0, annotation.Thickness * 4.0) ||
				Math.Abs(y - tip.Y) > Math.Max(10.0, annotation.Thickness * 4.0))
				return false;
			return PointInPolygon(x, y, AnnotationStrokeGeometry.Arrow([origin, tip], style, annotation.Thickness));
		}
	}

	private PdfPoint GeometryControlPoint(AnnotSpec annotation) => _geomDrag switch
	{
		GeomDrag.CalloutText => annotation.Pts[0],
		GeomDrag.Vertex => annotation.HasCallout
			? AnnotationCalloutGeometry.Controls(annotation)[_geomVertex] : annotation.Pts[_geomVertex],
		_ => GetHandlePoints(annotation)[_geomHandle]
	};

	private PdfPoint ResolveDrawingSnap(PdfPoint point, bool allowGrid, Func<PdfPoint, bool>? allowed = null)
	{
		_snapIndicator = null;
		_snapKind = "";
		if (MenuSnapContent.IsChecked && _doc is { IsDisposed: false } document)
		{
			bool current = _contentSnapKey == (document, _page, document.ContentVersion);
			if (!current && !_buildingContentSnap && _contentSnapBuildTask?.IsCompleted != false)
				_ = EnsureContentSnapAsync();

			var index = current ? _contentSnap : null;
			var targets = SnapTargets;
			double tolerance = SnapSensitivity.Value / DrawingPixelsPerPoint;
			if (index != null && (targets & ContentSnapIndex.Targets.Intersection) != 0 &&
				index.TrySnap(point, tolerance, out var hit, out var kind, ContentSnapIndex.Targets.Intersection) &&
				(allowed == null || allowed(hit)))
				return Mark(hit, kind);
			if (TryAnnotationControlSnap(point, tolerance, out hit, allowed))
				return Mark(hit, "批注控制点");
			targets &= ~ContentSnapIndex.Targets.Intersection;
			if (index != null && targets != 0 && index.TrySnap(point, tolerance, out hit, out kind, targets) &&
				(allowed == null || allowed(hit)))
				return Mark(hit, kind);
		}
		if (allowGrid && _gridSnapEnabled)
		{
			var grid = CadDrawingMath.SnapGrid(point, _gridSpacingMillimetres * 2.834645669291339);
			if (allowed == null || allowed(grid))
				return Mark(grid, "格栅点");
		}
		return point;

		PdfPoint Mark(PdfPoint snapped, string kind)
		{
			_snapIndicator = snapped;
			_snapKind = kind;
			return snapped;
		}
	}

	private void ClearGeometryControlSnap()
	{
		_geometryControlPointer = null;
		if (!_snapIndicator.HasValue && _drawingSnapVisual == null)
			return;
		_snapIndicator = null;
		_snapKind = "";
		DrawDrawingSnapMarker();
		SyncViewToolbar();
	}
}
