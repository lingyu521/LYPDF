using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

/// <summary>Ellipse axes relative to its center, with signed angles in degrees.</summary>
public sealed record AnnotationArc(PdfPoint Center, PdfPoint AxisX, PdfPoint AxisY, double StartAngle,
	double SweepAngle, bool IsCircular = false);

public enum ArcEditHandle
{
	Start,
	End,
	TopLeft,
	TopRight,
	BottomRight,
	BottomLeft,
	Rotation
}

public static class AnnotationArcGeometry
{
	private const double DegreesToRadians = Math.PI / 180;
	private const double CoordinateLimit = 1E7;
	private const double MinimumRadius = .001;
	private const double MinimumSweep = .001;
	private const double RadiusGripScale = 1.15;
	private const double CoarseAngleStep = 15;

	public static bool IsValid(AnnotationArc? arc)
	{
		if (arc == null || !IsPoint(arc.Center) || !IsPoint(arc.AxisX) || !IsPoint(arc.AxisY) ||
			!double.IsFinite(arc.StartAngle) || Math.Abs(arc.StartAngle) > CoordinateLimit ||
			!double.IsFinite(arc.SweepAngle) || Math.Abs(arc.SweepAngle) is < MinimumSweep or >= 360)
			return false;
		double rx = Length(arc.AxisX), ry = Length(arc.AxisY);
		return rx >= MinimumRadius && ry >= MinimumRadius &&
			Math.Abs(Dot(arc.AxisX, arc.AxisY)) <= rx * ry * 1E-6 &&
			(!arc.IsCircular || Math.Abs(rx - ry) <= Math.Max(rx, ry) * 1E-6);
	}

	public static AnnotationArc? CreateCircular(PdfPoint start, PdfPoint through, PdfPoint end)
	{
		if (!IsPoint(start) || !IsPoint(through) || !IsPoint(end))
			return null;
		double ux = through.X - start.X, uy = through.Y - start.Y;
		double vx = end.X - start.X, vy = end.Y - start.Y;
		double a = ux * ux + uy * uy, b = vx * vx + vy * vy;
		double d = 2 * (ux * vy - uy * vx);
		if (Math.Abs(d) <= 1E-9 * Math.Max(a, b))
			return null;
		var center = start.Offset((vy * a - uy * b) / d, (ux * b - vx * a) / d);
		double radius = MeasurementGeometry.Distance(start, center);
		var axes = new AnnotationArc(center, new(radius, 0), new(0, radius), 0, 1, IsCircular: true);
		double first = Angle(axes, start), last = Angle(axes, end), middle = Angle(axes, through);
		double sweep = DirectedSweep(first, last, positive: true);
		var arc = axes with { StartAngle = first, SweepAngle = PositiveAngle(middle - first) < sweep ? sweep : sweep - 360 };
		return IsValid(arc) ? arc : null;
	}

	public static AnnotationArc? CreateElliptical(PdfPoint ellipseDiagonalA, PdfPoint ellipseDiagonalB,
		PdfPoint startDirectionPoint, PdfPoint endDirectionPoint)
	{
		double rx = Math.Abs(ellipseDiagonalB.X - ellipseDiagonalA.X) / 2;
		double ry = Math.Abs(ellipseDiagonalB.Y - ellipseDiagonalA.Y) / 2;
		var center = Lerp(ellipseDiagonalA, ellipseDiagonalB, .5);
		var ellipse = new AnnotationArc(center, new(rx, 0), new(0, ry), 0, 1);
		if (!IsValid(ellipse) || MeasurementGeometry.Distance(center, startDirectionPoint) < MinimumRadius ||
			MeasurementGeometry.Distance(center, endDirectionPoint) < MinimumRadius)
			return null;
		double start = Angle(ellipse, startDirectionPoint);
		var arc = ellipse with { StartAngle = start, SweepAngle = DirectedSweep(start, Angle(ellipse, endDirectionPoint), positive: true) };
		return IsValid(arc) ? arc : null;
	}

	/// <summary>Start, middle, end, and each independently editable axis radius.</summary>
	public static PdfPoint[] ControlPoints(AnnotationArc arc)
	{
		var start = At(arc, arc.StartAngle);
		var middle = At(arc, arc.StartAngle + arc.SweepAngle / 2);
		var end = At(arc, arc.StartAngle + arc.SweepAngle);
		// Keep an axis grip separate from endpoints at cardinal angles.
		var axisX = Add(arc.Center, Scale(arc.AxisX, RadiusGripScale));
		return arc.IsCircular ? [start, middle, end, axisX] :
			[start, middle, end, axisX, Add(arc.Center, Scale(arc.AxisY, RadiusGripScale))];
	}

