using System;
using System.Collections.Generic;
using PdfViewer.Annotations;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const int ContinuousAnnotationViewportThreshold = 256;
	private const double ContinuousAnnotationViewportPadding = 96;

	private sealed class ContinuousAnnotationViewport(Rect coverage, double zoom, int firstElement)
	{
		public Rect Coverage { get; set; } = coverage;
		public double Zoom { get; set; } = zoom;
		public int FirstElement { get; } = firstElement;
		public Dictionary<AnnotSpec, Rect> Deferred { get; } = new();
	}

	private Rect? BeginContinuousAnnotationViewport(AnnotationVisualScene scene)
	{
		if (!_continuousReading || scene.Annotations.Count < ContinuousAnnotationViewportThreshold ||
			ContinuousInteractionInProgress || !TryGetContinuousAnnotationViewport(out Rect visible))
			return null;

		Rect coverage = PadContinuousAnnotationViewport(visible);
		Rect page = _continuousRects[_page];
		if (AnnotationAreaContains(coverage, page) || ContinuousAnnotationPageArea(coverage) is not Rect pageArea)
			return null;

		scene.Viewport = new(coverage, _zoom, AnnotLayer.Children.Count);
		return pageArea;
	}

	private void RefreshContinuousAnnotationViewport()
	{
		if (_annotationVisualScene is not { Viewport: { } viewport } scene || viewport.Deferred.Count == 0 ||
			!AnnotationSceneMatchesPage(scene) || !TryGetContinuousAnnotationViewport(out Rect visible))
			return;
		if (viewport.Zoom == _zoom && AnnotationAreaContains(viewport.Coverage, visible))
			return;

		viewport.Coverage = PadContinuousAnnotationViewport(visible);
		viewport.Zoom = _zoom;
		Rect? area = ContinuousAnnotationPageArea(viewport.Coverage);
		int insertion = viewport.FirstElement;
		foreach (AnnotSpec spec in scene.Annotations)
		{
			if (viewport.Deferred.TryGetValue(spec, out Rect bounds) &&
				(area is not Rect clip || AnnotationAreasOverlap(clip, bounds)))
			{
				int start = AnnotLayer.Children.Count;
				DrawSpec(spec);
				scene.Objects[spec] = MoveAppendedAnnotationElements(start, insertion);
				viewport.Deferred.Remove(spec);
			}
			insertion += scene.Objects[spec].Length;
		}
	}

	private bool TryGetContinuousAnnotationViewport(out Rect visible)
	{
		visible = default;
		if (!_continuousReading || (uint)_page >= (uint)_continuousRects.Count ||
			Scroller.ViewportWidth <= 0 || Scroller.ViewportHeight <= 0)
			return false;

		Rect presenter = ReadingViewportRectangle();
		visible = new(Scroller.HorizontalOffset, Scroller.VerticalOffset,
			Math.Max(Scroller.ViewportWidth, presenter.Width), Math.Max(Scroller.ViewportHeight, presenter.Height));
		return true;
	}

	private Rect? ContinuousAnnotationPageArea(Rect world)
	{
		Rect page = _continuousRects[_page];
		var start = ToPagePt(new Point(world.X - page.X, world.Y - page.Y));
		var end = ToPagePt(new Point(world.Right - page.X, world.Bottom - page.Y));
		if (!double.IsFinite(start.X) || !double.IsFinite(start.Y) ||
			!double.IsFinite(end.X) || !double.IsFinite(end.Y))
			return null;
		return new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
			Math.Abs(start.X - end.X), Math.Abs(start.Y - end.Y));
	}

	private static Rect PadContinuousAnnotationViewport(Rect area) =>
		new(area.X - ContinuousAnnotationViewportPadding, area.Y - ContinuousAnnotationViewportPadding,
			area.Width + 2 * ContinuousAnnotationViewportPadding, area.Height + 2 * ContinuousAnnotationViewportPadding);

	private static bool TryGetDeferredAnnotationBounds(AnnotSpec spec, out Rect bounds)
	{
		bounds = default;
		// Keep compound appearances on the existing path. Only postpone shapes with
		// conservative bounds that can be obtained directly from their model points.
		if (spec.Type is not ("line" or "polyline" or "rect" or "ellipse" or "polygon") ||
			spec.Pts.Count < 2 || spec.Measurement != null || spec.IsFillHighlight ||
			spec.FillStyle != FillStyles.None || spec.ExternalPattern != null ||
			UsesCustomClosedStroke(spec) || spec.Arrow != ArrowStyles.None || spec.ArrowTail != ArrowStyles.None)
			return false;

		var (left, top, right, bottom) = AnnotBoundsPt(spec);
		double margin = Math.Max(8, spec.Thickness * 8);
		if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) ||
			!double.IsFinite(bottom) || !double.IsFinite(margin))
			return false;
		bounds = new(left - margin, top - margin, right - left + 2 * margin, bottom - top + 2 * margin);
		return true;
	}

	private static bool AnnotationAreasOverlap(Rect a, Rect b) =>
		a.X <= b.Right && b.X <= a.Right && a.Y <= b.Bottom && b.Y <= a.Bottom;

	private static bool AnnotationAreaContains(Rect outer, Rect inner) =>
		outer.X <= inner.X && outer.Y <= inner.Y && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;
}
