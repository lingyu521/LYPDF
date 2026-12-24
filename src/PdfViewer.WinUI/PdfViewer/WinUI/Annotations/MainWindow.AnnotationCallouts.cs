using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using Point = Windows.Foundation.Point;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const string ArrowCalloutTool = "callout";
	private const string CloudCalloutTool = "cloudcallout";
	private const string RectCloudCalloutTool = "rectcloudcallout";
	private bool CloudCalloutActive => _annotTool is CloudCalloutTool or RectCloudCalloutTool;
	private bool PickingRectCloudCallout => _annotTool == RectCloudCalloutTool && !_calloutCloudReady && _inlineTextEditor == null;
	private Canvas? _inlineCalloutVisual;
	private bool _calloutCloudReady;

	private bool CloudCalloutPickingVertices =>
		_annotTool == CloudCalloutTool && !_annotDragging && !_calloutCloudReady && _inlineTextEditor == null;

	private static bool IsCalloutTool(string? tool) => tool is ArrowCalloutTool or CloudCalloutTool or RectCloudCalloutTool;

	private static AnnotSpec PrepareCalloutWrite(AnnotSpec spec)
	{
		if (spec.Type != "text" || (spec.HasCallout && spec.CalloutPortPosition == null) ||
			spec.RasterBgra != null || spec.TextOutline is { Count: > 0 } ||
			string.IsNullOrWhiteSpace(spec.Text))
			return spec;
		var options = AnnotPdfReader.JsonOptions;
		var prepared = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(spec, options), options);
		if (prepared == null || !RegenerateText(prepared, keepFrameSize: true))
			throw new System.IO.IOException("Cannot generate the PDF callout text appearance.");
		return prepared;
	}

	private string CalloutPrompt() => PickingRectCloudCallout ? TwoPointDrawingPrompt() : CloudCalloutActive
		? _calloutCloudReady ? UiText.L("点击文字框位置")
			: UiText.L("逐点绘制云线，按 Enter 闭合。按住 Ctrl 可拖出矩形云线")
		: _polyPts.Count == 0 ? UiText.L("点击引线指向的位置，按 Esc 取消") : UiText.L("点击文字框位置");

	private void PickCalloutPoint(PdfPoint point)
	{
		if (_polyPts.Count == 0)
		{
			_polyPts.Add(point);
			PreviewCallout(point);
			TxtStatus.Text = CalloutPrompt();
			return;
		}

		var spec = BuildCallout(point);
		StampGhostLayer.Children.Clear();
		_polyPts.Clear();
		_calloutCloudReady = false;
		BeginInlineText(spec);
	}

	private void StartCalloutCloudRectangle(PdfPoint raw, PdfPoint snapped)
	{
		_annotDragging = true;
		_annotRawFrom = raw;
		_annotFrom = _annotTo = snapped;
		RefreshMultiPointPreview();
		TxtStatus.Text = UiText.L("拖动确定矩形云线的范围");
	}

	private void FinishCalloutCloudRectangle(PdfPoint point)
	{
		_annotDragging = false;
		_annotTo = point;
		if (Math.Abs(point.X - _annotFrom.X) >= AnnotationCalloutGeometry.MinimumCloudSide &&
			Math.Abs(point.Y - _annotFrom.Y) >= AnnotationCalloutGeometry.MinimumCloudSide)
		{
			_polyPts.Clear();
			_polyPts.AddRange([_annotFrom, point]);
			_calloutCloudReady = true;
			_polyHasHover = false;
			_multiPointRawHover = null;
			RefreshMultiPointPreview();
		}
		else if (PickingRectCloudCallout)
		{
			_polyPts.RemoveAt(1);
			TxtStatus.Text = DraftText("云线范围过小，请重新单击对角。", "Cloud too small. Pick the opposite corner again.");
			return;
		}
		PreviewCallout(point);
		TxtStatus.Text = CalloutPrompt();
	}

	private void FinishCalloutCloudPolygon()
	{
		if (!AnnotationCalloutGeometry.IsValidCloudPolygon(_polyPts))
		{
			TxtStatus.Text = UiText.L("云线引注需要至少三个有效节点，边线不能交叉。");
			return;
		}
		_calloutCloudReady = true;
		_polyHasHover = false;
		_multiPointRawHover = null;
		RefreshMultiPointPreview();
		PreviewCallout(_polyHover);
		TxtStatus.Text = CalloutPrompt();
	}

	private AnnotSpec BuildCallout(PdfPoint attach)
	{
		bool cloud = CloudCalloutActive;
		const double width = 150;
		double rotation = -((_doc?.GetPageRotation(_page) ?? 0) * 90 + NormRot());
		var spec = new AnnotSpec
		{
			Type = "text", Callout = cloud ? AnnotationCallout.Cloud : AnnotationCallout.Arrow,
			Pts = [attach, attach, attach, .. _polyPts], Rotation = rotation,
			TextFrame = true, TextWrapLineScale = 1.15, TextBoxMinWidth = width, TextBoxWidth = width,
			Color = _annotStroke, Thickness = AnnotSpec.DefaultStrokePoints, Arrow = cloud ? ArrowStyles.None : ArrowStyles.Hollow
		};
		// Use the same height for the hover preview, leader landing and first edit.
		ApplyAnnoDefault(spec);
		double height = spec.TextBoxMinHeight > 0 ? spec.TextBoxMinHeight : TextAnnotationGeometry.ContentHeight(spec);
		spec.TextBoxHeight = height;
		var target = AnnotationPlacement.Rotate(AnnotationCalloutGeometry.TargetCenter(spec), attach, -rotation);
		double dx = target.X - attach.X;
		double dy = target.Y - attach.Y;
		var side = Math.Abs(dx) >= Math.Abs(dy)
			? (dx <= 0 ? CalloutAttachment.Left : CalloutAttachment.Right)
			: (dy <= 0 ? CalloutAttachment.Top : CalloutAttachment.Bottom);
		var origin = AnnotationPlacement.Rotate(side switch
		{
			CalloutAttachment.Left => attach.Offset(0, -height / 2),
			CalloutAttachment.Right => attach.Offset(-width, -height / 2),
			CalloutAttachment.Top => attach.Offset(-width / 2, 0),
			_ => attach.Offset(-width / 2, -height)
		}, attach, rotation);
		TextAnnotationGeometry.PlaceFrameAtOrigin(spec, origin);
		AnnotationCalloutGeometry.SetAttachment(spec, side, AnnotationCalloutGeometry.DefaultLandingLength);
		return spec;
	}

	private void PreviewCallout(PdfPoint hover)
	{
		StampGhostLayer.Children.Clear();
		StampGhostLayer.RenderTransform = AnnotLayer.RenderTransform;
		StampGhostLayer.Opacity = 0.65;
		bool cloud = CloudCalloutActive;
		if (_polyPts.Count != 0 && (!cloud || _calloutCloudReady))
		{
			var spec = BuildCallout(hover);
			DrawCalloutParts(StampGhostLayer, spec, 1);
			AddCalloutPath(StampGhostLayer, spec, TextAnnotationGeometry.Frame(spec), true, true, 1);
			return;
		}

		if (cloud && _annotDragging)
		{
			_annotTo = hover;
			PreviewCalloutRectangle(StampGhostLayer, hover, 1);
		}
	}

	private void PreviewCalloutRectangle(Canvas layer, PdfPoint opposite, double opacity)
	{
		var preview = new AnnotSpec
		{
			Type = "rect", Pts = [_annotFrom, opposite], LineStyle = LineStyles.RevisionCloud,
			Color = _annotStroke, Thickness = AnnotSpec.DefaultStrokePoints
		};
		DrawCalloutCloudOutline(layer, preview, RevisionCloudGeometry.Create(preview), opacity);
	}

	private void DrawCalloutParts(Canvas layer, AnnotSpec spec, double opacity, IReadOnlyList<PdfPoint>? frame = null)
	{
		RevisionCloudGeometry.Outline? cloud = null;
		if (spec.Callout == AnnotationCallout.Cloud)
		{
			var shape = AnnotationCalloutGeometry.CloudShape(spec);
			cloud = RevisionCloudGeometry.Create(shape);
			DrawCalloutCloudOutline(layer, shape, cloud, opacity);
		}

		foreach (var leader in AnnotationCalloutGeometry.Leaders(spec, cloud, frame))
			DrawLeader(layer, spec, leader, opacity);
	}

	private void DrawLeader(Canvas layer, AnnotSpec spec, IReadOnlyList<PdfPoint> leader, double opacity)
	{
		AddCalloutPath(layer, spec, leader, closed: false, styled: true, opacity, color: spec.EffectiveCalloutStrokeColor);
		var arrow = AnnotationCalloutGeometry.Arrow(spec, leader);
		if (arrow.Count != 0)
		{
			bool open = spec.Arrow == ArrowStyles.Hollow;
			bool filled = !open && spec.Arrow != ArrowStyles.HollowCircle;
			AddCalloutPath(layer, spec, arrow, closed: !open, styled: false, opacity, filled, spec.EffectiveCalloutStrokeColor);
		}
	}

	private void DrawCalloutCloudOutline(Canvas layer, AnnotSpec shape, RevisionCloudGeometry.Outline? outline, double opacity)
	{
		if (outline == null)
		{
			if (shape.CurveSegments is { Count: > 0 })
				AppendAnnotationElement(layer, CurveStroke(AnnotationCurveGeometry.Curves(shape), shape, opacity, true));
			else
				AddCalloutPath(layer, shape, ShapeOutline(shape), closed: true, styled: false, opacity);
			return;
		}
		var figure = new PathFigure { StartPoint = CalloutDip(outline.Curves[0].Start), IsClosed = true, IsFilled = false };
		foreach (var curve in outline.Curves)
			figure.Segments.Add(new BezierSegment
			{
				Point1 = CalloutDip(curve.Control1), Point2 = CalloutDip(curve.Control2), Point3 = CalloutDip(curve.End)
			});
		var geometry = new PathGeometry();
		geometry.Figures.Add(figure);
		AppendAnnotationElement(layer, new Path
		{
			Data = geometry, Stroke = new SolidColorBrush(ToColor(shape.Color)), Opacity = opacity,
			StrokeThickness = ViewportZoomMath.PtToDip(shape.Thickness), StrokeLineJoin = PenLineJoin.Round
		});
	}

	private static Point CalloutDip(PdfPoint point) => new(ViewportZoomMath.PtToDip(point.X), ViewportZoomMath.PtToDip(point.Y));

	private void AddCalloutPath(Canvas layer, AnnotSpec spec, IReadOnlyList<PdfPoint> points,
		bool closed, bool styled, double opacity, bool filled = false, uint? color = null)
	{
		var brush = new SolidColorBrush(ToColor(color ?? spec.Color));
		Shape shape = closed ? new Polygon() : new Polyline();
		var target = shape is Polygon polygon ? polygon.Points : ((Polyline)shape).Points;
		var path = styled && spec.LineStyle == LineStyles.Wavy
			? AnnotationStrokeGeometry.Wave(points, closed, spec.Thickness) : points;
		foreach (var p in path)
			target.Add(CalloutDip(p));
		shape.Stroke = brush;
		shape.StrokeThickness = ViewportZoomMath.PtToDip(spec.Thickness);
		shape.StrokeLineJoin = PenLineJoin.Round;
		shape.Fill = filled ? brush : null;
		shape.Opacity = opacity;
		if (styled && spec.LineStyle != LineStyles.Wavy)
			ApplyDash(shape, spec.LineStyle);
		AppendAnnotationElement(layer, shape);
	}

	private void DrawCalloutControls(AnnotSpec spec, double size, Brush stroke, Brush fill)
	{
		var controls = AnnotationCalloutGeometry.Controls(spec);
		int attachment = AnnotationCalloutGeometry.AttachmentControlIndex(spec);
		if (spec.HasPolygonCloud)
		{
			if (spec.CurveSegments is { Count: > 0 })
			{
				var path = CubicShape(AnnotationCurveGeometry.Curves(spec), true);
				path.Stroke = stroke;
				path.StrokeThickness = size / 8;
				path.StrokeDashArray = new DoubleCollection { 3, 3 };
				path.Tag = "hl-band:seladorn";
				AppendAnnotationElement(path);
			}
			else
			{
				var boundary = new Polygon
				{
					Stroke = stroke, StrokeThickness = size / 8,
					StrokeDashArray = new DoubleCollection { 3, 3 }, IsHitTestVisible = false, Tag = "hl-band:seladorn"
				};
				for (int i = 1; i < attachment; i++)
					boundary.Points.Add(CalloutDip(controls[i]));
				AppendAnnotationElement(boundary);
			}
		}
		for (int i = 0; i < controls.Count; i++)
		{
			if (!AnnotationCalloutGeometry.VisibleControl(spec, i)) continue;
			Shape grip = i == attachment
				? new Rectangle { RenderTransformOrigin = new Point(0.5, 0.5),
					RenderTransform = new RotateTransform { Angle = 45 } } : new Ellipse();
			grip.Width = grip.Height = size;
			grip.Stroke = stroke;
			grip.Fill = fill;
			grip.IsHitTestVisible = false;
			grip.Tag = "hl-band:seladorn";
			var point = CalloutDip(controls[i]);
			Canvas.SetLeft(grip, point.X - size / 2);
			Canvas.SetTop(grip, point.Y - size / 2);
			AppendAnnotationElement(grip);
		}
	}

	private static int HitCalloutControl(AnnotSpec spec, Point point, Func<PdfPoint, Point> toDip)
	{
		var controls = AnnotationCalloutGeometry.Controls(spec);
		int best = -1;
		double tolerance = 7;
		for (int i = 0; i < controls.Count; i++)
		{
			if (!AnnotationCalloutGeometry.VisibleControl(spec, i)) continue;
			double distance = Dist(toDip(controls[i]), point);
			if (distance <= tolerance)
			{
				best = i;
				tolerance = distance;
			}
		}
		return best;
	}

	private static bool HitCalloutDrawing(AnnotSpec spec, PdfPoint point)
	{
		double tolerance = 4 + spec.Thickness / 2;
		RevisionCloudGeometry.Outline? cloud = null;
		if (spec.Callout == AnnotationCallout.Cloud)
		{
			var shape = AnnotationCalloutGeometry.CloudShape(spec);
			var boundary = shape.CurveSegments is { Count: > 0 }
				? AnnotationCurveGeometry.Sample(shape) : AnnotationCalloutGeometry.CloudCorners(spec);
			cloud = RevisionCloudGeometry.Create(shape);
			if (Near(cloud?.Sample().ToArray() ?? boundary, true, 4 + shape.Thickness / 2))
				return true;
		}
		foreach (var leader in AnnotationCalloutGeometry.Leaders(spec, cloud))
		{
			var arrow = AnnotationCalloutGeometry.Arrow(spec, leader);
			if (Near(leader, false, tolerance) || Near(arrow, spec.Arrow != ArrowStyles.Hollow, tolerance))
				return true;
		}
		return false;

		bool Near(IReadOnlyList<PdfPoint> path, bool closed, double radius)
		{
			for (int i = closed ? 0 : 1; i < path.Count; i++)
				if (DistToSeg(point.X, point.Y, path[(i + path.Count - 1) % path.Count], path[i]) <= radius)
					return true;
			return false;
		}
	}

	private AnnotationVertexContext? _pendingLeader;

	private int LeaderAtPoint(AnnotSpec spec, PdfPoint point)
	{
		var cloud = spec.Callout == AnnotationCallout.Cloud
			? RevisionCloudGeometry.Create(AnnotationCalloutGeometry.CloudShape(spec)) : null;
		double distance = 7 / DrawingPixelsPerPoint + spec.Thickness / 2;
		int nearest = -1, index = 0;
		foreach (var line in AnnotationCalloutGeometry.Leaders(spec, cloud))
		{
			for (int i = line.Length - 1; i > 0; --i)
			{
				var d = DistToSeg(point.X, point.Y, line[i - 1], line[i]);
				if (d < distance)
				{
					distance = d;
					nearest = index;
				}
			}
			index++;
		}
		return nearest;
	}

	private void BeginAddLeader(AnnotationVertexContext context)
	{
		if (!AnnotationVertexContextCurrent(context) || _annotTool != null) return;
		_pendingLeader = context;
		Scroller.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
		TxtStatus.Text = UiText.L("单击放置引线箭头，Esc 取消");
	}

	private void CancelAddLeader()
	{
		if (_pendingLeader == null) return;
		_pendingLeader = null;
		StampGhostLayer.Children.Clear();
		UpdateStatus();
	}

	private bool HandlePendingLeader(Point position, bool place)
	{
		if (_pendingLeader is not { } context) return false;
		if (!AnnotationVertexContextCurrent(context) || _annotTool != null)
		{
			CancelAddLeader();
			return false;
		}
		StampGhostLayer.Children.Clear();
		if (!InContentBox(position)) return true;
		var (x, y) = ToPagePt(position);
		var tip = new PdfPoint(x, y);
		if (place)
		{
			CancelAddLeader();
			ChangeLeader(context, tip, -1);
		}
		else
		{
			StampGhostLayer.RenderTransform = AnnotLayer.RenderTransform;
			StampGhostLayer.Opacity = 1;
			DrawLeader(StampGhostLayer, context.Target, AnnotationCalloutGeometry.Branch(context.Target, tip), .7);
		}
		return true;
	}

	private sealed record LeaderState(PdfPoint[] Points, CalloutAttachment Attachment, int Extra, bool Removed)
	{
		public static LeaderState Read(AnnotSpec spec) =>
			new(spec.Pts.ToArray(), spec.CalloutAttachment, spec.ExtraLeaderCount, spec.PrimaryLeaderRemoved);
	}

	private void ChangeLeader(AnnotationVertexContext context, PdfPoint tip, int index)
	{
		if (!AnnotationVertexContextCurrent(context)) return;
		var spec = context.Target;
		var session = context.Session;
		int page = context.Page;
		string id = spec.Id;
		var before = LeaderState.Read(spec);
		if (!(index < 0 ? AnnotationCalloutGeometry.AddLeader(spec, tip)
						: AnnotationCalloutGeometry.RemoveLeader(spec, index))) return;
		var after = LeaderState.Read(spec);
		string label = index < 0 ? UiText.L("添加引线") : UiText.L("删除引线");
		session.Undo.Push(new LambdaCommand(label, _ => Apply(after), _ => Apply(before)));
		Apply(after);
		TxtStatus.Text = UiText.LF($"{label}（可撤销）");

		void Apply(LeaderState state)
		{
			if (!session.AnnotsByPage.TryGetValue(page, out var list) ||
				list.FirstOrDefault(s => s.Id == id) is not { } target) return;
			target.Pts = state.Points.ToList();
			target.CalloutAttachment = state.Attachment;
			target.ExtraLeaderCount = state.Extra;
			target.PrimaryLeaderRemoved = state.Removed;
			if (session != _s) return;
			RefreshCommittedGeometry(target);
			RefreshPropPanel();
			UpdateStatus();
		}
	}
}
