using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Point = Windows.Foundation.Point;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const string ArrowCalloutTool = "callout";
	private const string CloudCalloutTool = "cloudcallout";
	private Canvas? _inlineCalloutVisual;

	private static bool IsCalloutTool(string? tool) => tool is ArrowCalloutTool or CloudCalloutTool;

	private string CalloutPrompt() => _annotTool == CloudCalloutTool && _polyPts.Count == 0
		? UiText.L("拖出云线范围，按 Esc 取消")
		: _polyPts.Count == 0 ? UiText.L("点击引线指向的位置，按 Esc 取消") : UiText.L("点击文字框位置");

	private void PickCalloutPoint(PdfPoint point)
	{
		if (_annotTool == CloudCalloutTool && _polyPts.Count == 0)
		{
			_annotDragging = true;
			_annotFrom = _annotTo = point;
			return;
		}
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
		BeginInlineText(spec);
	}

	private void FinishCalloutCloud(PdfPoint point)
	{
		_annotDragging = false;
		_annotTo = point;
		if (Math.Abs(point.X - _annotFrom.X) >= AnnotationCalloutGeometry.MinimumCloudSide &&
			Math.Abs(point.Y - _annotFrom.Y) >= AnnotationCalloutGeometry.MinimumCloudSide)
			_polyPts.AddRange([_annotFrom, point]);
		PreviewCallout(point);
		TxtStatus.Text = CalloutPrompt();
	}

	private AnnotSpec BuildCallout(PdfPoint attach)
	{
		bool cloud = _annotTool == CloudCalloutTool;
		const double width = 150, height = 38;
		double rotation = -((_doc?.GetPageRotation(_page) ?? 0) * 90 + NormRot());
		var spec = new AnnotSpec
		{
			Type = "text", Callout = cloud ? AnnotationCallout.Cloud : AnnotationCallout.Arrow,
			Pts = [attach, attach, attach, _polyPts[0]], Rotation = rotation,
			TextFrame = true, TextBoxMinWidth = width, TextBoxMinHeight = height, TextBoxWidth = width,
			TextBoxHeight = height, TextVerticalAlignment = 1,
			Color = _annotStroke, Thickness = _annotThickness, Arrow = cloud ? ArrowStyles.None : ArrowStyles.Hollow
		};
		if (cloud)
			spec.Pts.Add(_polyPts[1]);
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
		bool cloud = _annotTool == CloudCalloutTool;
		if (_polyPts.Count == (cloud ? 2 : 1))
		{
			var spec = BuildCallout(hover);
			DrawCalloutParts(StampGhostLayer, spec, 1);
			AddCalloutPath(StampGhostLayer, spec, TextAnnotationGeometry.Frame(spec), true, true, 1);
			return;
		}

		if (cloud && _annotDragging)
		{
			var preview = new AnnotSpec
			{
				Type = "rect", Pts = [_annotFrom, hover], LineStyle = LineStyles.RevisionCloud,
				Color = _annotStroke, Thickness = _annotThickness
			};
			DrawCalloutCloudOutline(StampGhostLayer, preview, RevisionCloudGeometry.Create(preview), 1);
		}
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

		var leader = AnnotationCalloutGeometry.Leader(spec, cloud, frame);
		AddCalloutPath(layer, spec, leader, closed: false, styled: true, opacity);
		var arrow = AnnotationCalloutGeometry.Arrow(spec, leader);
		if (arrow.Count != 0)
		{
			bool open = spec.Arrow == ArrowStyles.Hollow;
			bool filled = !open && spec.Arrow != ArrowStyles.HollowCircle;
			AddCalloutPath(layer, spec, arrow, closed: !open, styled: false, opacity, filled);
		}
	}

	private void DrawCalloutCloudOutline(Canvas layer, AnnotSpec shape, RevisionCloudGeometry.Outline? outline, double opacity)
	{
		if (outline == null)
		{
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
		layer.Children.Add(new Path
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
		layer.Children.Add(shape);
	}

	private void DrawCalloutControls(AnnotSpec spec, double size, Brush stroke, Brush fill)
	{
		var controls = AnnotationCalloutGeometry.Controls(spec);
		for (int i = 0; i < controls.Count; i++)
		{
			Shape grip = i == AnnotationCalloutGeometry.AttachmentControlIndex(spec)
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
			AnnotLayer.Children.Add(grip);
		}
	}

	private static int HitCalloutControl(AnnotSpec spec, Point point, Func<PdfPoint, Point> toDip)
	{
		var controls = AnnotationCalloutGeometry.Controls(spec);
		int best = -1;
		double tolerance = 7;
		for (int i = 0; i < controls.Count; i++)
		{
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
			var boundary = AnnotationCalloutGeometry.CloudCorners(spec);
			cloud = RevisionCloudGeometry.Create(AnnotationCalloutGeometry.CloudShape(spec));
			if (Near(cloud?.Sample().ToArray() ?? boundary, true))
				return true;
		}
		var leader = AnnotationCalloutGeometry.Leader(spec, cloud);
		var arrow = AnnotationCalloutGeometry.Arrow(spec, leader);
		return Near(leader, false) || Near(arrow, spec.Arrow != ArrowStyles.Hollow);

		bool Near(IReadOnlyList<PdfPoint> path, bool closed)
		{
			for (int i = closed ? 0 : 1; i < path.Count; i++)
				if (DistToSeg(point.X, point.Y, path[(i + path.Count - 1) % path.Count], path[i]) <= tolerance)
					return true;
			return false;
		}
	}
}