	/// <summary>Visible editing handles on the arc and its full oriented ellipse frame.</summary>
	public static PdfPoint EditHandlePoint(AnnotationArc arc, ArcEditHandle handle)
	{
		if (handle == ArcEditHandle.Start)
			return At(arc, arc.StartAngle);
		if (handle == ArcEditHandle.End)
			return At(arc, arc.StartAngle + arc.SweepAngle);

		var down = FrameDown(arc);
		if (handle == ArcEditHandle.Rotation)
			return Difference(arc.Center, down);
		var (x, y) = CornerSigns(handle);
		return Add(arc.Center, Add(Scale(arc.AxisX, x), Scale(down, y)));
	}

	public static AnnotationArc MoveEditHandle(AnnotationArc arc, ArcEditHandle handle, PdfPoint target,
		bool shift = false)
	{
		if (!IsValid(arc) || !IsPoint(target))
			return arc;

		var changed = handle switch
		{
			ArcEditHandle.Start or ArcEditHandle.End => MoveEndpoint(arc, handle, target, shift),
			ArcEditHandle.TopLeft or ArcEditHandle.TopRight or ArcEditHandle.BottomRight or ArcEditHandle.BottomLeft
				=> ResizeFrame(arc, handle, target, shift),
			ArcEditHandle.Rotation => RotateFrame(arc, target, shift),
			_ => arc
		};
		return IsValid(changed) ? changed : arc;
	}

	public static void Apply(AnnotSpec spec, AnnotationArc arc)
	{
		spec.Arc = arc;
		spec.Pts = ControlPoints(arc).Take(3).ToList();
	}

	public static AnnotationArc MoveControl(AnnotationArc arc, int index, PdfPoint point)
	{
		if (!IsValid(arc) || !IsPoint(point))
			return arc;
		AnnotationArc changed = arc;
		switch (index)
		{
			case 0:
				double start = Angle(arc, point);
				changed = arc with { StartAngle = start, SweepAngle =
					DirectedSweep(start, arc.StartAngle + arc.SweepAngle, arc.SweepAngle > 0) };
				break;
			case 1:
				// Scale the ellipse to a circle, fit three points in that plane,
				// then transform back. Both endpoints and elliptic aspect stay fixed.
				var via = CreateCircular(ToUnit(arc, At(arc, arc.StartAngle)), ToUnit(arc, point),
					ToUnit(arc, At(arc, arc.StartAngle + arc.SweepAngle)));
				if (via != null)
				{
					changed = via with
					{
						Center = FromUnit(arc, via.Center),
						AxisX = Scale(arc.AxisX, via.AxisX.X),
						AxisY = Scale(arc.AxisY, via.AxisY.Y),
						IsCircular = arc.IsCircular
					};
				}
				break;
			case 2:
				changed = arc with { SweepAngle = DirectedSweep(arc.StartAngle, Angle(arc, point), arc.SweepAngle > 0) };
				break;
			case 3:
			case 4 when !arc.IsCircular:
				var v = index == 3 ? arc.AxisX : arc.AxisY;
				double factor = Dot(Difference(point, arc.Center), v) / (Dot(v, v) * RadiusGripScale);
				if (factor > 0)
					changed = arc with
					{
						AxisX = index == 3 ? Scale(arc.AxisX, factor) : arc.AxisX,
						AxisY = index == 4 || arc.IsCircular ? Scale(arc.AxisY, factor) : arc.AxisY
					};
				break;
		}
		return IsValid(changed) ? changed : arc;
	}

	public static AnnotationArc Transform(AnnotationArc arc, Func<PdfPoint, PdfPoint> map)
	{
		var center = map(arc.Center);
		var x = Difference(map(Add(arc.Center, arc.AxisX)), center);
		var y = Difference(map(Add(arc.Center, arc.AxisY)), center);
		double xx = Dot(x, x), yy = Dot(y, y), xy = Dot(x, y);
		double phase = 0;
		if (Math.Abs(xy) > Math.Sqrt(xx * yy) * 1E-6)
		{
			// Unequal scale along page axes can skew a rotated ellipse's basis.
			// Rotate its parameter basis so the new axes are principal axes.
			phase = Math.Atan2(2 * xy, xx - yy) / 2;
			double c = Math.Cos(phase), s = Math.Sin(phase);
			(x, y) = (Add(Scale(x, c), Scale(y, s)), Add(Scale(x, -s), Scale(y, c)));
		}
		double rx = Length(x), ry = Length(y);
		return arc with
		{
			Center = center,
			AxisX = x, AxisY = y, StartAngle = arc.StartAngle - phase / DegreesToRadians,
			IsCircular = arc.IsCircular && Math.Abs(rx - ry) <= Math.Max(rx, ry) * 1E-6
		};
	}

