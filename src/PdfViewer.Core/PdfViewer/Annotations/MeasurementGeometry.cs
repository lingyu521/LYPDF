using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PdfViewer.Annotations;

public static class MeasurementGeometry
{
	public static string LabelCacheKey(AnnotSpec spec)
	{
		return FormattableString.Invariant($"{Label(spec.Pts, spec.Measurement)}|{spec.FontFamily}|{spec.FontSize:R}");
	}

	public static double Distance(PdfPoint a, PdfPoint b)
	{
		return Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
	}

	public static double UnitMillimetres(string unit)
	{
		return unit switch
		{
			"mm" => 1.0, 
			"cm" => 10.0, 
			"m" => 1000.0, 
			"in" => 25.4, 
			"ft" => 304.8, 
			_ => throw new ArgumentException("不支持的单位。", "unit"), 
		};
	}

	public static string Name(MeasurementKind kind)
	{
		return kind switch
		{
			MeasurementKind.Length => "长度", 
			MeasurementKind.Horizontal => "水平长度", 
			MeasurementKind.Vertical => "垂直长度", 
			MeasurementKind.Polylength => "折线长度", 
			MeasurementKind.Perimeter => "周长", 
			MeasurementKind.Area => "面积", 
			_ => "角度", 
		};
	}

	public static bool Closed(MeasurementKind kind)
	{
		if ((uint)(kind - 4) <= 1u)
		{
			return true;
		}
		return false;
	}

	public static double Value(IReadOnlyList<PdfPoint> points, MeasurementSpec measurement) =>
		ValueInUnit(points, measurement, measurement.Unit);

	public static bool IsLength(MeasurementKind kind) => kind is MeasurementKind.Length or MeasurementKind.Horizontal or
		MeasurementKind.Vertical or MeasurementKind.Polylength or MeasurementKind.Perimeter;

	private static double ValueInUnit(IReadOnlyList<PdfPoint> points, MeasurementSpec measurement, string unit)
	{
		if (!Valid(points, measurement.Kind))
		{
			throw new ArgumentException("测量节点无效：检查重复点、退化或自交。");
		}
		PdfPoint a = points[0];
		PdfPoint b = points[1];
		if (measurement.Kind == MeasurementKind.Angle)
		{
			PdfPoint pdfPoint = points[2];
			double num2 = a.X - b.X;
			double num3 = a.Y - b.Y;
			double num4 = pdfPoint.X - b.X;
			double num5 = pdfPoint.Y - b.Y;
			return Math.Atan2(Math.Abs(num2 * num5 - num3 * num4), num2 * num4 + num3 * num5) * 180.0 / Math.PI;
		}
		measurement.Scale.Validate();
		double num = measurement.Scale.MillimetresPerPoint / UnitMillimetres(unit);
		if (measurement.Kind == MeasurementKind.Area)
		{
			return Math.Abs(SignedAreaTwice(points)) * 0.5 * num * num;
		}
		if (IsProjection(measurement.Kind))
		{
			PdfPoint pdfPoint2 = ProjectionAxis(measurement);
			return Math.Abs((b.X - a.X) * pdfPoint2.X + (b.Y - a.Y) * pdfPoint2.Y) * num;
		}
		if (measurement.Kind == MeasurementKind.Length)
		{
			return Distance(a, b) * num;
		}
		double num7 = 0.0;
		for (int j = 1; j < points.Count; j++)
		{
			num7 += Distance(points[j - 1], points[j]);
		}
		if (Closed(measurement.Kind))
		{
			num7 += Distance(points[points.Count - 1], points[0]);
		}
		return num7 * num;
	}

	public static string FormatValue(IReadOnlyList<PdfPoint> points, MeasurementSpec measurement) =>
		FormatValue(points, measurement, labelRoundingMm: null);

