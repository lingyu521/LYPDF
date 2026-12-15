using System;
using PdfViewer.Annotations;
using Microsoft.UI.Xaml.Media;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private PdfPoint _geometryControlStart;
	private uint? _geometryControlPointer;

	private static bool HasAnnotationVertexHandles(AnnotSpec annotation) =>
		annotation.Type is "line" or "polyline" or "polygon" or "arc";

	private static int AnnotationVertexHandleCount(AnnotSpec annotation) =>
		annotation.Type == "line" ? Math.Min(2, annotation.Pts.Count) : annotation.Pts.Count;

	private static bool IsPatternedShape(AnnotSpec annotation) =>
		annotation.Type is ("rect" or "ellipse" or "polygon") && annotation.Measurement == null &&
		!RevisionCloudGeometry.IsCloud(annotation) &&
		(annotation.ExternalPattern != null || annotation.FillStyle is not (FillStyles.None or FillStyles.Solid));

	private bool IsPatternedGeometryPreview(AnnotSpec annotation) =>
		_geomMoved && _geomDrag is (GeomDrag.Resize or GeomDrag.Vertex) &&
		ReferenceEquals(_selSpec, annotation) && IsPatternedShape(annotation);

	private static SolidColorBrush PatternedGeometryPreviewBrush(AnnotSpec shape)
	{
		uint color = PdfContentOps.A(shape.FillColor) > 0 ? shape.FillColor : shape.HatchColor;
		double alpha = Math.Clamp(shape.FillOpacity, 0, 1) * PdfContentOps.A(color) / 255.0;
		return new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(color, alpha * 0.22)));
	}

	private void RefreshCommittedGeometry(AnnotSpec? annotation)
	{
		if (annotation == null || !IsPatternedShape(annotation) || !TryRefreshAnnotationVisuals([annotation]))
		{
			RebuildAnnotLayer();
			return;
		}
		InvalidateAnnotationControlSnap();
		RefreshAnnoPanelList();
		ScheduleAnnotationThumbRefresh();
	}

	private bool AnnotationEditControlAt(Windows.Foundation.Point point)
	{
		if (_doc is not { IsDisposed: false, HasSignatures: false } || _pageEditInFlight || _selSpec is not { } selected)
			return false;
		if (selected.Type is "line" or "arc")
			return HitTestVertex(point) >= 0;
		if (!AnnotationCurveGeometry.Supports(selected))
			return false;
		bool controlDown = AnnotationControlDown();
		return (controlDown || selected.CurveSegments is { Count: > 0 }) &&
			CanStartCurveControl(selected, HitTestVertex(point), controlDown);
	}

	private bool HitLineAnnotation(AnnotSpec annotation, double x, double y)
	{
		var start = annotation.Pts[0];
		var end = annotation.Pts[1];
		double tolerance = Math.Max(4.0, 5.0 / Math.Max(0.01, DrawingPixelsPerPoint));
		double wave = annotation.LineStyle == LineStyles.Wavy ? Math.Max(2.0, annotation.Thickness * 1.5) : 0.0;
		if (DistToSeg(x, y, start, end) <= tolerance + annotation.Thickness / 2.0 + wave)
			return true;
		return HitEnding(start, end, annotation.Arrow) || HitEnding(end, start, annotation.ArrowTail, atStart:true);

		bool HitEnding(PdfPoint origin, PdfPoint tip, ArrowStyles style, bool atStart = false)
		{
			if (style != ArrowStyles.None && annotation.ImportedPolylineStroke?.ActiveEnding(style,atStart)
				is { HalfWidthPoints: not null } ending)
				return PointInPolygon(x, y, ending.Shape([origin,tip], annotation.Thickness));
			if (style == ArrowStyles.None || Math.Abs(x - tip.X) > Math.Max(10.0, annotation.Thickness * 4.0) ||
				Math.Abs(y - tip.Y) > Math.Max(10.0, annotation.Thickness * 4.0))
				return false;
			return PointInPolygon(x, y, AnnotationStrokeGeometry.Arrow([origin, tip], style, annotation.Thickness));
		}
	}

	private PdfPoint GeometryControlPoint(AnnotSpec annotation) => _geomDrag switch
	{
		GeomDrag.CalloutText => annotation.Pts[0],
		GeomDrag.Vertex when _geomVertex >= CurveHandleBase => CurveHandlePosition(annotation, _geomVertex),
		GeomDrag.Vertex when annotation.Arc is { } arc => (ArcEditHandle)_geomVertex == ArcEditHandle.Rotation
			? ArcRotationGrip(arc) : AnnotationArcGeometry.EditHandlePoint(arc, (ArcEditHandle)_geomVertex),
		GeomDrag.Vertex => annotation.HasCallout
			? AnnotationCalloutGeometry.Controls(annotation)[_geomVertex] : annotation.Pts[_geomVertex],
		GeomDrag.Resize when _geomHandle == TextRotationHandle => TextRotationGrip(annotation),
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
			var grid = CadDrawingMath.SnapGrid(point, _gridSpacingMillimetres / PageMillimetresPerUnit);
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
		_curveHandleIndependentDrag = false;
		_curveAnchorTogglePending = false;
		if (!_snapIndicator.HasValue && _drawingSnapVisual == null)
			return;
		_snapIndicator = null;
		_snapKind = "";
		DrawDrawingSnapMarker();
		SyncViewToolbar();
	}
}
