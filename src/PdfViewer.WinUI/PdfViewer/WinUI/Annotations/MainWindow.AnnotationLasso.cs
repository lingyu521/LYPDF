using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Point = Windows.Foundation.Point;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const string LassoTool = "lasso";
	private List<PdfPoint>? _lassoPoints;
	private Polygon? _lassoBand;

	private void Lasso_Click(object sender, RoutedEventArgs args) => ToggleAnnotationLasso();

	private void ToggleAnnotationLasso()
	{
		if (_doc == null)
		{
			RefreshModeUi();
			return;
		}
		if (_annotTool == LassoTool)
		{
			SetAnnotTool(null);
			return;
		}
		if (CursorModeNow != CursorMode.Select)
			SetCursorMode(CursorMode.Select);
		SetAnnotTool(LassoTool);
		Scroller.Focus(FocusState.Programmatic);
	}

	private void SampleLasso(PdfPoint point, bool final)
	{
		var points = _lassoPoints!;
		double minimum = final ? 0.01 : 2.0 / Math.Max(0.01, DrawingPixelsPerPoint);
		if (MeasurementGeometry.Distance(points[^1], point) < minimum)
			return;
		var band = _lassoBand;
		if (band == null)
		{
			band = _lassoBand = new Polygon
			{
				Stroke = new SolidColorBrush(Colors.DodgerBlue),
				Fill = new SolidColorBrush(ColorHelper.FromArgb(25, 30, 144, 255)),
				StrokeThickness = 1.0 / Math.Max(1E-06, _zoom), StrokeDashArray = [4, 3],
				IsHitTestVisible = false, Tag = "hl-band:marquee"
			};
			band.Points.Add(CalloutDip(points[0]));
			AnnotLayer.Children.Add(band);
		}
		// Bound prolonged pointer input, keeping the latest vertex and the origin.
		if (points.Count >= 2048)
		{
			_lassoPoints = points = points.Where((_, i) => i % 2 == 0 || i == points.Count - 1).ToList();
			band.Points.Clear();
			foreach (var sampled in points)
				band.Points.Add(CalloutDip(sampled));
		}
		points.Add(point);
		band.Points.Add(CalloutDip(point));
		if (band.Parent != AnnotLayer)
			AnnotLayer.Children.Add(band);
	}

	private sealed class LassoRegion(IReadOnlyList<PdfPoint> outline)
	{
		public MarqueeBox Bounds { get; } = new(outline.Min(p => p.X), outline.Min(p => p.Y),
			outline.Max(p => p.X), outline.Max(p => p.Y));

		private static double Turn(PdfPoint a, PdfPoint b, PdfPoint c) =>
			(b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

		private static bool Crosses(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d, double radius)
		{
			if (Math.Max(a.X, b.X) + radius < Math.Min(c.X, d.X) ||
				Math.Max(c.X, d.X) + radius < Math.Min(a.X, b.X) ||
				Math.Max(a.Y, b.Y) + radius < Math.Min(c.Y, d.Y) ||
				Math.Max(c.Y, d.Y) + radius < Math.Min(a.Y, b.Y))
				return false;
			if (Math.Sign(Turn(a, b, c)) != Math.Sign(Turn(a, b, d)) &&
				Math.Sign(Turn(c, d, a)) != Math.Sign(Turn(c, d, b)))
				return true;
			return DistToSeg(a.X, a.Y, c, d) <= radius || DistToSeg(b.X, b.Y, c, d) <= radius ||
				DistToSeg(c.X, c.Y, a, b) <= radius || DistToSeg(d.X, d.Y, a, b) <= radius;
		}

		public bool Hits(IReadOnlyList<PdfPoint> path, bool closed, bool filled, double radius)
		{
			var bounds = new MarqueeBox(path.Min(p => p.X) - radius, path.Min(p => p.Y) - radius,
				path.Max(p => p.X) + radius, path.Max(p => p.Y) + radius);
			if (!Bounds.Overlaps(bounds))
				return false;
			if (path.Any(p => Bounds.Contains(p) && PointInPolygon(p.X, p.Y, outline)) ||
				(filled && outline.Any(p => bounds.Contains(p) && PointInPolygon(p.X, p.Y, path))))
				return true;
			for (int i = 0; i < path.Count; i++)
			{
				if (i == 0 && !closed && path.Count > 1)
					continue;
				var start = path[(i + path.Count - 1) % path.Count];
				for (int j = 0; j < outline.Count; j++)
					if (Crosses(start, path[i], outline[j], outline[(j + 1) % outline.Count], radius))
						return true;
			}
			return false;
		}
	}
}
