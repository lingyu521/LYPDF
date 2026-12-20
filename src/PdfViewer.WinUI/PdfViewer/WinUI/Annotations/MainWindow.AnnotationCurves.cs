using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Point = Windows.Foundation.Point;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const string CircularArcTool = "arc";
	private const string EllipticalArcTool = "ellipsearc";
	private const string SectorArcTool = "arcsector";
	private const int CurveHandleBase = 100_000;
	private bool _curveHandleIndependentDrag;
	private bool _curveAnchorTogglePending;

	private static bool IsArcTool(string? tool) => tool is CircularArcTool or EllipticalArcTool or SectorArcTool;

	private static bool SameCurveSegments(List<AnnotationCurveSegment>? left, List<AnnotationCurveSegment>? right) =>
		(left ?? []).SequenceEqual(right ?? []);

	private static bool IsArcControlOrCurveControl(int index, AnnotationArc? arc) => arc != null || index >= CurveHandleBase;

	private static AnnotSpec CreateCurveEditSpec(AnnotationVertexContext context) => new()
	{
		Type = context.Target.Type, Callout = context.Target.Callout, Pts = context.Before.ToList(),
		ExtraLeaderCount = context.Target.ExtraLeaderCount, PrimaryLeaderRemoved = context.Target.PrimaryLeaderRemoved,
		CurveSegments = context.CurvesBefore?.ToList(), Arc = context.ArcBefore,
		ImportedCloudOutline = context.CloudOutlineBefore
	};

	private void AddCurveEdgeCommands(MenuFlyout menu, AnnotationVertexContext? context)
	{
		if (!AnnotationVertexContextCurrent(context) || context!.Target.Measurement != null ||
			_geomDrag != GeomDrag.None || _annotTool != null)
			return;
		var spec = context.Target;
		int edge;
		int vertex = AnnotationCurveGeometry.Supports(spec) ? AnnotationVertexAt(context) : -1;
		if (vertex >= 0)
		{
			vertex -= AnnotationCurveGeometry.VertexOffset(spec);
			bool curved = AnnotationCurveGeometry.HasCurvedVertex(spec, vertex);
			menu.Items.Add(Item(curved ? UiText.L("将控制点转换为折角") : UiText.L("将控制点转换为曲线"), "",
				() => ChangeAnnotationControlPoint(context, vertex, !curved), true));
			int edgeCount = AnnotationCurveGeometry.Vertices(spec).Count - (AnnotationCurveGeometry.Closed(spec) ? 0 : 1);
			edge = Math.Min(vertex, edgeCount - 1);
		}
		else
		{
			edge = FindCurveEdge(context);
		}
		if (edge < 0)
			return;
		bool currentlyCurved = context.CurvesBefore?.Any(curve => curve.Edge == edge) == true;
		menu.Items.Add(Item(ArcSegmentCommand(!currentlyCurved), "",
			() => ChangeAnnotationCurve(context, edge, !currentlyCurved), true));
	}

	private static string ArcSegmentCommand(bool curved) =>
		curved ? UiText.L("将线段转换为圆弧") : UiText.L("将线段转换为直线");

	private int FindCurveEdge(AnnotationVertexContext context)
	{
		var spec = context.Target;
		if (!spec.HasCallout || spec.HasPolygonCloud)
		{
			int closest = AnnotationVertexEdgeAt(context).Index;
			return closest < 0 ? -1 : closest - AnnotationCurveGeometry.VertexOffset(spec);
		}
		var box = AnnotationCalloutGeometry.CloudCorners(spec);
		var pointer = ToDip(context.Point);
		double tolerance = CurveEdgeHitTolerance(spec);
		int edge = -1;
		for (int i = 0; i < box.Length; i++)
		{
			var a = ToDip(box[i]);
			var b = ToDip(box[(i + 1) % box.Length]);
			double distance = DistToSeg(pointer.X, pointer.Y, new(a.X, a.Y), new(b.X, b.Y));
			if (distance <= tolerance)
			{
				tolerance = distance;
				edge = i;
			}
		}
		return edge;
	}

	private double CurveEdgeHitTolerance(AnnotSpec spec)
	{
		if (!spec.HasCallout || spec.Callout != AnnotationCallout.Cloud)
			return 12;
		var shape = AnnotationCalloutGeometry.CloudShape(spec);
		return Math.Max(12, (RevisionCloudGeometry.Create(shape)?.Protrusion ?? 0) * DrawingPixelsPerPoint + 5);
	}

	private void ChangeAnnotationCurve(AnnotationVertexContext context, int edge, bool curved)
	{
		if (!AnnotationVertexContextCurrent(context) || context.Target.Measurement != null ||
			_geomDrag != GeomDrag.None || _annotTool != null)
			return;
		var edited = CreateCurveEditSpec(context);
		if (edited.HasCallout && edited.Callout == AnnotationCallout.Cloud && !edited.HasPolygonCloud)
			edited.Pts = [.. edited.Pts.Take(AnnotationCalloutGeometry.CloudVertexStart),
				.. AnnotationCalloutGeometry.CloudCorners(edited), .. edited.Pts.Skip(edited.ShapePointCount)];
		if (!AnnotationCurveGeometry.SetCurved(edited, edge, curved))
			return;
		CommitAnnotationVertexGeometry(context, edited.Pts, ArcSegmentCommand(curved),
			context.AttachmentBefore, edited.CurveSegments, edited.Arc, edited.ImportedCloudOutline);
		ClearAnnotationVertexContext();
	}

	private void ChangeAnnotationControlPoint(AnnotationVertexContext context, int pathVertex, bool curved)
	{
		if (!AnnotationVertexContextCurrent(context) || _geomDrag != GeomDrag.None || _annotTool != null)
			return;
		var edited = CreateCurveEditSpec(context);
		if (!AnnotationCurveGeometry.SetVertexCurved(edited, pathVertex, curved))
			return;
		CommitAnnotationVertexGeometry(context, edited.Pts,
			curved ? UiText.L("将控制点转换为曲线") : UiText.L("将控制点转换为折角"),
			context.AttachmentBefore, edited.CurveSegments, edited.Arc, edited.ImportedCloudOutline);
		ClearAnnotationVertexContext();
	}

	private static int CurvePathVertex(AnnotSpec spec, int control)
	{
		if (control < 0 || control >= CurveHandleBase || !AnnotationCurveGeometry.Supports(spec))
			return -1;
		if (spec.HasPolygonCloud)
			return control > 0 && control < AnnotationCalloutGeometry.AttachmentControlIndex(spec) ? control - 1 : -1;
		return control < spec.Pts.Count ? control : -1;
	}

	private static bool CanStartCurveControl(AnnotSpec spec, int control, bool controlDown) =>
		control >= CurveHandleBase || (controlDown || spec.CurveSegments is { Count: > 0 }) &&
			CurvePathVertex(spec, control) >= 0;

	private (int Index, double Distance) HitCurveHandle(AnnotSpec spec, Point contentPoint)
	{
		int best = -1;
		double tolerance = 7;
		foreach (var grip in CurveHandles(spec))
		{
			double distance = Dist(ToDip(CurveGripDisplayPoint(grip.Position, grip.Anchor, grip.Opposite)), contentPoint);
			if (distance <= tolerance)
			{
				best = grip.Index;
				tolerance = distance;
			}
		}
		return (best, tolerance);
	}

	private static PdfPoint CurveHandlePosition(AnnotSpec spec, int index) =>
		CurveHandles(spec).First(grip => grip.Index == index).Position;

	private PdfPoint CurveHandleDisplayPosition(AnnotSpec spec, int index)
	{
		var grip = CurveHandles(spec).First(grip => grip.Index == index);
		return CurveGripDisplayPoint(grip.Position, grip.Anchor, grip.Opposite);
	}

	private PdfPoint ConstrainCurveHandleDirection(AnnotSpec spec, int control, PdfPoint target)
	{
		var grip = CurveHandles(spec).First(grip => grip.Index == control);
		var anchor = ToDip(grip.Anchor);
		var pointer = ToDip(target);
		double dx = pointer.X - anchor.X, dy = pointer.Y - anchor.Y;
		double length = Math.Sqrt(dx * dx + dy * dy);
		const double increment = Math.PI / 4;
		double angle = Math.Round(Math.Atan2(dy, dx) / increment) * increment;
		var (x, y) = ToPagePt(new Point(anchor.X + length * Math.Cos(angle), anchor.Y + length * Math.Sin(angle)));
		return double.IsFinite(x) && double.IsFinite(y) ? new PdfPoint(x, y) : target;
	}

	private void ApplyCurveVertexDrag(AnnotSpec spec, PdfPoint target, bool shift)
	{
		var before = _annotationVertexDragContext!;
		spec.Pts = _geomBefore.ToList();
		spec.CurveSegments = before.CurvesBefore?.ToList();
		spec.Arc = before.ArcBefore;
		spec.ImportedCloudOutline = before.CloudOutlineBefore;
		if (spec.Arc is { } arc)
		{
			AnnotationArcGeometry.Apply(spec, AnnotationArcGeometry.MoveEditHandle(arc, (ArcEditHandle)_geomVertex, target, shift));
			return;
		}
		if (_geomVertex >= CurveHandleBase)
		{
			int index = _geomVertex - CurveHandleBase;
			AnnotationCurveGeometry.MoveHandle(spec, index / 2, index % 2 + 1, target,
				independent: _curveHandleIndependentDrag);
			return;
		}
		if (spec.HasCallout)
		{
			spec.CalloutAttachment = before.AttachmentBefore;
			AnnotationCalloutGeometry.MoveControl(spec, _geomVertex, target);
			if (spec.HasPolygonCloud && _geomVertex > 0 && _geomVertex < AnnotationCalloutGeometry.AttachmentControlIndex(spec))
			{
				int offset = AnnotationCalloutGeometry.CloudVertexStart + _geomVertex - 1;
				AnnotationCurveGeometry.MoveVertexControls(spec, _geomVertex - 1, _geomBefore[offset], spec.Pts[offset]);
			}
			return;
		}
		if (_geomVertex < spec.Pts.Count)
		{
			AnnotationCurveGeometry.MoveVertexControls(spec, _geomVertex, spec.Pts[_geomVertex], target);
			spec.Pts[_geomVertex] = target;
		}
	}

	private string ArcDrawingPrompt() => _annotTool == EllipticalArcTool
		? _polyPts.Count switch
		{
			0 => UiText.L("指定椭圆外框的第一角"),
			1 => UiText.L("指定椭圆外框的对角"),
			2 => UiText.L("指定椭圆弧的起始方向"),
			_ => UiText.L("指定椭圆弧的终止方向")
		}
		: _polyPts.Count switch
		{
			0 => UiText.L("指定弧线起点"),
			1 => UiText.L("指定弧线经过点"),
			_ => UiText.L("指定弧线终点")
		};

	private static AnnotationArc? CreateDraftArc(string? tool, IReadOnlyList<PdfPoint> points) =>
		tool == EllipticalArcTool
			? points.Count == 4 ? AnnotationArcGeometry.CreateElliptical(points[0], points[1], points[2], points[3]) : null
			: points.Count == 3 ? AnnotationArcGeometry.CreateCircular(points[0], points[1], points[2]) : null;

	private void PickArcPoint(PdfPoint point)
	{
		var comparable = _annotTool == EllipticalArcTool && _polyPts.Count >= 2 ? _polyPts.Skip(2) : _polyPts;
		if (comparable.Any(previous => Distance(previous, point) * DrawingPixelsPerPoint < 2))
			return;
		int count = _annotTool == EllipticalArcTool ? 4 : 3;
		if (_annotTool == EllipticalArcTool && _polyPts.Count == 1 &&
			(Math.Abs(_polyPts[0].X - point.X) * DrawingPixelsPerPoint < 2 ||
			 Math.Abs(_polyPts[0].Y - point.Y) * DrawingPixelsPerPoint < 2))
		{
			TxtStatus.Text = UiText.L("椭圆外框需要有宽度和高度，请重新指定对角。");
			return;
		}
		if (_polyPts.Count == count - 1)
		{
			if (CreateDraftArc(_annotTool, [.. _polyPts, point]) is not { } arc)
			{
				TxtStatus.Text = UiText.L("当前位置不能形成弧线，请重新指定终点。");
				return;
			}
			var tool = _annotTool;
			var spec = new AnnotSpec { Type = "arc", Color = _annotStroke, Thickness = _annotThickness };
			AnnotationArcGeometry.Apply(spec, arc);
			ApplyAnnoDefault(spec);
			if (tool == SectorArcTool)
			{
				spec.FillColor = PdfContentOps.A(_annotFill) > 0 ? _annotFill : spec.Color;
				spec.FillOpacity = .3;
			}
			else
			{
				spec.FillColor = 0;
			}
			spec.FillStyle = FillStyles.None;
			spec.ExternalPattern = null;
			spec.IsFillHighlight = false;
			CommitSpec(spec);
			RememberAnnotationDrawingCommand(tool);
			SetAnnotTool(null);
			DrawingPointerHost.ReleasePointerCaptures();
			Scroller.ReleasePointerCaptures();
			SetCursorMode(CursorMode.Select);
			SelectAnnot(spec);
			TxtStatus.Text = UiText.LF($"{ToolName(tool)}已完成，可拖动控制点调整。");
			return;
		}
		_polyPts.Add(point);
		_polyHover = point;
		_polyHasHover = false;
		RefreshMultiPointPreview();
		TxtStatus.Text = ArcDrawingPrompt();
	}

	private void DrawArcDraft(Canvas layer)
	{
		var stroke = new SolidColorBrush(ToColor(_annotStroke));
		if (_polyHasHover && CreateDraftArc(_annotTool, [.. _polyPts, _polyHover]) is { } arc)
		{
			bool sector = _annotTool == SectorArcTool;
			var shape = CubicShape(AnnotationArcGeometry.Cubics(arc), sector, sector ? arc.Center : null);
			shape.Stroke = stroke;
			shape.StrokeThickness = 1.4 * DraftScreenUnit;
			if (sector)
				shape.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(_annotStroke, .18)));
			layer.Children.Add(shape);
		}
		else if (_annotTool == EllipticalArcTool && (_polyPts.Count >= 2 || _polyHasHover))
		{
			var a = _polyPts[0];
			var b = _polyPts.Count >= 2 ? _polyPts[1] : _polyHover;
			var ellipse = new Ellipse
			{
				Width = ViewportZoomMath.PtToDip(Math.Abs(b.X - a.X)),
				Height = ViewportZoomMath.PtToDip(Math.Abs(b.Y - a.Y)),
				Stroke = stroke, StrokeThickness = DraftScreenUnit, StrokeDashArray = new DoubleCollection { 3, 3 },
				Opacity = .65
			};
			Canvas.SetLeft(ellipse, ViewportZoomMath.PtToDip(Math.Min(a.X, b.X)));
			Canvas.SetTop(ellipse, ViewportZoomMath.PtToDip(Math.Min(a.Y, b.Y)));
			layer.Children.Add(ellipse);
		}
		else if (_polyHasHover)
		{
			var last = CalloutDip(_polyPts[^1]);
			var pointer = CalloutDip(_polyHover);
			layer.Children.Add(new Line { X1 = last.X, Y1 = last.Y, X2 = pointer.X, Y2 = pointer.Y, Stroke = stroke,
				StrokeThickness = DraftScreenUnit, StrokeDashArray = new DoubleCollection { 3, 3 }, Opacity = .65 });
		}
		foreach (var point in _polyPts)
			DrawCurveGrip(layer, point, 6 * DraftScreenUnit, stroke, new SolidColorBrush(Microsoft.UI.Colors.White), true);
	}

	private static Path CubicShape(IReadOnlyList<WaveBezier> curves, bool closed, PdfPoint? sectorCenter = null)
	{
		var geometry = new PathGeometry();
		if (curves.Count > 0)
		{
			var figure = new PathFigure { StartPoint = CalloutDip(curves[0].Start), IsClosed = closed, IsFilled = closed };
			foreach (var curve in curves)
				figure.Segments.Add(new BezierSegment
				{
					Point1 = CalloutDip(curve.Control1), Point2 = CalloutDip(curve.Control2), Point3 = CalloutDip(curve.End)
				});
			if (sectorCenter is { } center)
				figure.Segments.Add(new LineSegment { Point = CalloutDip(center) });
			geometry.Figures.Add(figure);
		}
		return new Path { Data = geometry, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
	}

	private Shape CurveStroke(IReadOnlyList<WaveBezier> curves, AnnotSpec spec, double opacity, bool closed,
		PdfPoint? sectorCenter = null, bool drawStroke = true)
	{
		var path = CubicShape(curves, closed, sectorCenter);
		path.Stroke = drawStroke ? new SolidColorBrush(ToColor(spec.Color)) : null;
		path.StrokeThickness = Math.Max(.5, ViewportZoomMath.PtToDip(spec.Thickness));
		path.Opacity = opacity;
		if (spec.ImportedPolylineStroke?.ActiveDashes(spec.LineStyle) is { Length: > 0 } dashes)
		{
			var collection = new DoubleCollection();
			foreach (var dash in dashes)
				collection.Add(ViewportZoomMath.PtToDip(dash) / path.StrokeThickness);
			path.StrokeDashArray = collection;
		}
		else
			ApplyDash(path, spec.LineStyle);
		return path;
	}

	private void DrawArcAnnotation(AnnotSpec spec, double opacity)
	{
		if (spec.Arc is not { } arc)
			return;
		bool sector = spec.HasFillContent;
		bool hatch = sector && (spec.FillStyle != FillStyles.None || spec.ExternalPattern != null);
		var curves = AnnotationArcGeometry.Cubics(arc);
		bool composed = sector && spec.IsFillHighlight && TryDrawSharpMultiplyFill(spec, opacity);
		var stroke = CurveStroke(curves, spec, opacity, sector, sector ? arc.Center : null,
			drawStroke: !hatch || composed);
		if (sector && !composed && PdfContentOps.A(spec.FillColor) > 0)
			stroke.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(spec.FillColor,
				Math.Clamp(spec.FillOpacity, 0, 1) * PdfContentOps.A(spec.FillColor) / 255.0)));
		AppendAnnotationElement(stroke);
		if (hatch && !composed)
		{
			var boundary = ArcSelectionPath(spec);
			double left = ViewportZoomMath.PtToDip(boundary.Min(p => p.X));
			double top = ViewportZoomMath.PtToDip(boundary.Min(p => p.Y));
			double width = ViewportZoomMath.PtToDip(boundary.Max(p => p.X)) - left;
			double height = ViewportZoomMath.PtToDip(boundary.Max(p => p.Y)) - top;
			AddHatch(spec, left, top, width, height, opacity * Math.Clamp(spec.FillOpacity, 0, 1), ellipse: false);
			AppendAnnotationElement(CurveStroke(curves, spec, opacity, true, arc.Center));
		}
	}

	private static IReadOnlyList<PdfPoint> ArcSelectionPath(AnnotSpec spec)
	{
		if (spec.Arc is not { } arc)
			return spec.Pts;
		var points = AnnotationArcGeometry.Sample(arc);
		return spec.HasFillContent ? [.. points, arc.Center] : points;
	}

	private static bool HitPathAnnotation(AnnotSpec annotation, IReadOnlyList<PdfPoint> path, bool closed, double x, double y)
	{
		double tolerance = 4.0 + annotation.Thickness;
		for (int i = closed ? 0 : 1; i < path.Count; i++)
			if (DistToSeg(x, y, path[(i + path.Count - 1) % path.Count], path[i]) <= tolerance)
				return true;
		return closed && annotation.HasFillContent && PointInPolygon(x, y, path);
	}

	private static IEnumerable<(int Index, PdfPoint Position, PdfPoint Anchor, PdfPoint Opposite)> CurveHandles(AnnotSpec spec)
	{
		if (spec.CurveSegments is not { Count: > 0 })
			yield break;
		var vertices = AnnotationCurveGeometry.Vertices(spec);
		if (vertices.Count < 2)
			yield break;
		foreach (var curve in spec.CurveSegments)
		{
			if (curve.Edge < 0 || curve.Edge >= vertices.Count)
				continue;
			PdfPoint start = vertices[curve.Edge];
			PdfPoint end = vertices[(curve.Edge + 1) % vertices.Count];
			yield return (CurveHandleBase + curve.Edge * 2, curve.Control1, start, end);
			yield return (CurveHandleBase + curve.Edge * 2 + 1, curve.Control2, end, start);
		}
	}

	private PdfPoint ArcRotationGrip(AnnotationArc arc)
	{
		var anchor = AnnotationArcGeometry.EditHandlePoint(arc, ArcEditHandle.Rotation);
		double length = Distance(arc.Center, anchor);
		double reach = 18 / ViewportZoomMath.PtToDip(Math.Max(1E-06, _zoom));
		return length > 0
			? anchor.Offset((anchor.X - arc.Center.X) * reach / length, (anchor.Y - arc.Center.Y) * reach / length)
			: anchor;
	}

	private PdfPoint[] ArcEditControlLayout(AnnotationArc arc)
	{
		var points = new PdfPoint[(int)ArcEditHandle.Rotation + 1];
		for (int i = 0; i < (int)ArcEditHandle.Rotation; i++)
			points[i] = AnnotationArcGeometry.EditHandlePoint(arc, (ArcEditHandle)i);
		points[(int)ArcEditHandle.Rotation] = ArcRotationGrip(arc);

		// Keep the two angle grips individually reachable on very short or nearly closed sweeps.
		var start = points[(int)ArcEditHandle.Start];
		var end = points[(int)ArcEditHandle.End];
		double distance = Distance(start, end);
		double clearance = 11 / ViewportZoomMath.PtToDip(Math.Max(1E-06, _zoom));
		if (distance < clearance)
		{
			double dx = end.X - start.X;
			double dy = end.Y - start.Y;
			double directionLength = distance;
			if (directionLength < 1E-06)
			{
				dx = arc.Center.Y - start.Y;
				dy = start.X - arc.Center.X;
				directionLength = Distance(start, arc.Center);
			}
			if (directionLength > 0)
			{
				double offset = (clearance - distance) / (2 * directionLength);
				points[(int)ArcEditHandle.Start] = start.Offset(-dx * offset, -dy * offset);
				points[(int)ArcEditHandle.End] = end.Offset(dx * offset, dy * offset);
			}
		}
		return points;
	}

	private int HitArcEditControl(AnnotationArc arc, Point contentPoint)
	{
		var points = ArcEditControlLayout(arc);
		int closest = -1;
		double tolerance = 8;
		for (int i = 0; i < points.Length; i++)
		{
			double distance = Dist(ToDip(points[i]), contentPoint);
			if (distance < tolerance)
			{
				closest = i;
				tolerance = distance;
			}
		}
		return closest;
	}

	private void DrawArcEditSelection(AnnotationArc arc, double scale)
	{
		var points = ArcEditControlLayout(arc);
		var frame = new Polygon { Points = new PointCollection(), Stretch = Stretch.None };
		for (int i = (int)ArcEditHandle.TopLeft; i <= (int)ArcEditHandle.BottomLeft; i++)
			frame.Points.Add(CalloutDip(points[i]));
		StyleAnnotationSelectionFrame(frame, scale);
		AppendAnnotationElement(frame);

		var stroke = new SolidColorBrush(Colors.DodgerBlue);
		var fill = new SolidColorBrush(Colors.White);
		for (int i = 0; i < points.Length; i++)
		{
			var handle = (ArcEditHandle)i;
			bool endpoint = handle is ArcEditHandle.Start or ArcEditHandle.End;
			bool rotation = handle == ArcEditHandle.Rotation;
			if (endpoint || rotation)
			{
				var anchor = AnnotationArcGeometry.EditHandlePoint(arc, handle);
				if (!anchor.Equals(points[i]))
					DrawCurveGuide(anchor, points[i], scale, stroke);
			}
			DrawCurveGrip(AnnotLayer, points[i], 8 * scale, stroke, fill, boxed: !endpoint && !rotation);
		}
	}

	private void DrawEditableCurveHandles(AnnotSpec spec, double scale, Brush stroke, Brush fill)
	{
		foreach (var grip in CurveHandles(spec))
		{
			var point = CurveGripDisplayPoint(grip.Position, grip.Anchor, grip.Opposite);
			DrawCurveGuide(grip.Anchor, point, scale, stroke);
			DrawCurveGrip(AnnotLayer, point, 8 * scale, stroke, fill, true);
		}
	}

	private PdfPoint CurveGripDisplayPoint(PdfPoint point, PdfPoint anchor, PdfPoint opposite)
	{
		double clearance = 11.0 / ViewportZoomMath.PtToDip(Math.Max(.01, _zoom));
		double distance = Distance(point, anchor);
		if (distance >= clearance)
			return point;
		if (distance > 1e-6)
			return anchor.Offset((point.X - anchor.X) * clearance / distance, (point.Y - anchor.Y) * clearance / distance);
		// Imported paths can have a collapsed handle. Offset its grip so the anchor remains selectable.
		double edgeLength = Distance(anchor, opposite);
		return edgeLength > 1e-6
			? anchor.Offset((anchor.Y - opposite.Y) * clearance / edgeLength, (opposite.X - anchor.X) * clearance / edgeLength)
			: point;
	}

	private void DrawCurveGuide(PdfPoint anchor, PdfPoint point, double scale, Brush stroke)
	{
		var from = CalloutDip(anchor);
		var to = CalloutDip(point);
		AppendAnnotationElement(new Line
		{
			X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = stroke, StrokeThickness = scale,
			StrokeDashArray = new DoubleCollection { 2.5, 2.5 }, Opacity = .75,
			IsHitTestVisible = false, Tag = "hl-band:seladorn"
		});
	}

	private void DrawCurveGrip(Canvas layer, PdfPoint at, double size, Brush stroke, Brush fill, bool boxed)
	{
		Shape grip = boxed ? new Rectangle() : new Ellipse();
		grip.Width = grip.Height = size;
		grip.Stroke = stroke;
		grip.Fill = fill;
		grip.StrokeThickness = size / 6;
		grip.IsHitTestVisible = false;
		grip.Tag = "hl-band:seladorn";
		var point = CalloutDip(at);
		Canvas.SetLeft(grip, point.X - size / 2);
		Canvas.SetTop(grip, point.Y - size / 2);
		AppendAnnotationElement(layer, grip);
	}
}
