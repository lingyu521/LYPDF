using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class RevisionCloudGeometry
{
	public const double DefaultIntensity = 1.0;
	private const int MaximumLobes = 4096;
	// A quarter circle represented by a cubic Bézier.
	private const double ArcControl = 0.5522847498307936;

	public sealed record Outline(IReadOnlyList<WaveBezier> Curves, double Protrusion)
	{
		public IEnumerable<PdfPoint> Sample()
		{
			foreach (var curve in Curves)
			{
				yield return curve.Start;
				for (int step = 1; step < 4; step++)
				{
					double t = step / 4.0;
					double u = 1.0 - t;
					yield return new PdfPoint(
						u * u * u * curve.Start.X + 3 * u * u * t * curve.Control1.X +
						3 * u * t * t * curve.Control2.X + t * t * t * curve.End.X,
						u * u * u * curve.Start.Y + 3 * u * u * t * curve.Control1.Y +
						3 * u * t * t * curve.Control2.Y + t * t * t * curve.End.Y);
				}
			}
		}
	}

	public static bool Supports(AnnotSpec annotation) =>
		annotation.Measurement == null && annotation.Type is "rect" or "ellipse" or "polygon";

	public static bool IsCloud(AnnotSpec annotation) =>
		annotation.LineStyle == LineStyles.RevisionCloud && Supports(annotation);

	public static double Intensity(double? value) =>
		value is double intensity && double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 2) : DefaultIntensity;

	public static Outline? Create(AnnotSpec annotation)
	{
		double intensity = Intensity(annotation.CloudIntensity);
		if (!IsCloud(annotation) || intensity == 0.0 || annotation.Pts.Count < 2)
			return null;

		bool ellipse = annotation.Type == "ellipse";
		var contour = new List<PdfPoint>();
		if (annotation.Type == "polygon")
		{
			foreach (var point in annotation.Pts)
				if (contour.Count == 0 || !point.Equals(contour[^1]))
					contour.Add(point);
			if (contour.Count > 1 && contour[0].Equals(contour[^1]))
				contour.RemoveAt(contour.Count - 1);
		}
		else
		{
			var a = annotation.Pts[0];
			var b = annotation.Pts[1];
			double left = Math.Min(a.X, b.X);
			double top = Math.Min(a.Y, b.Y);
			double right = Math.Max(a.X, b.X);
			double bottom = Math.Max(a.Y, b.Y);
			if (ellipse)
			{
				const int samples = 128;
				for (int i = 0; i < samples; i++)
				{
					double angle = i * Math.Tau / samples;
					contour.Add(new PdfPoint((left + right) / 2 + (right - left) / 2 * Math.Cos(angle),
						(top + bottom) / 2 + (bottom - top) / 2 * Math.Sin(angle)));
				}
			}
			else
			{
				contour.AddRange([new(left, top), new(right, top), new(right, bottom), new(left, bottom)]);
			}
		}
		if (contour.Count < 3)
			return null;

		var lengths = new double[contour.Count];
		double twiceArea = 0.0;
		double perimeter = 0.0;
		var origin = contour[0];
		for (int i = 0; i < contour.Count; i++)
		{
			var a = contour[i];
			var b = contour[(i + 1) % contour.Count];
			lengths[i] = MeasurementGeometry.Distance(a, b);
			perimeter += lengths[i];
			twiceArea += (a.X - origin.X) * (b.Y - origin.Y) - (b.X - origin.X) * (a.Y - origin.Y);
		}
		if (!double.IsFinite(perimeter) || !double.IsFinite(twiceArea) || Math.Abs(twiceArea) < 1E-08)
			return null;

		double stroke = double.IsFinite(annotation.Thickness) ? Math.Clamp(annotation.Thickness, 0.0, 12.0) : 0.0;
		double pitch = Math.Max(4.0 + 11.0 * intensity + stroke, perimeter / MaximumLobes);
		double bulge = (0.55 + 0.225 * intensity) * Math.Min(1.0, 2.0 * intensity);
		var curves = new List<WaveBezier>();
		double protrusion = 0.0;
		double winding = Math.Sign(twiceArea);
		if (ellipse || lengths.Sum(length => Math.Ceiling(length / pitch)) > MaximumLobes)
		{
			int count = Math.Clamp((int)Math.Round(perimeter / pitch), 4, MaximumLobes);
			var previous = contour[0];
			int edge = 0;
			double distanceBeforeEdge = 0.0;
			for (int i = 1; i < count; i++)
			{
				double distance = perimeter * i / count;
				while (edge < lengths.Length - 1 && distanceBeforeEdge + lengths[edge] <= distance)
					distanceBeforeEdge += lengths[edge++];
				double fraction = lengths[edge] <= 0.0 ? 0.0 : (distance - distanceBeforeEdge) / lengths[edge];
				var next = Interpolate(contour[edge], contour[(edge + 1) % contour.Count], fraction);
				AddLobe(previous, next);
				previous = next;
			}
			AddLobe(previous, contour[0]);
		}
		else
		{
			for (int edge = 0; edge < contour.Count; edge++)
			{
				int count = (int)Math.Ceiling(lengths[edge] / pitch);
				var start = contour[edge];
				var end = contour[(edge + 1) % contour.Count];
				var previous = start;
				for (int i = 1; i <= count; i++)
				{
					var next = i == count ? end : Interpolate(start, end, (double)i / count);
					AddLobe(previous, next);
					previous = next;
				}
			}
		}
		return curves.Count == 0 ? null : new Outline(curves, protrusion);

		void AddLobe(PdfPoint start, PdfPoint end)
		{
			double dx = end.X - start.X;
			double dy = end.Y - start.Y;
			double radius = Math.Sqrt(dx * dx + dy * dy) / 2.0;
			if (radius < 1E-07)
				return;
			double nx = winding * dy / 2.0 * bulge;
			double ny = -winding * dx / 2.0 * bulge;
			double tangentX = ArcControl * dx / 2.0;
			double tangentY = ArcControl * dy / 2.0;
			var crest = Interpolate(start, end, 0.5).Offset(nx, ny);
			curves.Add(new(start, start.Offset(nx * ArcControl, ny * ArcControl),
				crest.Offset(-tangentX, -tangentY), crest));
			curves.Add(new(crest, crest.Offset(tangentX, tangentY),
				end.Offset(nx * ArcControl, ny * ArcControl), end));
			protrusion = Math.Max(protrusion, radius * bulge);
		}
	}

	private static PdfPoint Interpolate(PdfPoint a, PdfPoint b, double t) =>
		new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}