	public static WaveBezier[] Cubics(AnnotationArc arc)
	{
		if (!IsValid(arc))
			return [];
		int count = (int)Math.Ceiling(Math.Abs(arc.SweepAngle) / 90);
		var curves = new WaveBezier[count];
		double step = arc.SweepAngle / count;
		double factor = (4.0 / 3) * Math.Tan(step * DegreesToRadians / 4);
		for (int i = 0; i < count; i++)
		{
			double a = arc.StartAngle + i * step, b = a + step;
			var p = At(arc, a);
			var q = At(arc, b);
			curves[i] = new(p, Add(p, Scale(Tangent(arc, a), factor)), Add(q, Scale(Tangent(arc, b), -factor)), q);
		}
		return curves;
	}

	public static PdfPoint[] Sample(AnnotationArc arc)
	{
		if (!IsValid(arc))
			return [];
		int count = Math.Max(4, (int)Math.Ceiling(Math.Abs(arc.SweepAngle) / 5));
		var points = new PdfPoint[count + 1];
		for (int i = 0; i <= count; i++)
			points[i] = At(arc, arc.StartAngle + arc.SweepAngle * i / count);
		return points;
	}

	public static PdfRect Bounds(AnnotationArc arc, bool sector)
	{
		if (!IsValid(arc))
			return default;
		var points = new List<PdfPoint> { At(arc, arc.StartAngle), At(arc, arc.StartAngle + arc.SweepAngle) };
		double x = Math.Atan2(arc.AxisY.X, arc.AxisX.X) / DegreesToRadians;
		double y = Math.Atan2(arc.AxisY.Y, arc.AxisX.Y) / DegreesToRadians;
		foreach (double candidate in new[] { x, x + 180, y, y + 180 })
			if (PositiveAngle((candidate - arc.StartAngle) * Math.Sign(arc.SweepAngle)) <= Math.Abs(arc.SweepAngle))
				points.Add(At(arc, candidate));
		if (sector)
			points.Add(arc.Center);
		double left = points.Min(point => point.X), top = points.Min(point => point.Y);
		return new(left, top, points.Max(point => point.X) - left, points.Max(point => point.Y) - top);
	}

	private static PdfPoint At(AnnotationArc arc, double angle)
	{
		double r = angle * DegreesToRadians;
		return FromUnit(arc, new PdfPoint(Math.Cos(r), Math.Sin(r)));
	}

	private static AnnotationArc MoveEndpoint(AnnotationArc arc, ArcEditHandle handle, PdfPoint target, bool shift)
	{
		var relative = Difference(target, arc.Center);
		if (Length(relative) < MinimumRadius)
			return arc;
		var local = ToUnit(arc, target);
		double angle = Math.Atan2(local.Y, local.X) / DegreesToRadians;
		if (shift)
		{
			double rx = Length(arc.AxisX), ry = Length(arc.AxisY);
			double polar = RescaleAngle(angle, rx, ry);
			angle = RescaleAngle(SnapAngle(polar, CoarseAngleStep), ry, rx);
		}

		bool positive = arc.SweepAngle > 0;
		return handle == ArcEditHandle.Start
			? arc with { StartAngle = angle, SweepAngle = DirectedSweep(angle, arc.StartAngle + arc.SweepAngle, positive) }
			: arc with { SweepAngle = DirectedSweep(arc.StartAngle, angle, positive) };
	}

	private static AnnotationArc ResizeFrame(AnnotationArc arc, ArcEditHandle handle, PdfPoint target, bool shift)
	{
		var (signX, signY) = CornerSigns(handle);
		double rx = Length(arc.AxisX), ry = Length(arc.AxisY);
		var right = Scale(arc.AxisX, 1 / rx);
		var down = Scale(FrameDown(arc), 1 / ry);
		var anchor = Difference(arc.Center, Add(Scale(arc.AxisX, signX), Scale(down, ry * signY)));
		var diagonal = Difference(target, anchor);

		double halfWidth = Dot(diagonal, right) * signX / 2;
		double halfHeight = Dot(diagonal, down) * signY / 2;
		if (shift)
		{
			// Project onto the original frame diagonal to retain its aspect ratio.
			double factor = (halfWidth * rx + halfHeight * ry) / (rx * rx + ry * ry);
			factor = Math.Max(factor, MinimumRadius / Math.Min(rx, ry));
			halfWidth = rx * factor;
			halfHeight = ry * factor;
		}

		halfWidth = Math.Max(halfWidth, MinimumRadius);
		halfHeight = Math.Max(halfHeight, MinimumRadius);
		// A resize keeps the physical endpoint directions. Their parameter angles
		// change when the underlying ellipse becomes flatter or steeper.
		double start = RescaleAngle(arc.StartAngle, rx * halfHeight, ry * halfWidth);
		double end = RescaleAngle(arc.StartAngle + arc.SweepAngle, rx * halfHeight, ry * halfWidth);
		return arc with
		{
			Center = Add(anchor, Add(Scale(right, halfWidth * signX), Scale(down, halfHeight * signY))),
			AxisX = Scale(right, halfWidth),
			AxisY = Scale(arc.AxisY, halfHeight / ry),
			StartAngle = start,
			SweepAngle = DirectedSweep(start, end, arc.SweepAngle > 0),
			IsCircular = Math.Abs(halfWidth - halfHeight) <= Math.Max(halfWidth, halfHeight) * 1E-6
		};
	}