	private static string FormatValue(IReadOnlyList<PdfPoint> points, MeasurementSpec measurement, int? labelRoundingMm)
	{
		int precision = Math.Clamp(measurement.Precision, 0, 6);
		bool roundDisplay = measurement.Version >= MeasurementSpec.RoundedDisplayVersion;
		bool hasLabelRounding = labelRoundingMm.HasValue && IsLength(measurement.Kind);
		bool legacyRoundToMm = roundDisplay && IsLength(measurement.Kind) &&
			(precision == 0 || measurement.Version < MeasurementSpec.ConfiguredPrecisionVersion);
		double value;
		if (hasLabelRounding || legacyRoundToMm)
		{
			// Round the total length once in millimetres before converting its display unit.
			int step = MeasurementSpec.NormalizeLengthRoundingMm(labelRoundingMm ?? MeasurementSpec.DefaultLengthRoundingMm);
			double millimetres = Math.Round(ValueInUnit(points, measurement, "mm") / step, MidpointRounding.AwayFromZero) * step;
			value = millimetres / UnitMillimetres(measurement.Unit);
		}
		else
		{
			value = Value(points, measurement);
		}
		if (roundDisplay || hasLabelRounding)
			value = Math.Round(value, precision, MidpointRounding.AwayFromZero);
		return value.ToString("F" + precision, CultureInfo.InvariantCulture);
	}

	public static string Label(IReadOnlyList<PdfPoint> points, MeasurementSpec measurement)
	{
		string value = FormatValue(points, measurement, measurement.LengthRoundingMm);
		string unit = UnitSymbol(measurement.Kind, measurement.Unit);
		return measurement.Kind switch
		{
			MeasurementKind.Polylength => $"L={value}{unit}",
			MeasurementKind.Perimeter => $"C={value}{unit}",
			MeasurementKind.Area => $"S={value}{unit}",
			MeasurementKind.Angle => value + unit,
			_ => value + " " + unit
		};
	}

	public static string UnitSymbol(MeasurementKind kind, string lengthUnit) => kind switch
	{
		MeasurementKind.Area => lengthUnit + "²",
		MeasurementKind.Angle => "°",
		_ => lengthUnit
	};

	public static PdfPoint LabelOrigin(AnnotSpec annotation, double angle = 0.0)
	{
		List<PdfPoint> pts = annotation.Pts;
		MeasurementSpec measurement = annotation.Measurement;
		if (IsLinearDimension(measurement.Kind) && pts.Count >= 2)
		{
			var (start, end, _, normal) = LinearDimension(annotation);
			double distance = LabelClearance(annotation, normal, angle);
			return OriginAt(new PdfPoint((start.X + end.X) / 2.0 + normal.X * distance,
				(start.Y + end.Y) / 2.0 + normal.Y * distance), measurement);
		}
		if (pts.Count >= 3 && measurement.Kind == MeasurementKind.Angle)
		{
			var (vertex, start, sweep, radius) = AngleDimension(pts);
			double bisector = start + sweep / 2.0;
			PdfPoint direction = new(Math.Cos(bisector), Math.Sin(bisector));
			double distance = radius + LabelClearance(annotation, direction, angle);
			return OriginAt(new PdfPoint(vertex.X + direction.X * distance, vertex.Y + direction.Y * distance), measurement);
		}
		if (pts.Count >= 3 && measurement.Kind == MeasurementKind.Area)
		{
			// Find a place where the complete text can fit, including inside a concave polygon.
			double halfWidth = LabelClearance(annotation, new PdfPoint(1, 0), angle);
			double halfHeight = LabelClearance(annotation, new PdfPoint(0, 1), angle);
			if (AreaLabelCenter(pts, halfWidth, halfHeight) is { } center)
			{
				return OriginAt(center, measurement);
			}
		}
		if (pts.Count >= 2 && measurement.Kind is MeasurementKind.Polylength or MeasurementKind.Perimeter or MeasurementKind.Area)
		{
			var (start, end) = LongestEdge(pts, Closed(measurement.Kind));
			double length = Distance(start, end);
			if (length > 1E-8)
			{
				PdfPoint normal = new((end.Y - start.Y) / length, (start.X - end.X) / length);
				// Open paths use the upper side in view coordinates. Closed paths use the exterior.
				PdfPoint rotated = AnnotationPlacement.Rotate(normal, default, -angle);
				bool reverse = Closed(measurement.Kind) ? SignedAreaTwice(pts) < 0 : rotated.Y > 0;
				if (reverse)
				{
					normal = new PdfPoint(-normal.X, -normal.Y);
				}
				double distance = LabelClearance(annotation, normal, angle);
				return OriginAt(new PdfPoint((start.X + end.X) / 2.0 + normal.X * distance,
					(start.Y + end.Y) / 2.0 + normal.Y * distance), measurement);
			}
		}
		return new PdfPoint((pts.Min((PdfPoint v) => v.X) + pts.Max((PdfPoint v) => v.X)) / 2.0 - measurement.LabelWidth / 2.0 + measurement.LabelOffset.X, pts.Min((PdfPoint v) => v.Y) - measurement.LabelHeight - 4.0 + measurement.LabelOffset.Y);
	}

