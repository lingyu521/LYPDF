using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

/// <summary>Absolute cubic handles on the edge starting at the zero-based path vertex.</summary>
public readonly record struct AnnotationCurveSegment(int Edge, PdfPoint Control1, PdfPoint Control2);

public static class AnnotationCurveGeometry
{
	public const int MaxSegments = 8192;
	private const double QuarterEllipseControlLength = 0.5522847498307936;
	private const double DefaultVertexHandleLength = 36;

	public static bool Supports(AnnotSpec spec) =>
		spec.Measurement == null && (spec.Type is "polyline" or "polygon" || spec.HasPolygonCloud);

	public static int VertexOffset(AnnotSpec spec) => spec.HasPolygonCloud ? AnnotationCalloutGeometry.CloudVertexStart : 0;

	public static IReadOnlyList<PdfPoint> Vertices(AnnotSpec spec) => spec.HasPolygonCloud
		? spec.Pts.GetRange(AnnotationCalloutGeometry.CloudVertexStart, spec.ShapePointCount - AnnotationCalloutGeometry.CloudVertexStart)
		: spec.Pts;

	public static bool Closed(AnnotSpec spec) => spec.Type == "polygon" || spec.HasPolygonCloud;

	public static bool IsValid(AnnotSpec spec)
	{
		if (spec.CurveSegments is not { Count: > 0 } segments)
			return true;
		if (!Supports(spec) || segments.Count > MaxSegments)
			return false;
		int edges = spec.ShapePointCount - VertexOffset(spec) - (Closed(spec) ? 0 : 1);
		var used = new HashSet<int>();
		return segments.All(segment => segment.Edge >= 0 && segment.Edge < edges && used.Add(segment.Edge) &&
			IsPoint(segment.Control1) && IsPoint(segment.Control2));
	}

	public static WaveBezier[] Curves(AnnotSpec spec)
	{
		var vertices = Vertices(spec);
		int count = Math.Max(0, vertices.Count - (Closed(spec) ? 0 : 1));
		if (count == 0)
			return [];
		var segments = spec.CurveSegments?.ToLookup(segment => segment.Edge);
		var curves = new WaveBezier[count];
		for (int i = 0; i < count; i++)
		{
			var a = vertices[i];
			var b = vertices[(i + 1) % vertices.Count];
			var handles = segments?[i].FirstOrDefault();
			curves[i] = segments?.Contains(i) == true && handles is { } segment
				? new(a, segment.Control1, segment.Control2, b) : Line(a, b);
		}
		return curves;
	}

	/// <summary>The linear vertices and sampled curved edges, without a repeated closing vertex.</summary>
	public static IReadOnlyList<PdfPoint> Sample(AnnotSpec spec)
	{
		var vertices = Vertices(spec);
		if (spec.CurveSegments is not { Count: > 0 } segments || vertices.Count < 2)
			return vertices;
		var byEdge = segments.ToLookup(segment => segment.Edge);
		var points = new List<PdfPoint>(vertices.Count + segments.Count);
		int count = vertices.Count - (Closed(spec) ? 0 : 1);
		int steps = Math.Clamp(MaxSegments / segments.Count, 4, 32);
		for (int i = 0; i < count; i++)
		{
			var start = vertices[i];
			points.Add(start);
			if (!byEdge.Contains(i))
				continue;
			var s = byEdge[i].First();
			var curve = new WaveBezier(start, s.Control1, s.Control2, vertices[(i + 1) % vertices.Count]);
			for (int j = 1; j < steps; j++)
				points.Add(PointAt(curve, (double)j / steps));
		}
		if (!Closed(spec))
			points.Add(vertices[^1]);
		return points;
	}

	public static IEnumerable<PdfPoint> BoundsPoints(AnnotSpec spec)
	{
		if (spec.Type == "arc" && spec.Arc is { } arc)
		{
			var bounds = AnnotationArcGeometry.Bounds(arc, spec.HasFillContent);
			yield return new(bounds.X, bounds.Y);
			yield return new(bounds.X + bounds.Width, bounds.Y + bounds.Height);
		}
		foreach (var segment in spec.CurveSegments ?? [])
		{
			yield return segment.Control1;
			yield return segment.Control2;
		}
	}

