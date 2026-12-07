using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public enum AnnotationCallout
{
	None,
	Arrow,
	Cloud
}

public enum CalloutAttachment
{
	Automatic,
	Left,
	Right,
	Top,
	Bottom
}

public static class AnnotationCalloutGeometry
{
	public const int KneeIndex = 2;
	public const double MinimumCloudSide = 6.0;
	public const double DefaultLandingLength = 28.0;
	private const double MinimumLandingLength = 14.0;
	private const double VerticalStubLength = 14.0;

	public static int AttachmentControlIndex(AnnotSpec spec) => spec.Callout == AnnotationCallout.Cloud ? 5 : 2;

	public static IReadOnlyList<PdfPoint> Controls(AnnotSpec spec)
	{
		var landing = GetLanding(spec, TextAnnotationGeometry.Frame(spec));
		var grip = landing.Start.Equals(landing.Port) ? Midpoint(landing.Start, landing.Elbow) : landing.Start;
		return spec.Callout == AnnotationCallout.Cloud
			? [landing.Elbow, .. CloudCorners(spec), grip]
			: [landing.Elbow, spec.Pts[3], grip];
	}

	public static PdfPoint[] CloudCorners(AnnotSpec spec)
	{
		var a = spec.Pts[3];
		var b = spec.Pts[4];
		double left = Math.Min(a.X, b.X), right = Math.Max(a.X, b.X);
		double top = Math.Min(a.Y, b.Y), bottom = Math.Max(a.Y, b.Y);
		return [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
	}

	public static void MoveControl(AnnotSpec spec, int index, PdfPoint target)
	{
		var frame = TextAnnotationGeometry.Frame(spec);
		if (index == AttachmentControlIndex(spec))
		{
			var landing = GetLanding(spec, frame);
			CalloutAttachment side = CalloutAttachment.Left;
			double best = double.PositiveInfinity;
			foreach (var candidate in new[] { CalloutAttachment.Left, CalloutAttachment.Right,
				CalloutAttachment.Top, CalloutAttachment.Bottom })
			{
				double distance = MeasurementGeometry.Distance(target, Port(frame, candidate));
				if (distance < best)
				{
					best = distance;
					side = candidate;
				}
			}
			SetAttachment(spec, side, MeasurementGeometry.Distance(landing.Start, landing.Elbow));
			return;
		}

		if (index == 0)
		{
			spec.CalloutAttachment = Attachment(spec, frame);
			spec.Pts[KneeIndex] = target;
			// Store the actual elbow so the saved control geometry matches its drawn position.
			spec.Pts[KneeIndex] = GetLanding(spec, frame).Elbow;
			return;
		}
		if (spec.Callout == AnnotationCallout.Arrow)
		{
			spec.Pts[3] = target;
			return;
		}

		int corner = index - 1;
		var opposite = CloudCorners(spec)[(corner + 2) % 4];
		bool left = corner is 0 or 3;
		bool top = corner is 0 or 1;
		double x = left ? Math.Min(opposite.X - MinimumCloudSide, target.X)
			: Math.Max(opposite.X + MinimumCloudSide, target.X);
		double y = top ? Math.Min(opposite.Y - MinimumCloudSide, target.Y)
			: Math.Max(opposite.Y + MinimumCloudSide, target.Y);
		spec.Pts[3] = new(Math.Min(x, opposite.X), Math.Min(y, opposite.Y));
		spec.Pts[4] = new(Math.Max(x, opposite.X), Math.Max(y, opposite.Y));
	}

	public static void MoveTextFrame(AnnotSpec spec, double dx, double dy)
	{
		spec.CalloutAttachment = Attachment(spec, TextAnnotationGeometry.Frame(spec));
		for (int i = 0; i <= KneeIndex; i++)
			spec.Pts[i] = spec.Pts[i].Offset(dx, dy);
	}

	public static PdfPoint TargetCenter(AnnotSpec spec) =>
		spec.Callout == AnnotationCallout.Cloud ? Midpoint(spec.Pts[3], spec.Pts[4]) : spec.Pts[3];

	public static void SetAttachment(AnnotSpec spec, CalloutAttachment side, double length)
	{
		var port = Port(TextAnnotationGeometry.Frame(spec), side);
		var reference = AnnotationPlacement.Rotate(TargetCenter(spec), port, -spec.Rotation);
		double x = side switch
		{
			CalloutAttachment.Left => -length,
			CalloutAttachment.Right => length,
			_ => reference.X < port.X ? -length : length
		};
		spec.CalloutAttachment = side;
		spec.Pts[KneeIndex] = AnnotationPlacement.Rotate(port.Offset(x, StubOffset(side)), port, spec.Rotation);
	}

	public static AnnotSpec CloudShape(AnnotSpec spec) => new()
	{
		Type = "rect", Pts = [spec.Pts[3], spec.Pts[4]],
		Color = spec.Color, Thickness = spec.Thickness, LineStyle = LineStyles.RevisionCloud,
		CloudIntensity = spec.CloudIntensity
	};

	public static PdfPoint[] Leader(AnnotSpec spec, RevisionCloudGeometry.Outline? cloud = null, IReadOnlyList<PdfPoint>? frame = null)
	{
		var landing = GetLanding(spec, frame ?? TextAnnotationGeometry.Frame(spec));
		var tip = spec.Callout == AnnotationCallout.Cloud
			? ClosestBoundaryPoint(cloud?.Sample().ToArray() ?? CloudCorners(spec), landing.Elbow)
			: spec.Pts[3];
		return landing.Start.Equals(landing.Port) ? [landing.Port, landing.Elbow, tip]
			: [landing.Port, landing.Start, landing.Elbow, tip];
	}

	private static CalloutAttachment Attachment(AnnotSpec spec, IReadOnlyList<PdfPoint> frame) => spec.CalloutAttachment switch
	{
		CalloutAttachment.Left or CalloutAttachment.Right or CalloutAttachment.Top or CalloutAttachment.Bottom
			=> spec.CalloutAttachment,
		_ => MeasurementGeometry.Distance(spec.Pts[KneeIndex], Port(frame, CalloutAttachment.Left)) <=
			MeasurementGeometry.Distance(spec.Pts[KneeIndex], Port(frame, CalloutAttachment.Right))
			? CalloutAttachment.Left : CalloutAttachment.Right
	};

	private static (PdfPoint Port, PdfPoint Start, PdfPoint Elbow) GetLanding(AnnotSpec spec, IReadOnlyList<PdfPoint> frame)
	{
		var side = Attachment(spec, frame);
		var port = Port(frame, side);
		var reference = AnnotationPlacement.Rotate(spec.Pts[KneeIndex], port, -spec.Rotation);
		double offset = reference.X - port.X;
		double x = side switch
		{
			CalloutAttachment.Left => Math.Min(-MinimumLandingLength, offset),
			CalloutAttachment.Right => Math.Max(MinimumLandingLength, offset),
			_ => Math.CopySign(Math.Max(MinimumLandingLength, Math.Abs(offset)), offset)
		};
		double y = StubOffset(side);
		return (port, AnnotationPlacement.Rotate(port.Offset(0, y), port, spec.Rotation),
			AnnotationPlacement.Rotate(port.Offset(x, y), port, spec.Rotation));
	}

	private static double StubOffset(CalloutAttachment side) => side switch
	{
		CalloutAttachment.Top => -VerticalStubLength,
		CalloutAttachment.Bottom => VerticalStubLength,
		_ => 0
	};

	private static PdfPoint Port(IReadOnlyList<PdfPoint> frame, CalloutAttachment side) => side switch
	{
		CalloutAttachment.Left => Midpoint(frame[0], frame[3]),
		CalloutAttachment.Right => Midpoint(frame[1], frame[2]),
		CalloutAttachment.Top => Midpoint(frame[0], frame[1]),
		_ => Midpoint(frame[3], frame[2])
	};

	private static PdfPoint Midpoint(PdfPoint a, PdfPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

	private static PdfPoint ClosestBoundaryPoint(IReadOnlyList<PdfPoint> boundary, PdfPoint point)
	{
		var nearest = boundary[0];
		double best = double.PositiveInfinity;
		for (int i = 0; i < boundary.Count; i++)
		{
			var a = boundary[i];
			var b = boundary[(i + 1) % boundary.Count];
			double dx = b.X - a.X, dy = b.Y - a.Y;
			double length = dx * dx + dy * dy;
			double t = length > 0 ? Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / length, 0, 1) : 0;
			var candidate = new PdfPoint(a.X + t * dx, a.Y + t * dy);
			double distance = MeasurementGeometry.Distance(candidate, point);
			if (distance < best)
			{
				best = distance;
				nearest = candidate;
			}
		}
		return nearest;
	}

	public static IReadOnlyList<PdfPoint> Arrow(AnnotSpec spec, IReadOnlyList<PdfPoint> leader)
	{
		if (spec.Callout != AnnotationCallout.Arrow)
			return [];
		var ending = AnnotationStrokeGeometry.Arrow(leader, spec.Arrow, spec.Thickness);
		// The callout's hollow ending is the open arrow used for drafting leaders.
		if (spec.Arrow == ArrowStyles.Hollow && ending.Count == 3)
			return [ending[1], ending[0], ending[2]];
		return ending;
	}
}