	private static PdfPoint OriginAt(PdfPoint center, MeasurementSpec spec) =>
		new(center.X - spec.LabelWidth / 2.0 + spec.LabelOffset.X, center.Y - spec.LabelHeight / 2.0 + spec.LabelOffset.Y);

	private static double LabelClearance(AnnotSpec annotation, PdfPoint direction, double angle)
	{
		PdfPoint local = AnnotationPlacement.Rotate(direction, default, -angle);
		return (Math.Abs(local.X) * annotation.Measurement.LabelWidth + Math.Abs(local.Y) * annotation.Measurement.LabelHeight) / 2.0
			+ Math.Max(4.0, annotation.Thickness / 2.0 + 2.0);
	}

	private static (PdfPoint Start, PdfPoint End) LongestEdge(IReadOnlyList<PdfPoint> points, bool closed)
	{
		(PdfPoint Start, PdfPoint End) edge = (points[0], points[1]);
		double longest = 0;
		int edgeCount = closed ? points.Count : points.Count - 1;
		for (int i = 0; i < edgeCount; i++)
		{
			PdfPoint next = points[(i + 1) % points.Count];
			double length = Distance(points[i], next);
			if (length > longest)
			{
				longest = length;
				edge = (points[i], next);
			}
		}
		return edge;
	}

	private static double SignedAreaTwice(IReadOnlyList<PdfPoint> points)
	{
		PdfPoint origin = points[0];
		double area = 0;
		for (int i = 1; i < points.Count - 1; i++)
		{
			area += (points[i].X - origin.X) * (points[i + 1].Y - origin.Y) -
				(points[i].Y - origin.Y) * (points[i + 1].X - origin.X);
		}
		return area;
	}

	private static readonly double[] AreaLabelScanLines = [0.5, 0.35, 0.65, 0.2, 0.8];

	private static PdfPoint? AreaLabelCenter(IReadOnlyList<PdfPoint> polygon, double halfWidth, double halfHeight)
	{
		double minY = polygon.Min(p => p.Y);
		double maxY = polygon.Max(p => p.Y);
		var crossings = new List<double>();
		foreach (double fraction in AreaLabelScanLines)
		{
			double y = minY + (maxY - minY) * fraction;
			if (y - halfHeight < minY || y + halfHeight > maxY)
			{
				continue;
			}
			crossings.Clear();
			for (int i = 0; i < polygon.Count; i++)
			{
				PdfPoint start = polygon[i];
				PdfPoint end = polygon[(i + 1) % polygon.Count];
				if ((start.Y > y) != (end.Y > y))
				{
					crossings.Add(start.X + (y - start.Y) * (end.X - start.X) / (end.Y - start.Y));
				}
			}
			crossings.Sort();
			PdfPoint? best = null;
			double widest = 2 * halfWidth;
			for (int i = 0; i + 1 < crossings.Count; i += 2)
			{
				double span = crossings[i + 1] - crossings[i];
				double x = (crossings[i] + crossings[i + 1]) / 2;
				if (span > widest && !BoundaryTouchesLabel(polygon, x, y, halfWidth, halfHeight))
				{
					best = new PdfPoint(x, y);
					widest = span;
				}
			}
			if (best.HasValue)
			{
				return best;
			}
		}
		return null;
	}

	private static bool BoundaryTouchesLabel(IReadOnlyList<PdfPoint> polygon, double x, double y, double halfWidth, double halfHeight)
	{
		PdfPoint topLeft = new(x - halfWidth, y - halfHeight);
		PdfPoint topRight = new(x + halfWidth, y - halfHeight);
		PdfPoint bottomLeft = new(x - halfWidth, y + halfHeight);
		PdfPoint bottomRight = new(x + halfWidth, y + halfHeight);
		for (int i = 0; i < polygon.Count; i++)
		{
			PdfPoint start = polygon[i];
			PdfPoint end = polygon[(i + 1) % polygon.Count];
			bool inside = start.X >= topLeft.X && start.X <= bottomRight.X && start.Y >= topLeft.Y && start.Y <= bottomRight.Y;
			if (inside || Intersects(start, end, topLeft, topRight) || Intersects(start, end, topRight, bottomRight) ||
				Intersects(start, end, bottomRight, bottomLeft) || Intersects(start, end, bottomLeft, topLeft))
			{
				return true;
			}
		}
		return false;
	}

