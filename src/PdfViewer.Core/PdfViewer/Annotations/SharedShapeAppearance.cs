using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

/// <summary>A decoded vector outline from a shared revision cloud.</summary>
public sealed record CloudOutlineTemplate(PdfPoint[] Points, WaveBezier[] Curves, double Intensity,
	double StrokeWidth, double Protrusion)
{
	internal RevisionCloudGeometry.Outline? At(AnnotSpec annotation)
	{
		if (Points is not { Length: > 0 } || Points.Length != annotation.Pts.Count ||
			Curves is not { Length: > 0 and <= 1200 } || !double.IsFinite(Protrusion) || Protrusion < 0 ||
			Math.Abs(Intensity - RevisionCloudGeometry.Intensity(annotation.CloudIntensity)) > 1E-6 ||
			Math.Abs(StrokeWidth - annotation.Thickness) > 1E-6)
			return null;
		double dx = annotation.Pts[0].X - Points[0].X;
		double dy = annotation.Pts[0].Y - Points[0].Y;
		for (int i = 1; i < Points.Length; i++)
		{
			if (Math.Abs(annotation.Pts[i].X - Points[i].X - dx) > .002 ||
				Math.Abs(annotation.Pts[i].Y - Points[i].Y - dy) > .002)
				return null;
		}
		if (dx == 0 && dy == 0)
			return new(Curves, Protrusion);
		var moved = Curves.Select(curve => new WaveBezier(curve.Start.Offset(dx, dy), curve.Control1.Offset(dx, dy),
			curve.Control2.Offset(dx, dy), curve.End.Offset(dx, dy))).ToArray();
		return new(moved, Protrusion);
	}
}

public sealed record PolylineEnding(ArrowStyles Style, string Name, double Scale, uint Fill)
{
	// Optional paper-space radius or arrow half-width. A negative half-width mirrors a half arrow.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? HalfWidthPoints { get; init; }

	[JsonIgnore]
	public bool Open => Name == "OpenArrow";

	public List<PdfPoint> Shape(IReadOnlyList<PdfPoint> points, double width)
	{
		// Revu's explicit triangle scale uses a 7.8-point reference.
		double length = 7.8 * (Scale > 0 ? Scale : width);
		return AnnotationStrokeGeometry.Arrow(points, Style, width, length, Open, HalfWidthPoints);
	}
}

public sealed record PolylineStroke(LineStyles Style, float[] Dashes, PolylineEnding Start,
	PolylineEnding End, uint OriginalStroke)
{
	public float[]? ActiveDashes(LineStyles current) => current == Style && Dashes is { Length: <= 8 } &&
		Dashes.All(value => float.IsFinite(value) && value is >= 0 and <= 10000) ? Dashes : null;

	public PolylineEnding? ActiveEnding(ArrowStyles current, bool start)
	{
		var ending = start ? Start : End;
		return ending?.Style == current && ending.Name is "None" or "OpenArrow" or "ClosedArrow" or "Circle" &&
			double.IsFinite(ending.Scale) && ending.Scale >= 0 &&
			ending.Scale <= (ending.HalfWidthPoints.HasValue ? 150 : 100) ? ending : null;
	}

	public uint ResolveFill(PolylineEnding ending, uint stroke) => ending.Fill == 0 ? 0 :
		(ending.Fill & 0xFFFFFFu) == (OriginalStroke & 0xFFFFFFu) ? stroke : ending.Fill;
}