	public static bool SetCurved(AnnotSpec spec, int edge, bool curved)
	{
		var points = Vertices(spec);
		if (!Supports(spec) || !ValidEdge(spec, edge, points.Count))
			return false;
		var list = spec.CurveSegments?.ToList() ?? [];
		int existing = list.FindIndex(segment => segment.Edge == edge);
		if (curved == (existing >= 0))
			return false;
		if (curved)
		{
			if (list.Count >= MaxSegments)
				return false;
			int endVertex = (edge + 1) % points.Count;
			var start = points[edge];
			var end = points[endVertex];
			double length = MeasurementGeometry.Distance(start, end);
			if (length <= 1E-6)
				return false;
			var (before, _) = VertexEdges(spec, edge, points.Count);
			var (_, after) = VertexEdges(spec, endVertex, points.Count);
			var startTangent = ExistingTangent(list, before, 2, start);
			var endTangent = ExistingTangent(list, after, 1, end);
			double dx = end.X - start.X, dy = end.Y - start.Y;
			bool startVertical = !startTangent.Equals(default)
				? Math.Abs(startTangent.Y) > Math.Abs(startTangent.X)
				: endTangent.Equals(default) || Math.Abs(endTangent.X) > Math.Abs(endTangent.Y);
			var startControl = startVertical
				? start.Offset(0, dy * QuarterEllipseControlLength)
				: start.Offset(dx * QuarterEllipseControlLength, 0);
			var endControl = startVertical
				? end.Offset(-dx * QuarterEllipseControlLength, 0)
				: end.Offset(0, -dy * QuarterEllipseControlLength);
			if (Math.Abs(dx) <= 1E-6 || Math.Abs(dy) <= 1E-6)
			{
				// A quarter ellipse with a zero radius is a line. Keep both grips distinct.
				startControl = start.Offset(dx / 3 - dy / 6, dy / 3 + dx / 6);
				endControl = end.Offset(-dx / 3 - dy / 6, -dy / 3 + dx / 6);
			}
			startControl = AlignInitialHandle(start, end, startControl, startTangent);
			endControl = AlignInitialHandle(end, start, endControl, endTangent);
			if (!IsPoint(startControl) || !IsPoint(endControl))
				return false;
			list.Add(new(edge, startControl, endControl));
		}
		else
			list.RemoveAt(existing);
		ApplySegments(spec, list);
		return true;
	}

	public static bool HasCurvedVertex(AnnotSpec spec, int pathVertex)
	{
		var vertices = Vertices(spec);
		if (!Supports(spec) || pathVertex < 0 || pathVertex >= vertices.Count ||
			spec.CurveSegments is not { Count: > 0 } segments)
			return false;
		var (incoming, outgoing) = VertexEdges(spec, pathVertex, vertices.Count);
		var anchor = vertices[pathVertex];
		return segments.Any(segment => (segment.Edge == incoming && !segment.Control2.Equals(anchor)) ||
			(segment.Edge == outgoing && !segment.Control1.Equals(anchor)));
	}

