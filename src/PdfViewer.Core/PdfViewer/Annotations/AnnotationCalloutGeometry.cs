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
	public const int MaximumExtraLeaders = 256;
	public const int KneeIndex = 2;
	public const int CloudVertexStart = 3;
	public const int MaximumCloudVertices = 256;
	public const double MinimumCloudSide = 6.0;
	public const double DefaultLandingLength = 28.0;
	private const double MinimumLandingLength = 14.0;

	private static readonly CalloutAttachment[] AttachmentSides =
		[CalloutAttachment.Left, CalloutAttachment.Right, CalloutAttachment.Top, CalloutAttachment.Bottom];

	public static int AttachmentControlIndex(AnnotSpec spec) => spec.HasPolygonCloud
		? spec.ShapePointCount - CloudVertexStart + 1 : spec.Callout == AnnotationCallout.Cloud ? 5 : 2;

	public static IReadOnlyList<PdfPoint> Controls(AnnotSpec spec)
	{
		var landing = GetLanding(spec, TextAnnotationGeometry.Frame(spec));
		var grip = Midpoint(landing.Port, landing.Elbow);
		return spec.Callout == AnnotationCallout.Cloud
			? [landing.Elbow, .. CloudCorners(spec), grip, .. spec.Pts.Skip(spec.ShapePointCount)]
			: [landing.Elbow, spec.Pts[3], grip, .. spec.Pts.Skip(spec.ShapePointCount)];
	}

	public static PdfPoint[] CloudCorners(AnnotSpec spec)
	{
		if (spec.HasPolygonCloud)
			return spec.Pts.Take(spec.ShapePointCount).Skip(CloudVertexStart).ToArray();
		var a = spec.Pts[3];
		var b = spec.Pts[4];
		double left = Math.Min(a.X, b.X), right = Math.Max(a.X, b.X);
		double top = Math.Min(a.Y, b.Y), bottom = Math.Max(a.Y, b.Y);
		return [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
	}

	public static bool IsValidCloudPolygon(IReadOnlyList<PdfPoint> vertices) =>
		vertices.Count is >= 3 and <= MaximumCloudVertices && vertices.All(point =>
			Math.Abs(point.X) <= 1E8 && Math.Abs(point.Y) <= 1E8) &&
		!vertices[0].Equals(vertices[^1]) && MeasurementGeometry.Valid(vertices, MeasurementKind.Area);

	internal static PdfRect CloudBounds(IReadOnlyList<PdfPoint> points)
	{
		double left = points.Min(point => point.X), top = points.Min(point => point.Y);
		return new(left, top, points.Max(point => point.X) - left, points.Max(point => point.Y) - top);
	}

	public static void MoveControl(AnnotSpec spec, int index, PdfPoint target)
	{
		var frame = TextAnnotationGeometry.Frame(spec);
		int last = AttachmentControlIndex(spec);
		if (index > last)
		{
			if (index - last <= spec.ExtraLeaderCount)
				spec.Pts[spec.ShapePointCount + index - last - 1] = target;
			return;
		}
		if (!VisibleControl(spec, index)) return;
		if (index == last)
		{
			var landing = GetLanding(spec, frame);
			CalloutAttachment side = CalloutAttachment.Left;
			double best = double.PositiveInfinity;
			foreach (var candidate in AttachmentSides)
			{
				double distance = MeasurementGeometry.Distance(target, Port(frame, candidate));
				if (distance < best)
				{
					best = distance;
					side = candidate;
				}
			}
			SetAttachment(spec, side, MeasurementGeometry.Distance(landing.Port, landing.Elbow));
			return;
		}

		if (index == 0)
		{
			var (port, side) = GetPort(spec, frame);
			if (!PreservePdfPort(spec))
				spec.CalloutAttachment = side;
			var axis = LandingAxis(frame, side);
			spec.Pts[KneeIndex] = AlongLanding(port, axis,
				Math.Max(MinimumLandingLength, ProjectLength(port, target, axis)));
			return;
		}
		if (spec.Callout == AnnotationCallout.Arrow)
		{
			spec.Pts[3] = target;
			return;
		}

		if (spec.HasPolygonCloud)
		{
			var vertices = CloudCorners(spec);
			if (index > 0 && index <= vertices.Length)
			{
				vertices[index - 1] = target;
				if (IsValidCloudPolygon(vertices))
					spec.Pts[CloudVertexStart + index - 1] = target;
			}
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
		if (!PreservePdfPort(spec))
			spec.CalloutAttachment = Attachment(spec, TextAnnotationGeometry.Frame(spec));
		for (int i = 0; i <= KneeIndex; i++)
			spec.Pts[i] = spec.Pts[i].Offset(dx, dy);
	}

	public static PdfPoint TargetCenter(AnnotSpec spec)
	{
		if (!spec.HasPolygonCloud)
			return spec.Callout == AnnotationCallout.Cloud ? Midpoint(spec.Pts[3], spec.Pts[4]) : spec.Pts[3];
		var bounds = CloudBounds(CloudCorners(spec));
		return new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
	}

	public static void SetAttachment(AnnotSpec spec, CalloutAttachment side, double length)
	{
		var frame = TextAnnotationGeometry.Frame(spec);
		var port = Port(frame, side);
		spec.CalloutAttachment = side;
		spec.Pts[KneeIndex] = AlongLanding(port, LandingAxis(frame, side), Math.Max(MinimumLandingLength, length));
	}

	public static AnnotSpec CloudShape(AnnotSpec spec) => new()
	{
		Type = spec.HasPolygonCloud ? "polygon" : "rect", Pts = spec.Pts.Take(spec.ShapePointCount).Skip(CloudVertexStart).ToList(),
		CurveSegments = spec.CurveSegments,
		Color = spec.CalloutCloudStrokeColor ?? spec.EffectiveCalloutStrokeColor,
		Thickness = spec.CalloutCloudStrokeWidth ?? spec.Thickness, LineStyle = LineStyles.RevisionCloud,
		CloudIntensity = spec.CloudIntensity, ImportedCloudOutline = spec.ImportedCloudOutline
	};

	public static bool VisibleControl(AnnotSpec spec, int index) => !spec.PrimaryLeaderRemoved ||
		index > AttachmentControlIndex(spec) || (spec.Callout == AnnotationCallout.Cloud && index > 0 && index < AttachmentControlIndex(spec));

	public static int LeaderAtControl(AnnotSpec spec, int index)
	{
		int grip = AttachmentControlIndex(spec);
		if (index > grip && index <= grip + spec.ExtraLeaderCount)
			return index - grip - (spec.PrimaryLeaderRemoved ? 1 : 0);
		return spec.Callout == AnnotationCallout.Arrow && index == 1 && !spec.PrimaryLeaderRemoved ? 0 : -1;
	}

	public static bool AddLeader(AnnotSpec spec, PdfPoint tip)
	{
		if (!spec.HasCallout || spec.Locked || spec.ExtraLeaderCount >= MaximumExtraLeaders ||
			!(Math.Abs(tip.X) <= 1e8 && Math.Abs(tip.Y) <= 1e8)) return false;
		if (spec.PrimaryLeaderRemoved && spec.Callout == AnnotationCallout.Arrow && spec.ExtraLeaderCount == 0)
		{
			spec.PrimaryLeaderRemoved = false;
			spec.Pts[3] = tip;
			SetAttachment(spec, NearestSide(TextAnnotationGeometry.Frame(spec), tip), DefaultLandingLength);
			return true;
		}
		spec.Pts.Add(tip);
		spec.ExtraLeaderCount++;
		return true;
	}

	public static bool RemoveLeader(AnnotSpec spec, int index)
	{
		if (!spec.HasCallout || spec.Locked || index < 0) return false;
		if (!spec.PrimaryLeaderRemoved && index == 0)
		{
			// Keep cloud geometry and all other tips intact, even for the last leader.
			spec.PrimaryLeaderRemoved = true;
			return true;
		}
		int extra = index - (spec.PrimaryLeaderRemoved ? 0 : 1);
		if ((uint)extra >= (uint)spec.ExtraLeaderCount) return false;
		spec.Pts.RemoveAt(spec.ShapePointCount + extra);
		spec.ExtraLeaderCount--;
		return true;
	}

	private static CalloutAttachment NearestSide(IReadOnlyList<PdfPoint> frame, PdfPoint target) =>
		AttachmentSides.MinBy(side => MeasurementGeometry.Distance(target, Port(frame, side)));

	public static PdfPoint[] Branch(AnnotSpec spec, PdfPoint tip, IReadOnlyList<PdfPoint>? frame = null)
	{
		frame ??= TextAnnotationGeometry.Frame(spec);
		var side = NearestSide(frame, tip);
		if (UsesSharedLanding(spec) || !spec.PrimaryLeaderRemoved && GetPort(spec, frame).Side == side)
		{
			var primary = GetLanding(spec, frame);
			return [primary.Port, primary.Elbow, tip];
		}
		var port = Port(frame, side);
		return [port, AlongLanding(port, LandingAxis(frame, side), DefaultLandingLength), tip];
	}

	public static IEnumerable<PdfPoint[]> Leaders(AnnotSpec spec, RevisionCloudGeometry.Outline? cloud = null, IReadOnlyList<PdfPoint>? frame = null)
	{
		if (!spec.HasCallout) yield break;
		frame ??= TextAnnotationGeometry.Frame(spec);
		if (!spec.PrimaryLeaderRemoved) yield return Leader(spec, cloud, frame);
		for (int i = spec.ShapePointCount; i < spec.Pts.Count; i++)
			yield return Branch(spec, spec.Pts[i], frame);
	}

	public static PdfPoint[] Leader(AnnotSpec spec, RevisionCloudGeometry.Outline? cloud = null, IReadOnlyList<PdfPoint>? frame = null)
	{
		if (spec.PrimaryLeaderRemoved)
			return spec.ExtraLeaderCount > 0 ? Branch(spec, spec.Pts[spec.ShapePointCount], frame) : [];
		var landing = GetLanding(spec, frame ?? TextAnnotationGeometry.Frame(spec));
		var tip = spec.Callout == AnnotationCallout.Cloud
			? CloudContact(spec, cloud, landing.Elbow)
			: spec.Pts[3];
		return [landing.Port, landing.Elbow, tip];
	}

	private static PdfPoint CloudContact(AnnotSpec spec, RevisionCloudGeometry.Outline? cloud, PdfPoint elbow)
	{
		var corners = CloudCorners(spec);
		if (spec.CalloutCloudContact is { } contact)
		{
			var bounds = CloudBounds(corners);
			elbow = new PdfPoint(bounds.X + bounds.Width * contact.X, bounds.Y + bounds.Height * contact.Y);
			if (spec.ImportedCloudOutline?.At(CloudShape(spec)) != null)
				return elbow;
			// A geometry or strength change can move the new curve away from the saved contact.
		}
		var boundary = cloud?.Sample().ToArray() ??
			(spec.CurveSegments is { Count: > 0 } ? AnnotationCurveGeometry.Sample(spec) : corners);
		return ClosestBoundaryPoint(boundary, elbow);
	}

	internal static bool UsesSharedLanding(AnnotSpec spec) =>
		spec.Callout == AnnotationCallout.Arrow && PreservePdfPort(spec) && spec.ImportedCallout is { Valid: true };

	private static bool PreservePdfPort(AnnotSpec spec) =>
		spec.CalloutAttachment == CalloutAttachment.Automatic && spec.CalloutPortPosition.HasValue;

	private static CalloutAttachment Attachment(AnnotSpec spec, IReadOnlyList<PdfPoint> frame) => spec.CalloutAttachment switch
	{
		CalloutAttachment.Left or CalloutAttachment.Right or CalloutAttachment.Top or CalloutAttachment.Bottom
			=> spec.CalloutAttachment,
		_ => MeasurementGeometry.Distance(spec.Pts[KneeIndex], Port(frame, CalloutAttachment.Left)) <=
			MeasurementGeometry.Distance(spec.Pts[KneeIndex], Port(frame, CalloutAttachment.Right))
			? CalloutAttachment.Left : CalloutAttachment.Right
	};

	private static (PdfPoint Port, PdfPoint Elbow) GetLanding(AnnotSpec spec, IReadOnlyList<PdfPoint> frame)
	{
		var (port, side) = GetPort(spec, frame);
		if (UsesSharedLanding(spec)) return (port, spec.Pts[KneeIndex]);
		var axis = LandingAxis(frame, side);
		double length = ProjectLength(port, spec.Pts[KneeIndex], axis);
		// A valid imported landing keeps its length, including short landings.
		// Very old /CL arrays may have no outward landing to preserve.
		if (PreservePdfPort(spec))
			length = length > 1E-06 ? length : DefaultLandingLength;
		else
			length = Math.Max(MinimumLandingLength, length);
		return (port, AlongLanding(port, axis, length));
	}

	private static (PdfPoint Port, CalloutAttachment Side) GetPort(AnnotSpec spec, IReadOnlyList<PdfPoint> frame)
	{
		if (PreservePdfPort(spec) && spec.CalloutPortPosition is { } position)
		{
			var origin = frame[0];
			var contact = new PdfPoint(
				origin.X + (frame[1].X - origin.X) * position.X + (frame[3].X - origin.X) * position.Y,
				origin.Y + (frame[1].Y - origin.Y) * position.X + (frame[3].Y - origin.Y) * position.Y);
			double width = MeasurementGeometry.Distance(frame[0], frame[1]);
			double height = MeasurementGeometry.Distance(frame[0], frame[3]);
			return (contact, AttachmentSides.MinBy(side =>
				(Math.Round(EdgeDistance(side), 3), -ProjectLength(contact, spec.Pts[KneeIndex], LandingAxis(frame, side)))));

			double EdgeDistance(CalloutAttachment side) => side switch
			{
				CalloutAttachment.Left => Math.Abs(position.X) * width,
				CalloutAttachment.Right => Math.Abs(position.X - 1) * width,
				CalloutAttachment.Top => Math.Abs(position.Y) * height,
				_ => Math.Abs(position.Y - 1) * height
			};
		}
		var side = Attachment(spec, frame);
		return (Port(frame, side), side);
	}

	private static (bool Horizontal, double Sign) LandingAxis(IReadOnlyList<PdfPoint> frame, CalloutAttachment side)
	{
		var port = Port(frame, side);
		var center = Midpoint(frame[0], frame[2]);
		double dx = port.X - center.X, dy = port.Y - center.Y;
		bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
		return (horizontal, Math.CopySign(1, horizontal ? dx : dy));
	}

	private static double ProjectLength(PdfPoint port, PdfPoint target, (bool Horizontal, double Sign) axis) =>
		(axis.Horizontal ? target.X - port.X : target.Y - port.Y) * axis.Sign;

	private static PdfPoint AlongLanding(PdfPoint port, (bool Horizontal, double Sign) axis, double length) =>
		axis.Horizontal ? port.Offset(axis.Sign * length, 0) : port.Offset(0, axis.Sign * length);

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
		if (spec.Callout != AnnotationCallout.Arrow || leader.Count < 2)
			return [];
		if (spec.Arrow == ArrowStyles.Hollow && spec.ImportedCallout is { Valid: true } layout &&
			spec.CalloutArrowScale is double importedScale && importedScale is > 0 and <= 128)
			return layout.OpenArrow(leader, importedScale);
		var ending = AnnotationStrokeGeometry.Arrow(leader, spec.Arrow, spec.Thickness);
		if (ending.Count != 0 && spec.CalloutArrowScale is double scale && scale is > 0 and <= 128)
		{
			PdfPoint endpoint = leader[^1];
			double factor = 7.8 * scale / AnnotationStrokeGeometry.ArrowLength(spec.Thickness);
			ending = ending.Select(point => endpoint.Offset((point.X - endpoint.X) * factor,
				(point.Y - endpoint.Y) * factor)).ToList();
		}
		// The callout's hollow ending is the open arrow used for drafting leaders.
		if (spec.Arrow == ArrowStyles.Hollow && ending.Count == 3)
			return [ending[1], ending[0], ending[2]];
		return ending;
	}
}
