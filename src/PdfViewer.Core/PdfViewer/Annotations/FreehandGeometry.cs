using System;
using System.Collections.Generic;

namespace PdfViewer.Annotations;

public static class FreehandGeometry
{
	// Distances are multiples of the physical pointer sampling threshold.
	private const int KnotSpacing = 7;
	private const int FilterTapsPerSide = 7;
	private const int TapSpacing = 3;
	private const int MaxLookAhead = FilterTapsPerSide * TapSpacing + 1;
	private const double MaxTrim = 12;
	private const double Flatness = 0.2;
	private const double Epsilon = 1e-8;

	// Only process newly sampled strokes. Preview, InkList, hit testing and the
	// PDF appearance must use the same points, including at the two ends.
	public static List<PdfPoint> Smooth(IReadOnlyList<PdfPoint> input, double tolerance)
	{
		var points = new List<PdfPoint>(input.Count);
		double step = double.IsFinite(tolerance) ? Math.Max(0, tolerance) : 0;
		// Keep the pointer-up coordinate even if it is below the move threshold.
		foreach (var p in input)
		{
			if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
				continue;
			if (points.Count == 0 || Distance(points[^1], p) > Epsilon)
				points.Add(p);
		}
		if (points.Count < 3 || step == 0)
			return points;

		// The input gate is 0.35 physical pixels. Use distances, not a fixed
		// number of pointer events, so slow strokes get the same noise filter.
		var result = new List<PdfPoint>(points.Count) { points[0] };
		int start = 0;
		for (int i = 1; i < points.Count; i++)
		{
			if (i < points.Count - 1 && !IsCorner(points, i, step))
				continue;
			FitSpan(points, start, i, step, result);
			start = i;
		}
		return result.Count >= 2 ? result : points;
	}

	private static bool IsCorner(List<PdfPoint> points, int i, double step)
	{
		// A single pixel stair step can turn by 90 degrees. Require a turn
		// both locally and across longer arms before pinning this vertex.
		var p = points[i];
		if (!SharpTurn(points[i - 1], p, points[i + 1]))
			return false;
		double radius = Math.Max(2 * KnotSpacing * step, 2 * Math.Min(Distance(points[i - 1], p), Distance(p, points[i + 1])));
		var a = Along(points, i, 0, radius);
		var b = Along(points, i, points.Count - 1, radius);
		return Distance(a, p) >= KnotSpacing * step && Distance(b, p) >= KnotSpacing * step && SharpTurn(a, p, b);
	}

	private static bool SharpTurn(PdfPoint a, PdfPoint p, PdfPoint b) =>
		(p.X - a.X) * (b.X - p.X) + (p.Y - a.Y) * (b.Y - p.Y) <= 0.5 * Distance(a, p) * Distance(p, b);

	private static PdfPoint Along(List<PdfPoint> points, int i, int end, double distance)
	{
		int direction = Math.Sign(end - i);
		// Pointer moves are spaced by at least one step, except for the
		// final release. Bound the work even for denser synthetic input.
		for (int visited = 0; i != end && visited < MaxLookAhead; visited++)
		{
			var a = points[i];
			i += direction;
			var b = points[i];
			double length = Distance(a, b);
			if (distance <= length)
				return Lerp(a, b, distance / length);
			distance -= length;
		}
		return points[i];
	}

	private static PdfPoint Filter(List<PdfPoint> points, int i, int start, int end, double step)
	{
		// Symmetric triangular kernel, clipped to this side of any corner.
		var p = points[i];
		double dx = 0, dy = 0, weight = FilterTapsPerSide + 1;
		for (int k = 1; k <= FilterTapsPerSide; k++)
		{
			double radius = TapSpacing * k * step;
			var a = Along(points, i, start, radius);
			var b = Along(points, i, end, radius);
			// Keep a small loop or a tight letter from collapsing into its chord.
			if (k >= 4 && SharpTurn(a, p, b))
				break;
			weight += 2 * (FilterTapsPerSide + 1 - k);
			dx += (FilterTapsPerSide + 1 - k) * ((a.X - p.X) + (b.X - p.X));
			dy += (FilterTapsPerSide + 1 - k) * ((a.Y - p.Y) + (b.Y - p.Y));
		}
		return p.Offset(dx / weight, dy / weight);
	}

	private static void FitSpan(List<PdfPoint> points, int start, int end, double step, List<PdfPoint> result)
	{
		var last = points[start];
		var control = last;
		var previous = last;
		bool hasControl = false;
		for (int i = start + 1; i <= end; i++)
		{
			if (i != end && Distance(last, points[i]) < KnotSpacing * step)
				continue;
			last = points[i];
			var next = i == end ? last : Filter(points, i, start, end, step);
			// Round the join with a quadratic Bezier. Limit the trimmed part
			// of long edges so fast, sparse input cannot cut a large corner.
			if (hasControl)
				RoundJoin(result, previous, control, next, step);
			previous = control;
			hasControl = true;
			control = next;
		}
		Add(result, points[end]);
	}

	private static void RoundJoin(List<PdfPoint> result, PdfPoint previous, PdfPoint control, PdfPoint next, double step)
	{
		double left = Distance(control, previous), right = Distance(control, next);
		if (left < Epsilon || right < Epsilon)
			return;
		var a = Lerp(control, previous, Math.Min(0.5, MaxTrim * step / left));
		var b = Lerp(control, next, Math.Min(0.5, MaxTrim * step / right));
		double deviation = Distance(control, Lerp(a, b, 0.5)) * 0.5;
		int segments = Math.Clamp((int)Math.Ceiling(Math.Sqrt(deviation / (Flatness * step))), 1, 6);
		Add(result, a);
		for (int j = 1; j < segments; j++)
		{
			double t = (double)j / segments;
			Add(result, Lerp(Lerp(a, control, t), Lerp(control, b, t), t));
		}
		Add(result, b);
	}

	private static void Add(List<PdfPoint> points, PdfPoint p)
	{
		var last = points[^1];
		if (Distance(last, p) < Epsilon)
			return;
		if (points.Count >= 2)
		{
			// Don't inflate InkList with adjacent samples on a straight line.
			var a = points[^2];
			double dx = p.X - a.X, dy = p.Y - a.Y;
			double area = (last.X - a.X) * dy - (last.Y - a.Y) * dx;
			if (area * area <= Epsilon * Epsilon * (dx * dx + dy * dy) &&
				(last.X - a.X) * (p.X - last.X) + (last.Y - a.Y) * (p.Y - last.Y) >= 0)
			{
				points[^1] = p;
				return;
			}
		}
		points.Add(p);
	}

	private static PdfPoint Lerp(PdfPoint a, PdfPoint b, double t) =>
		a.Offset((b.X - a.X) * t, (b.Y - a.Y) * t);

	private static double Distance(PdfPoint a, PdfPoint b) =>
		Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