	public static bool SetVertexCurved(AnnotSpec spec, int pathVertex, bool curved)
	{
		var vertices = Vertices(spec);
		if (!Supports(spec) || pathVertex < 0 || pathVertex >= vertices.Count || vertices.Count < 2)
			return false;

		var (incoming, outgoing) = VertexEdges(spec, pathVertex, vertices.Count);
		var anchor = vertices[pathVertex];
		var existing = spec.CurveSegments ?? [];
		var before = anchor;
		var after = anchor;
		if (curved)
		{
			var previous = incoming >= 0 ? vertices[incoming] : anchor;
			var following = outgoing >= 0 ? vertices[(outgoing + 1) % vertices.Count] : anchor;
			var fromPrevious = UnitDirection(previous, anchor);
			var toFollowing = UnitDirection(anchor, following);
			var sum = fromPrevious.Offset(toFollowing.X, toFollowing.Y);
			var tangent = UnitDirection(default, sum);
			if (tangent.Equals(default))
				tangent = outgoing >= 0 && !toFollowing.Equals(default) ? toFollowing : fromPrevious;

			double incomingDistance = MeasurementGeometry.Distance(anchor, previous);
			double outgoingDistance = MeasurementGeometry.Distance(anchor, following);
			double shorterEdge = incomingDistance > 1E-6 && outgoingDistance > 1E-6
				? Math.Min(incomingDistance, outgoingDistance) : Math.Max(incomingDistance, outgoingDistance);
			double seedLength = Math.Min(DefaultVertexHandleLength, shorterEdge / 2);
			double incomingLength = VertexHandleLength(existing, incoming, 2, anchor, incomingDistance > 1E-6 ? seedLength : 0);
			double outgoingLength = VertexHandleLength(existing, outgoing, 1, anchor, outgoingDistance > 1E-6 ? seedLength : 0);
			before = anchor.Offset(-tangent.X * incomingLength, -tangent.Y * incomingLength);
			after = anchor.Offset(tangent.X * outgoingLength, tangent.Y * outgoingLength);
			if (!IsPoint(before) || !IsPoint(after))
				return false;
		}

		var copy = existing.ToList();
		bool incomingChanged = ChangeHandle(copy, vertices, incoming, 2, before);
		bool outgoingChanged = ChangeHandle(copy, vertices, outgoing, 1, after);
		if ((!incomingChanged && !outgoingChanged) || copy.Count > MaxSegments)
			return false;
		ApplySegments(spec, copy);
		return true;
	}

	public static bool MoveHandle(AnnotSpec spec, int edge, int handle, PdfPoint point, bool independent = false)
	{
		if (handle is not (1 or 2) || !IsPoint(point) || spec.CurveSegments is not { Count: > 0 } segments)
			return false;
		var vertices = Vertices(spec);
		if (!ValidEdge(spec, edge, vertices.Count))
			return false;
		int index = segments.FindIndex(segment => segment.Edge == edge);
		if (index < 0)
			return false;
		var current = segments[index];
		var original = handle == 1 ? current.Control1 : current.Control2;
		if (original.Equals(point))
			return false;

		int vertex = handle == 1 ? edge : (edge + 1) % vertices.Count;
		var anchor = vertices[vertex];
		var copy = segments.ToList();
		ChangeHandle(copy, vertices, edge, handle, point);
		if (!independent)
		{
			var (incoming, outgoing) = VertexEdges(spec, vertex, vertices.Count);
			int oppositeEdge = handle == 1 ? incoming : outgoing;
			int oppositeHandle = handle == 1 ? 2 : 1;
			int oppositeIndex = segments.FindIndex(segment => segment.Edge == oppositeEdge);
			if (oppositeIndex >= 0)
			{
				var opposite = segments[oppositeIndex];
				var oldOpposite = oppositeHandle == 1 ? opposite.Control1 : opposite.Control2;
				var oldDirection = UnitDirection(anchor, original);
				var oppositeDirection = UnitDirection(anchor, oldOpposite);
				var direction = UnitDirection(anchor, point);
				double dot = oldDirection.X * oppositeDirection.X + oldDirection.Y * oppositeDirection.Y;
				// PDF float rounding can leave a shared tangent a fraction of a degree apart.
				if (Math.Abs(dot) >= 0.9999995 && !direction.Equals(default))
				{
					double length = MeasurementGeometry.Distance(anchor, oldOpposite);
					var moved = anchor.Offset(-direction.X * length, -direction.Y * length);
					if (IsPoint(moved))
						ChangeHandle(copy, vertices, oppositeEdge, oppositeHandle, moved);
				}
			}
		}
		ApplySegments(spec, copy);
		return true;
	}