	public static bool IsProjection(MeasurementKind kind) => kind is MeasurementKind.Horizontal or MeasurementKind.Vertical;

	public static bool IsLinearDimension(MeasurementKind kind) => kind == MeasurementKind.Length || IsProjection(kind);

	public static double NormalizeRotation(double angle)
	{
		if (!double.IsFinite(angle))
		{
			throw new ArgumentOutOfRangeException("angle", "Measurement rotation must be finite.");
		}
		return (angle % 360.0 + 360.0) % 360.0;
	}

	public static PdfPoint ProjectionAxis(MeasurementSpec measurement)
	{
		double num = ((double)((measurement.Kind == MeasurementKind.Vertical) ? 90 : 0) - NormalizeRotation(measurement.ProjectionRotation)) * Math.PI / 180.0;
		double num2 = Math.Cos(num);
		double num3 = Math.Sin(num);
		return new PdfPoint((Math.Abs(num2) < 1E-12) ? 0.0 : num2, (Math.Abs(num3) < 1E-12) ? 0.0 : num3);
	}

	private static PdfPoint LinearAxis(AnnotSpec annotation)
	{
		if (IsProjection(annotation.Measurement.Kind))
			return ProjectionAxis(annotation.Measurement);
		PdfPoint start = annotation.Pts[0];
		PdfPoint end = annotation.Pts[1];
		double length = Distance(start, end);
		return length > 1E-8 ? new PdfPoint((end.X - start.X) / length, (end.Y - start.Y) / length) : new PdfPoint(1, 0);
	}

	private static PdfPoint ReadableAxis(PdfPoint axis, double displayRotation)
	{
		// Aligned text reads from the right-facing side of the sheet, or from bottom to top when vertical.
		PdfPoint screen = AnnotationPlacement.Rotate(axis, default, displayRotation);
		return screen.X < -1E-9 || (Math.Abs(screen.X) <= 1E-9 && screen.Y > 0)
			? new PdfPoint(-axis.X, -axis.Y) : axis;
	}

	private static (PdfPoint Start, PdfPoint End, PdfPoint Axis, PdfPoint Normal) LinearDimension(AnnotSpec annotation)
	{
		PdfPoint start = annotation.Pts[0];
		PdfPoint end = annotation.Pts[1];
		PdfPoint axis = ReadableAxis(LinearAxis(annotation), NormalizeRotation(annotation.Measurement.ProjectionRotation));
		PdfPoint normal = new(axis.Y, -axis.X);
		double near = start.X * normal.X + start.Y * normal.Y;
		double far = end.X * normal.X + end.Y * normal.Y;
		double line = Math.Max(near, far) + Math.Max(12.0, annotation.Thickness * 4.0);
		return (AlongNormal(start, line - near), AlongNormal(end, line - far), axis, normal);

		PdfPoint AlongNormal(PdfPoint point, double distance) => point.Offset(normal.X * distance, normal.Y * distance);
	}

	private static IEnumerable<(PdfPoint Start, PdfPoint End)> LinearDimensionSegments(AnnotSpec annotation)
	{
		var (start, end, axis, normal) = LinearDimension(annotation);
		PdfPoint first = annotation.Pts[0];
		PdfPoint second = annotation.Pts[1];
		double inset = Math.Clamp(annotation.Thickness * 1.5, 1.5, 4.0);
		double overhang = Math.Clamp(annotation.Thickness * 2.0, 2.5, 5.0);
		double halfTick = Math.Clamp(annotation.Thickness * 2.0, 2.0, 5.0);
		PdfPoint slash = new((axis.X + normal.X) * halfTick, (axis.Y + normal.Y) * halfTick);

		if (Distance(start, end) <= 1E-8)
		{
			// A zero projection has coincident ticks and collinear witness lines.
			yield return Extension(Distance(first, start) >= Distance(second, start) ? first : second, start);
			yield return Tick(start);
			yield break;
		}
		yield return (start, end);
		yield return Extension(first, start);
		yield return Extension(second, end);
		yield return Tick(start);
		yield return Tick(end);

		(PdfPoint, PdfPoint) Extension(PdfPoint anchor, PdfPoint dimension) =>
			(anchor.Offset(normal.X * inset, normal.Y * inset), dimension.Offset(normal.X * overhang, normal.Y * overhang));
		(PdfPoint, PdfPoint) Tick(PdfPoint endpoint) => (endpoint.Offset(-slash.X, -slash.Y), endpoint.Offset(slash.X, slash.Y));
	}