	private static AnnotationArc RotateFrame(AnnotationArc arc, PdfPoint target, bool shift)
	{
		var vector = Difference(target, arc.Center);
		if (Length(vector) < MinimumRadius)
			return arc;
		double orientation = Math.Atan2(arc.AxisX.Y, arc.AxisX.X) / DegreesToRadians;
		double targetAngle = Math.Atan2(vector.Y, vector.X) / DegreesToRadians + 90;
		double delta = SnapAngle(targetAngle, shift ? 1 : CoarseAngleStep) - orientation;
		return arc with
		{
			AxisX = AnnotationPlacement.Rotate(arc.AxisX, default, delta),
			AxisY = AnnotationPlacement.Rotate(arc.AxisY, default, delta)
		};
	}

	private static PdfPoint FrameDown(AnnotationArc arc) =>
		Scale(new PdfPoint(-arc.AxisX.Y, arc.AxisX.X), Length(arc.AxisY) / Length(arc.AxisX));

	private static (int X, int Y) CornerSigns(ArcEditHandle handle) => handle switch
	{
		ArcEditHandle.TopLeft => (-1, -1),
		ArcEditHandle.TopRight => (1, -1),
		ArcEditHandle.BottomRight => (1, 1),
		ArcEditHandle.BottomLeft => (-1, 1),
		_ => (0, 0)
	};

	private static double SnapAngle(double angle, double step) =>
		Math.Round(angle / step, MidpointRounding.AwayFromZero) * step;

	private static double RescaleAngle(double degrees, double xScale, double yScale)
	{
		double radians = degrees * DegreesToRadians;
		return Math.Atan2(Math.Sin(radians) * yScale, Math.Cos(radians) * xScale) / DegreesToRadians;
	}

	private static PdfPoint Tangent(AnnotationArc arc, double angle)
	{
		double r = angle * DegreesToRadians;
		return Add(Scale(arc.AxisX, -Math.Sin(r)), Scale(arc.AxisY, Math.Cos(r)));
	}

	private static double Angle(AnnotationArc arc, PdfPoint p)
	{
		var point = ToUnit(arc, p);
		return Math.Atan2(point.Y, point.X) / DegreesToRadians;
	}

	private static PdfPoint ToUnit(AnnotationArc arc, PdfPoint point)
	{
		var v = Difference(point, arc.Center);
		return new(Dot(v, arc.AxisX) / Dot(arc.AxisX, arc.AxisX), Dot(v, arc.AxisY) / Dot(arc.AxisY, arc.AxisY));
	}

	private static PdfPoint FromUnit(AnnotationArc arc, PdfPoint point) =>
		Add(arc.Center, Add(Scale(arc.AxisX, point.X), Scale(arc.AxisY, point.Y)));

	private static double DirectedSweep(double a, double b, bool positive) =>
		positive ? PositiveAngle(b - a) : -PositiveAngle(a - b);

	private static double PositiveAngle(double angle) => (angle % 360 + 360) % 360;
	private static bool IsPoint(PdfPoint p) => Math.Abs(p.X) <= CoordinateLimit && Math.Abs(p.Y) <= CoordinateLimit;
	private static PdfPoint Add(PdfPoint a, PdfPoint b) => a.Offset(b.X, b.Y);
	private static PdfPoint Difference(PdfPoint a, PdfPoint b) => a.Offset(-b.X, -b.Y);
	private static PdfPoint Scale(PdfPoint p, double scale) => new(p.X * scale, p.Y * scale);
	private static PdfPoint Lerp(PdfPoint a, PdfPoint b, double t) => Add(a, Scale(Difference(b, a), t));
	private static double Dot(PdfPoint a, PdfPoint b) => a.X * b.X + a.Y * b.Y;
	private static double Length(PdfPoint p) => Math.Sqrt(Dot(p, p));
}
