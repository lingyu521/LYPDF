using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Point _marqueeStartOnScreen;
	private bool _marqueeUsesPointerRules;
	private bool _marqueeContainsOnly;
	private bool _marqueeHasTravel;
	private PdfDocument? _marqueeDocument;
	private int _marqueePage;
	private int _marqueeRotation;

	private static bool HasMarqueeTravel(Point start, Point end) =>
		Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) >= 4.0;

	private void BeginMarquee(Point contentPoint, bool pointerSelection = false, bool? addSelection = null, bool lasso = false)
	{
		var (x, y) = ToPagePt(contentPoint);
		if (!double.IsFinite(x) || !double.IsFinite(y))
			return;

		_marqueeActive = true;
		_marqueeUsesPointerRules = pointerSelection;
		_marqueeContainsOnly = false;
		_marqueeHasTravel = false;
		_marqueeAddSelection = addSelection ?? AnnotationMultiSelectionDown();
		_marqueeDocument = _doc;
		_marqueePage = _page;
		_marqueeRotation = _rotation;
		_marqueeStartOnScreen = contentPoint;
		_marqueeStart = _marqueeEnd = new PdfPoint(x, y);
		_lassoPoints = lasso ? [_marqueeStart] : null;
	}

	private void UpdateMarquee(Point contentPoint, bool final = false)
	{
		if (!_marqueeActive)
			return;
		if (_marqueeUsesPointerRules && (_doc != _marqueeDocument || _page != _marqueePage || _rotation != _marqueeRotation))
		{
			CancelMarquee();
			return;
		}
		var (x, y) = ToPagePt(contentPoint);
		if (!double.IsFinite(x) || !double.IsFinite(y))
			return;

		_marqueeEnd = new PdfPoint(x, y);
		if (_lassoPoints != null)
		{
			_marqueeHasTravel |= HasMarqueeTravel(_marqueeStartOnScreen, contentPoint);
			SampleLasso(_marqueeEnd, final);
			return;
		}
		_marqueeHasTravel = HasMarqueeTravel(_marqueeStartOnScreen, contentPoint);
		if (_marqueeUsesPointerRules && !_marqueeHasTravel)
		{
			RemoveMarqueeBand();
			return;
		}

		// ContentHost stays aligned to the screen when the page is rotated.
		bool containsOnly = _marqueeUsesPointerRules &&
			contentPoint.X > _marqueeStartOnScreen.X && contentPoint.Y > _marqueeStartOnScreen.Y;
		if (_marqueeBand == null)
		{
			_marqueeBand = new Rectangle
			{
				Stroke = new SolidColorBrush(Colors.DodgerBlue),
				StrokeThickness = 1.0 / Math.Max(1E-06, _zoom),
				IsHitTestVisible = false,
				StrokeDashArray = MarqueeDashes(containsOnly),
				Tag = "hl-band:marquee"
			};
			AnnotLayer.Children.Add(_marqueeBand);
		}
		else if (containsOnly != _marqueeContainsOnly)
			_marqueeBand.StrokeDashArray = MarqueeDashes(containsOnly);
		_marqueeContainsOnly = containsOnly;
		_marqueeBand.Width = ViewportZoomMath.PtToDip(Math.Abs(x - _marqueeStart.X));
		_marqueeBand.Height = ViewportZoomMath.PtToDip(Math.Abs(y - _marqueeStart.Y));
		Canvas.SetLeft(_marqueeBand, ViewportZoomMath.PtToDip(Math.Min(_marqueeStart.X, x)));
		Canvas.SetTop(_marqueeBand, ViewportZoomMath.PtToDip(Math.Min(_marqueeStart.Y, y)));
	}

	private static DoubleCollection MarqueeDashes(bool containsOnly) =>
		containsOnly ? new DoubleCollection() : new DoubleCollection { 4.0, 3.0 };

	private void RemoveMarqueeBand()
	{
		if (_marqueeBand == null)
			return;
		AnnotLayer.Children.Remove(_marqueeBand);
		_marqueeBand = null;
	}

	private bool CancelMarquee()
	{
		if (!_marqueeActive)
			return false;
		_marqueeActive = false;
		_marqueeDocument = null;
		_lassoPoints = null;
		if (_lassoBand != null)
		{
			AnnotLayer.Children.Remove(_lassoBand);
			_lassoBand = null;
		}
		RemoveMarqueeBand();
		return true;
	}

	private bool CancelPointerMarquee() => _marqueeUsesPointerRules && CancelMarquee();

	private void EndMarquee()
	{
		var outline = _lassoPoints;
		if (!CancelMarquee())
			return;
		if (outline != null && _annotTool == LassoTool)
			SetAnnotTool(null);
		if (!_marqueeAddSelection)
		{
			ClearSelection();
			SetFindHits(null);
			ClearEmbeddedImageSelection();
		}
		var lasso = outline is { Count: >= 3 } ? new LassoRegion(outline) : null;
		double minimumLassoSpan = 3.0 / Math.Max(0.01, DrawingPixelsPerPoint);
		if (!_marqueeHasTravel || (outline != null &&
			(lasso == null || lasso.Bounds.Right - lasso.Bounds.Left < minimumLassoSpan ||
			 lasso.Bounds.Bottom - lasso.Bounds.Top < minimumLassoSpan)))
		{
			if (!_marqueeAddSelection)
			{
				SelectAnnot(null);
				TxtStatus.Text = UiText.L("已清除选择");
				if (_marqueeUsesPointerRules && !_marqueeHasTravel && CursorModeNow == CursorMode.Select)
					_ = ObserveReaderWorkAsync(PickExternalAnnotationFromReadingAsync(_marqueeStartOnScreen,
						CursorMode.Select, showProperties: true), "SELECT-STYLED-LINE");
			}
			return;
		}

		if (!_annotationsVisible) return;
		var box = lasso?.Bounds ?? new MarqueeBox(_marqueeStart, _marqueeEnd);
		string? editedGroup = AnnotationGroupEditActive ? _annotationEditingGroupId : null;
		var rejectedGroups = new HashSet<string>(StringComparer.Ordinal);
		var hits = new List<AnnotSpec>();
		foreach (AnnotSpec annotation in AnnotsHere)
		{
			if (annotation.PageMeasurementScale != null || annotation.Type == "reply")
				continue;
			if (MarqueeMatches(annotation, box, _marqueeContainsOnly, lasso))
				hits.Add(annotation);
			else if (_marqueeContainsOnly && !string.IsNullOrEmpty(annotation.GroupId) && annotation.GroupId != editedGroup)
				rejectedGroups.Add(annotation.GroupId);
		}
		hits.RemoveAll(a => a.GroupId != null && rejectedGroups.Contains(a.GroupId));
		var selection = _marqueeAddSelection ? GetSelectedAnnotationSet().Union(hits).ToList() : hits;
		// In a mixed marquee the topmost mark can be a shape. Keep the shared
		// text controls reachable when the user has selected several labels.
		var primary = selection.Count(a => a.Type == "text") >= 2 ? selection.Last(a => a.Type == "text") : null;
		SelectAnnotationSet(selection, primary);
		FocusSelectedTextOnCanvas();
		int count = _annotationSelectedIds.Count;
		TxtStatus.Text = count == 0 ? UiText.L("框选：未命中任何批注") : UiText.LF($"已选中 {count} 个批注");
		Logger.Info($"[MARQUEE] 框选 {(_marqueeContainsOnly ? "包含" : "相交")} 命中={hits.Count} 选中={count}");
	}

	private readonly record struct MarqueeBox(double Left, double Top, double Right, double Bottom)
	{
		public MarqueeBox(PdfPoint a, PdfPoint b) : this(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)) { }

		public bool Contains(PdfPoint p, double margin = 0.0) =>
			p.X >= Left + margin && p.X <= Right - margin && p.Y >= Top + margin && p.Y <= Bottom - margin;

		public bool Overlaps(MarqueeBox other) =>
			other.Left <= Right && other.Right >= Left && other.Top <= Bottom && other.Bottom >= Top;

		public bool TouchesSegment(PdfPoint a, PdfPoint b, double radius)
		{
			if (Math.Min(a.X, b.X) > Right + radius || Math.Max(a.X, b.X) < Left - radius ||
				Math.Min(a.Y, b.Y) > Bottom + radius || Math.Max(a.Y, b.Y) < Top - radius)
				return false;

			double enter = 0.0;
			double leave = 1.0;
			if (ClipAxis(a.X, b.X, Left, Right, ref enter, ref leave) &&
				ClipAxis(a.Y, b.Y, Top, Bottom, ref enter, ref leave))
				return true;
			if (radius <= 0.0)
				return false;

			return DistanceSquared(a) <= radius * radius || DistanceSquared(b) <= radius * radius ||
				DistToSeg(Left, Top, a, b) <= radius || DistToSeg(Right, Top, a, b) <= radius ||
				DistToSeg(Left, Bottom, a, b) <= radius || DistToSeg(Right, Bottom, a, b) <= radius;
		}

		private double DistanceSquared(PdfPoint p)
		{
			double dx = p.X - Math.Clamp(p.X, Left, Right);
			double dy = p.Y - Math.Clamp(p.Y, Top, Bottom);
			return dx * dx + dy * dy;
		}

		private static bool ClipAxis(double start, double end, double min, double max, ref double enter, ref double leave)
		{
			double delta = end - start;
			if (delta == 0.0)
				return start >= min && start <= max;
			double near = (min - start) / delta;
			double far = (max - start) / delta;
			enter = Math.Max(enter, Math.Min(near, far));
			leave = Math.Min(leave, Math.Max(near, far));
			return enter <= leave;
		}
	}

	private bool MarqueeMatches(AnnotSpec annotation, MarqueeBox box, bool containsOnly, LassoRegion? lasso = null)
	{
		var points = annotation.Pts;
		double radius = Math.Max(0.0, annotation.Thickness / 2.0);
		bool found = false;

		bool Box(MarqueeBox shape) => lasso != null
			? lasso.Hits([new(shape.Left, shape.Top), new(shape.Right, shape.Top),
				new(shape.Right, shape.Bottom), new(shape.Left, shape.Bottom)], true, true, 0)
			: containsOnly
			? box.Contains(new PdfPoint(shape.Left, shape.Top)) && box.Contains(new PdfPoint(shape.Right, shape.Bottom))
			: box.Overlaps(shape);

		bool Path(IReadOnlyList<PdfPoint> path, bool closed = false, bool filled = false, double stroke = 0.0)
		{
			if (path.Count == 0)
				return containsOnly;
			found = true;
			if (lasso != null)
				return lasso.Hits(path, closed, filled, stroke);
			if (containsOnly)
				return path.All(p => box.Contains(p, stroke));
			if (path.Count == 1)
				return box.TouchesSegment(path[0], path[0], stroke);
			for (int i = 0; i < path.Count; i++)
			{
				if (box.Contains(path[i]) ||
					((i > 0 || closed) && box.TouchesSegment(path[i == 0 ? path.Count - 1 : i - 1], path[i], stroke)))
					return true;
			}
			return filled && PointInPolygon(box.Left, box.Top, path);
		}

		bool Segment(PdfPoint start, PdfPoint end)
		{
			found = true;
			if (lasso != null)
				return lasso.Hits([start, end], false, false, radius);
			return containsOnly ? box.Contains(start, radius) && box.Contains(end, radius)
				: box.TouchesSegment(start, end, radius);
		}

		// Each part must fit for window selection. One part suffices for crossing selection.
		bool Decide(bool match) => match != containsOnly;

		if (annotation.Measurement is { } measurement && points.Count > 0)
		{
			if (Decide(Path(MeasurementGeometry.LabelFrame(annotation, MeasurementLabelRotation(annotation)), closed: true, filled: true)))
				return !containsOnly;
			foreach (var (start, end) in MeasurementGeometry.DimensionSegments(annotation))
			{
				if (Decide(Segment(start, end)))
					return !containsOnly;
			}
			if (MeasurementGeometry.IsLinearDimension(measurement.Kind))
				return containsOnly && found;
		}

		switch (annotation.Type)
		{
			case "arc":
				return Path(ArcSelectionPath(annotation), annotation.HasFillContent, annotation.HasFillContent, radius);
			case "line":
			case "pen":
			case "polyline":
			case "polygon":
			case "rect":
			case "ellipse":
				if (points.Count == 0)
					break;
				bool closed = annotation.Type is "rect" or "ellipse" or "polygon";
				var original = annotation.Type is "rect" or "ellipse" ? ShapeOutline(annotation) :
					annotation.CurveSegments is { Count: > 0 } ? AnnotationCurveGeometry.Sample(annotation).ToList() : points;
				var outline = RevisionCloudGeometry.Create(annotation)?.Sample().ToList() ??
					(annotation.LineStyle == LineStyles.Wavy ? AnnotationStrokeGeometry.WaveWithEndings(annotation, original, closed) : original);
				bool filled = closed && annotation.HasFillContent && annotation.FillOpacity > 0;
				if (Decide(Path(outline, closed, filled && ReferenceEquals(outline, original), radius)) ||
					(filled && !ReferenceEquals(outline, original) && Decide(Path(original, closed: true, filled: true))))
					return !containsOnly;
				if (annotation.Type is "line" or "polyline")
				{
					if (Decide(Arrow(original, annotation.Arrow)) ||
						(annotation.ArrowTail != ArrowStyles.None && Decide(Arrow(original.AsEnumerable().Reverse().ToArray(), annotation.ArrowTail, start:true))))
						return !containsOnly;
				}
				break;
			case "text" when points.Count >= 2:
				if (annotation.HasCallout)
				{
					var cloudShape = annotation.Callout == AnnotationCallout.Cloud ? AnnotationCalloutGeometry.CloudShape(annotation) : null;
					var cloud = cloudShape == null ? null : RevisionCloudGeometry.Create(cloudShape);
					foreach (var leader in AnnotationCalloutGeometry.Leaders(annotation, cloud))
					{
						var route = annotation.LineStyle == LineStyles.Wavy
							? AnnotationStrokeGeometry.Wave(leader, closed: false, annotation.Thickness) : (IReadOnlyList<PdfPoint>)leader;
						if (Decide(Path(route, stroke: radius)))
							return !containsOnly;
						if (annotation.Callout == AnnotationCallout.Arrow)
						{
							var ending = AnnotationCalloutGeometry.Arrow(annotation, leader);
							bool filledArrow = annotation.Arrow is not (ArrowStyles.Hollow or ArrowStyles.HollowCircle);
							if (Decide(Path(ending, annotation.Arrow != ArrowStyles.Hollow, filledArrow, radius)))
								return !containsOnly;
						}
					}
					if (cloudShape != null)
					{
						var boundary = cloudShape.CurveSegments is { Count: > 0 } ? AnnotationCurveGeometry.Sample(cloudShape)
							: AnnotationCalloutGeometry.CloudCorners(annotation);
						if (Decide(Path(cloud?.Sample().ToArray() ?? boundary, closed: true, stroke: cloudShape.Thickness / 2)))
							return !containsOnly;
					}
				}
				return Path(TextAnnotationGeometry.Frame(annotation), closed: true, filled: true);
			case "underline":
			case "strikeout":
				foreach (TextMarkupBand band in TextMarkupOrientation.Bands(annotation))
				{
					var (start, end) = TextMarkupOrientation.Line(annotation, band);
					if (Decide(Segment(start, end)))
						return !containsOnly;
				}
				break;
			case "squiggly":
				foreach (TextMarkupBand band in TextMarkupOrientation.Bands(annotation))
				{
					foreach (WaveBezier wave in TextMarkupOrientation.Wave(annotation, band))
					{
						if (Decide(Path([wave.Start, PointOnCurve(wave, 0.25), PointOnCurve(wave, 0.5),
							PointOnCurve(wave, 0.75), wave.End], stroke: radius)))
							return !containsOnly;
					}
				}
				break;
			case "highlight":
				foreach (var band in TextMarkupOrientation.Bands(annotation))
				{
					if (Decide(Path(band.Quad.Corners(), closed: true, filled: true)))
						return !containsOnly;
				}
				break;
			default:
				var (left, top, right, bottom) = AnnotBoundsPt(annotation);
				return left <= right && top <= bottom && Box(new MarqueeBox(left, top, right, bottom));
		}
		return containsOnly && found;

		bool Arrow(IReadOnlyList<PdfPoint> path, ArrowStyles style, bool start = false)
		{
			if (style == ArrowStyles.None)
				return containsOnly;
			bool filled = style is not (ArrowStyles.Hollow or ArrowStyles.HollowCircle);
			var ending = annotation.ImportedPolylineStroke?.ActiveEnding(style,start);
			var shape = ending?.Shape(path, annotation.Thickness) ?? AnnotationStrokeGeometry.Arrow(path, style, annotation.Thickness);
			return Path(shape, closed: ending?.Open != true, filled, filled ? 0.0 : radius);
		}
	}

	private static PdfPoint PointOnCurve(WaveBezier curve, double t)
	{
		double u = 1.0 - t;
		double a = u * u * u;
		double b = 3.0 * u * u * t;
		double c = 3.0 * u * t * t;
		double d = t * t * t;
		return new PdfPoint(a * curve.Start.X + b * curve.Control1.X + c * curve.Control2.X + d * curve.End.X,
			a * curve.Start.Y + b * curve.Control1.Y + c * curve.Control2.Y + d * curve.End.Y);
	}
}