	public static IEnumerable<(PdfPoint Start, PdfPoint End)> DimensionSegments(AnnotSpec annotation)
	{
		if (IsLinearDimension(annotation.Measurement.Kind) && annotation.Pts.Count >= 2)
		{
			return LinearDimensionSegments(annotation);
		}
		if (annotation.Measurement.Kind == MeasurementKind.Angle && annotation.Pts.Count == 3)
		{
			return AngleSegments(annotation);
		}
		return Array.Empty<(PdfPoint, PdfPoint)>();
	}

	private static (PdfPoint Vertex, double Start, double Sweep, double Radius) AngleDimension(IReadOnlyList<PdfPoint> points)
	{
		PdfPoint vertex = points[1];
		PdfPoint first = new(points[0].X - vertex.X, points[0].Y - vertex.Y);
		PdfPoint last = new(points[2].X - vertex.X, points[2].Y - vertex.Y);
		double sweep = Math.Atan2(first.X * last.Y - first.Y * last.X, first.X * last.X + first.Y * last.Y);
		double radius = Math.Min(Distance(vertex, points[0]), Distance(vertex, points[2])) * 0.55;
		return (vertex, Math.Atan2(first.Y, first.X), sweep, radius);
	}

	private static IEnumerable<(PdfPoint Start, PdfPoint End)> AngleSegments(AnnotSpec annotation)
	{
		var (vertex, start, sweep, radius) = AngleDimension(annotation.Pts);
		double arcLength = radius * Math.Abs(sweep);
		if (arcLength < 1E-6)
		{
			yield break;
		}
		int stepCount = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 36)));
		PdfPoint point = OnArc(start);
		for (int i = 1; i <= stepCount; i++)
		{
			PdfPoint next = OnArc(start + i * sweep / stepCount);
			yield return (point, next);
			point = next;
		}
		double arrowLength = Math.Min(Math.Clamp(3.5 * annotation.Thickness, 3.0, 8.0), arcLength / 4.0);
		if (arrowLength >= 1.0)
		{
			int direction = Math.Sign(sweep);
			foreach ((double angle, int towardArc) in new[] { (start, direction), (start + sweep, -direction) })
			{
				PdfPoint tip = OnArc(angle);
				double wing = arrowLength * 0.30;
				double tailX = tip.X - Math.Sin(angle) * arrowLength * towardArc;
				double tailY = tip.Y + Math.Cos(angle) * arrowLength * towardArc;
				yield return (tip, new PdfPoint(tailX + Math.Cos(angle) * wing, tailY + Math.Sin(angle) * wing));
				yield return (tip, new PdfPoint(tailX - Math.Cos(angle) * wing, tailY - Math.Sin(angle) * wing));
			}
		}
		PdfPoint OnArc(double angle) => new(vertex.X + radius * Math.Cos(angle), vertex.Y + radius * Math.Sin(angle));
	}

	public static double LabelRotation(AnnotSpec annotation, double displayRotation)
	{
		MeasurementSpec measurement = annotation.Measurement;
		double rotation;
		if (measurement != null && IsLinearDimension(measurement.Kind) && annotation.Pts.Count >= 2)
		{
			PdfPoint axis = ReadableAxis(LinearAxis(annotation), displayRotation);
			return Math.Atan2(axis.Y, axis.X) * 180.0 / Math.PI;
		}
		else if (measurement?.Kind is MeasurementKind.Polylength or MeasurementKind.Perimeter && annotation.Pts.Count >= 2)
		{
			var (start, end) = LongestEdge(annotation.Pts, Closed(measurement.Kind));
			rotation = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180.0 / Math.PI;
		}
		else
		{
			return -displayRotation;
		}
		double visual = NormalizeRotation(rotation + displayRotation);
		return visual > 90.0 && visual <= 270.0 ? rotation + 180.0 : rotation;
	}

	public static PdfPoint LabelPoint(AnnotSpec annotation, PdfPoint local, double angle = 0.0, PdfPoint? labelOrigin = null)
	{
		PdfPoint pdfPoint = labelOrigin ?? LabelOrigin(annotation, angle);
		MeasurementSpec measurement = annotation.Measurement;
		return AnnotationPlacement.Rotate(new PdfPoint(pdfPoint.X + local.X, pdfPoint.Y + local.Y), new PdfPoint(pdfPoint.X + measurement.LabelWidth / 2.0, pdfPoint.Y + measurement.LabelHeight / 2.0), angle);
	}

	public static PdfPoint[] LabelFrame(AnnotSpec annotation, double angle = 0.0)
	{
		MeasurementSpec measurement = annotation.Measurement;
		PdfPoint origin = LabelOrigin(annotation, angle);
		return new PdfPoint[4]
		{
			new PdfPoint(0.0, 0.0),
			new PdfPoint(measurement.LabelWidth, 0.0),
			new PdfPoint(measurement.LabelWidth, measurement.LabelHeight),
			new PdfPoint(0.0, measurement.LabelHeight)
		}.Select((PdfPoint p) => LabelPoint(annotation, p, angle, origin)).ToArray();
	}

	public static bool LabelContains(AnnotSpec annotation, PdfPoint point, double angle = 0.0)
	{
		PdfPoint pdfPoint = LabelOrigin(annotation, angle);
		MeasurementSpec measurement = annotation.Measurement;
		PdfPoint pdfPoint2 = AnnotationPlacement.Rotate(point, new PdfPoint(pdfPoint.X + measurement.LabelWidth / 2.0, pdfPoint.Y + measurement.LabelHeight / 2.0), 0.0 - angle);
		if (pdfPoint2.X >= pdfPoint.X && pdfPoint2.X <= pdfPoint.X + measurement.LabelWidth && pdfPoint2.Y >= pdfPoint.Y)
		{
			return pdfPoint2.Y <= pdfPoint.Y + measurement.LabelHeight;
		}
		return false;
	}

	public static bool Valid(IReadOnlyList<PdfPoint> p, MeasurementKind kind)
	{
		int num = ((Closed(kind) || kind == MeasurementKind.Angle) ? 3 : 2);
		if (p.Count < num || p.Any((PdfPoint v) => !double.IsFinite(v.X) || !double.IsFinite(v.Y)))
		{
			return false;
		}
		if (IsLinearDimension(kind) && p.Count != 2)
		{
			return false;
		}
		if (kind == MeasurementKind.Angle && p.Count != 3)
		{
			return false;
		}
		for (int num2 = 1; num2 < p.Count; num2++)
		{
			if (Distance(p[num2 - 1], p[num2]) < 1E-08)
			{
				return false;
			}
		}
		if (!Closed(kind))
		{
			return true;
		}
		if (!MultiPointGeometry.CanFinish(p, polygon: true))
		{
			return false;
		}
		for (int num3 = 0; num3 < p.Count; num3++)
		{
			for (int num4 = num3 + 1; num4 < p.Count; num4++)
			{
				if (num4 != num3 + 1 && (num3 != 0 || num4 != p.Count - 1) && Intersects(p[num3], p[(num3 + 1) % p.Count], p[num4], p[(num4 + 1) % p.Count]))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static bool Intersects(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d)
	{
		if (Math.Max(a.X, b.X) + 1E-09 < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) + 1E-09 < Math.Min(a.X, b.X) || Math.Max(a.Y, b.Y) + 1E-09 < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) + 1E-09 < Math.Min(a.Y, b.Y))
		{
			return false;
		}
		double num = Cross(a, b, c);
		double num2 = Cross(a, b, d);
		double num3 = Cross(c, d, a);
		double num4 = Cross(c, d, b);
		if ((num >= -1E-09 && num2 <= 1E-09) || (num2 >= -1E-09 && num <= 1E-09))
		{
			if (!(num3 >= -1E-09) || !(num4 <= 1E-09))
			{
				if (num4 >= -1E-09)
				{
					return num3 <= 1E-09;
				}
				return false;
			}
			return true;
		}
		return false;
		static double Cross(PdfPoint p, PdfPoint q, PdfPoint r)
		{
			return (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
		}
	}
}