	public static void MoveVertexControls(AnnotSpec spec, int pathVertex, PdfPoint previous, PdfPoint next)
	{
		if (spec.CurveSegments is not { Count: > 0 } segments || previous.Equals(next))
			return;
		int n = spec.ShapePointCount - VertexOffset(spec);
		if (pathVertex < 0 || pathVertex >= n)
			return;
		int before = pathVertex == 0 && Closed(spec) ? n - 1 : pathVertex - 1;
		double dx = next.X - previous.X, dy = next.Y - previous.Y;
		spec.CurveSegments = segments.Select(segment => segment.Edge == pathVertex
			? segment with { Control1 = segment.Control1.Offset(dx, dy) }
			: segment.Edge == before ? segment with { Control2 = segment.Control2.Offset(dx, dy) }
			: segment).ToList();
	}

	public static void Transform(AnnotSpec spec, Func<PdfPoint, PdfPoint> map)
	{
		if (spec.Arc is { } arc)
			spec.Arc = AnnotationArcGeometry.Transform(arc, map);
		if (spec.CurveSegments is { } segments)
			spec.CurveSegments = segments.Select(segment => segment with
			{
				Control1 = map(segment.Control1), Control2 = map(segment.Control2)
			}).ToList();
	}

	public static (PdfPoint Point, double T) ClosestPoint(AnnotSpec spec, int edge, PdfPoint target)
	{
		var vertices = Vertices(spec);
		if (!ValidEdge(spec, edge, vertices.Count))
			return (target, 0);
		var a = vertices[edge];
		var b = vertices[(edge + 1) % vertices.Count];
		if (spec.CurveSegments?.Where(segment => segment.Edge == edge)
			.Select(segment => (AnnotationCurveSegment?)segment).FirstOrDefault() is not { } segment)
		{
			double dx = b.X - a.X, dy = b.Y - a.Y;
			double length = dx * dx + dy * dy;
			double t = length > 0 ? Math.Clamp(((target.X - a.X) * dx + (target.Y - a.Y) * dy) / length, 0, 1) : 0;
			return (Lerp(a, b, t), t);
		}

		var curve = new WaveBezier(a, segment.Control1, segment.Control2, b);
		const int steps = 24;
		int best = 0;
		double bestDistance = DistanceSquared(a, target);
		for (int i = 1; i <= steps; i++)
		{
			double distance = DistanceSquared(PointAt(curve, (double)i / steps), target);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = i;
			}
		}
		double left = (double)Math.Max(0, best - 1) / steps, right = (double)Math.Min(steps, best + 1) / steps;
		for (int i = 0; i < 20; i++)
		{
			double t1 = (2 * left + right) / 3, t2 = (left + 2 * right) / 3;
			if (DistanceSquared(PointAt(curve, t1), target) < DistanceSquared(PointAt(curve, t2), target))
				right = t2;
			else
				left = t1;
		}
		double chosen = (left + right) / 2;
		var nearest = PointAt(curve, chosen);
		return DistanceSquared(nearest, target) < bestDistance
			? (nearest, chosen) : (PointAt(curve, (double)best / steps), (double)best / steps);
	}

	public static bool InsertVertex(AnnotSpec spec, int edge, PdfPoint near)
	{
		var vertices = Vertices(spec);
		if (!Supports(spec) || !ValidEdge(spec, edge, vertices.Count) || !IsPoint(near) ||
			(spec.HasPolygonCloud && vertices.Count >= AnnotationCalloutGeometry.MaximumCloudVertices))
			return false;
		var (point, t) = ClosestPoint(spec, edge, near);
		if (t is < .00001 or > .99999)
			return false;
		var list = (spec.CurveSegments ?? []).Where(segment => segment.Edge != edge)
			.Select(segment => segment.Edge > edge ? segment with { Edge = segment.Edge + 1 } : segment).ToList();
		foreach (var original in spec.CurveSegments ?? [])
		{
			if (original.Edge != edge)
				continue;
			var curve = new WaveBezier(vertices[edge], original.Control1, original.Control2, vertices[(edge + 1) % vertices.Count]);
			var (first, second) = Split(curve, t);
			list.Add(new(edge, first.Control1, first.Control2));
			list.Add(new(edge + 1, second.Control1, second.Control2));
			break;
		}
		int offset = VertexOffset(spec);
		var updated = spec.Pts.ToList();
		updated.Insert(offset + edge + 1, point);
		if (spec.HasPolygonCloud &&
			!AnnotationCalloutGeometry.IsValidCloudPolygon(updated.Take(updated.Count - spec.ExtraLeaderCount).Skip(offset).ToArray()))
			return false;
		spec.Pts = updated;
		ApplySegments(spec, list);
		return true;
	}

	public static bool RemoveVertex(AnnotSpec spec, int pathVertex)
	{
		var vertices = Vertices(spec);
		int n = vertices.Count;
		bool closed = Closed(spec);
		if (!Supports(spec) || n <= (closed ? 3 : 2) || pathVertex < 0 || pathVertex >= n)
			return false;
		int offset = VertexOffset(spec);
		var updated = spec.Pts.ToList();
		updated.RemoveAt(offset + pathVertex);
		if (spec.HasPolygonCloud &&
			!AnnotationCalloutGeometry.IsValidCloudPolygon(updated.Take(updated.Count - spec.ExtraLeaderCount).Skip(offset).ToArray()))
			return false;
		int before = pathVertex == 0 && closed ? n - 1 : pathVertex - 1;
		var list = (spec.CurveSegments ?? []).Where(segment => segment.Edge != before && segment.Edge != pathVertex)
			.Select(segment => segment.Edge > pathVertex ? segment with { Edge = segment.Edge - 1 } : segment).ToList();
		if (before >= 0 && (closed || pathVertex < n - 1) &&
			spec.CurveSegments?.Any(segment => segment.Edge == before || segment.Edge == pathVertex) == true)
		{
			var curves = Curves(spec);
			var first = curves[before];
			var second = curves[pathVertex];
			var merged = Join(first, second);
			list.Add(new(before > pathVertex ? before - 1 : before, merged.Control1, merged.Control2));
		}
		spec.Pts = updated;
		ApplySegments(spec, list);
		return true;
	}

	public static PdfPoint PointAt(WaveBezier curve, double t)
	{
		double u = 1 - t;
		double c0 = u * u * u, c1 = 3 * u * u * t, c2 = 3 * u * t * t, c3 = t * t * t;
		return new(c0 * curve.Start.X + c1 * curve.Control1.X + c2 * curve.Control2.X + c3 * curve.End.X,
			c0 * curve.Start.Y + c1 * curve.Control1.Y + c2 * curve.Control2.Y + c3 * curve.End.Y);
	}

	private static (WaveBezier First, WaveBezier Second) Split(WaveBezier curve, double t)
	{
		var a = Lerp(curve.Start, curve.Control1, t);
		var b = Lerp(curve.Control1, curve.Control2, t);
		var c = Lerp(curve.Control2, curve.End, t);
		var d = Lerp(a, b, t);
		var e = Lerp(b, c, t);
		var mid = Lerp(d, e, t);
		return (new(curve.Start, a, d, mid), new(mid, e, c, curve.End));
	}

	private static WaveBezier Join(WaveBezier first, WaveBezier second)
	{
		var c1 = first.Control1;
		var c2 = second.Control2;
		double incoming = MeasurementGeometry.Distance(first.Control2, first.End);
		double outgoing = MeasurementGeometry.Distance(second.Start, second.Control1);
		double total = incoming + outgoing;
		double t = total > 0 ? incoming / total : .5;
		if (t is > .0001 and < .9999)
		{
			var candidate = new WaveBezier(first.Start, Lerp(first.Start, c1, 1 / t),
				Lerp(second.End, c2, 1 / (1 - t)), second.End);
			var (a, b) = Split(candidate, t);
			if (DistanceSquared(a.End, first.End) < 1E-10 && DistanceSquared(a.Control2, first.Control2) < 1E-10 &&
				DistanceSquared(b.Control1, second.Control1) < 1E-10)
				return candidate;
		}
		return new(first.Start, c1, c2, second.End);
	}

	private static void ApplySegments(AnnotSpec spec, List<AnnotationCurveSegment> list)
	{
		spec.CurveSegments = list.Count == 0 ? null : list.OrderBy(segment => segment.Edge).ToList();
		spec.ImportedCloudOutline = null;
	}

	private static (int Incoming, int Outgoing) VertexEdges(AnnotSpec spec, int vertex, int count)
	{
		bool closed = Closed(spec);
		return (vertex > 0 ? vertex - 1 : closed ? count - 1 : -1,
			vertex < count - 1 || closed ? vertex : -1);
	}

	private static bool ChangeHandle(List<AnnotationCurveSegment> segments, IReadOnlyList<PdfPoint> vertices,
		int edge, int handle, PdfPoint point)
	{
		if (edge < 0)
			return false;
		int index = segments.FindIndex(segment => segment.Edge == edge);
		var start = vertices[edge];
		var end = vertices[(edge + 1) % vertices.Count];
		var current = index < 0 ? new AnnotationCurveSegment(edge, start, end) : segments[index];
		var next = handle == 1 ? current with { Control1 = point } : current with { Control2 = point };
		if (current == next)
			return false;
		if (next.Control1.Equals(start) && next.Control2.Equals(end))
			segments.RemoveAt(index);
		else if (index < 0)
			segments.Add(next);
		else
			segments[index] = next;
		return true;
	}

	private static PdfPoint ExistingTangent(List<AnnotationCurveSegment> segments, int edge,
		int handle, PdfPoint anchor)
	{
		int index = segments.FindIndex(segment => segment.Edge == edge);
		if (index < 0)
			return default;
		var segment = segments[index];
		return UnitDirection(handle == 1 ? segment.Control1 : segment.Control2, anchor);
	}

	private static PdfPoint AlignInitialHandle(PdfPoint anchor, PdfPoint end, PdfPoint fallback, PdfPoint tangent)
	{
		if (tangent.Equals(default))
			return fallback;
		double projection = tangent.X * (end.X - anchor.X) + tangent.Y * (end.Y - anchor.Y);
		double length = Math.Abs(projection) > 1E-6
			? projection * QuarterEllipseControlLength : MeasurementGeometry.Distance(anchor, fallback);
		return anchor.Offset(tangent.X * length, tangent.Y * length);
	}

	private static double VertexHandleLength(List<AnnotationCurveSegment> existing, int edge,
		int handle, PdfPoint anchor, double fallback)
	{
		int index = existing.FindIndex(segment => segment.Edge == edge);
		if (index >= 0)
		{
			var segment = existing[index];
			var current = handle == 1 ? segment.Control1 : segment.Control2;
			if (!current.Equals(anchor))
				return MeasurementGeometry.Distance(anchor, current);
		}
		return fallback;
	}

	private static PdfPoint UnitDirection(PdfPoint from, PdfPoint to)
	{
		double length = MeasurementGeometry.Distance(from, to);
		return length > 1E-6 ? new((to.X - from.X) / length, (to.Y - from.Y) / length) : default;
	}

	private static bool ValidEdge(AnnotSpec spec, int edge, int n) => n >= 2 && edge >= 0 &&
		edge < n - (Closed(spec) ? 0 : 1);

	private static bool IsPoint(PdfPoint point) => Math.Abs(point.X) <= 1E7 && Math.Abs(point.Y) <= 1E7;
	private static PdfPoint Lerp(PdfPoint a, PdfPoint b, double t) => a.Offset((b.X - a.X) * t, (b.Y - a.Y) * t);
	private static WaveBezier Line(PdfPoint a, PdfPoint b) => new(a, Lerp(a, b, 1.0 / 3), Lerp(a, b, 2.0 / 3), b);
	private static double DistanceSquared(PdfPoint a, PdfPoint b) =>
		(a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
}
