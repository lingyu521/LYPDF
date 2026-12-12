using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class TextMarkupOrientation
{
	public static IEnumerable<TextMarkupBand> Bands(AnnotSpec spec)
	{
		if (spec.QuadRects is { Count: > 0 } rectangles)
		{
			for (int i = 0; i < rectangles.Count; i++)
			{
				double rotation = spec.QuadRotations is { } rotations && i < rotations.Count && double.IsFinite(rotations[i])
					? rotations[i] : spec.Rotation;
				TextMarkupQuad? shape = spec.QuadShapes is { } shapes && i < shapes.Count &&
					shapes[i] is { } candidate && candidate.IsNormalized() ? candidate : null;
				yield return new TextMarkupBand(rectangles[i], rotation, shape);
			}
		}
		else if (spec.Pts.Count >= 2)
		{
			var start = spec.Pts[0];
			var end = spec.Pts[1];
			yield return new TextMarkupBand(new PdfRect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
				Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)), spec.Rotation);
		}
	}

	public static (PdfPoint Start, PdfPoint End) Line(AnnotSpec spec, TextMarkupBand band)
	{
		double v = spec.Type == "strikeout" ? 0.5 : 1;
		var quad = band.Quad;
		return (quad.Point(0, v), quad.Point(1, v));
	}

	public static List<WaveBezier> Wave(AnnotSpec spec, TextMarkupBand band)
	{
		var (start, end) = Line(spec, band);
		double length = MeasurementGeometry.Distance(start, end);
		if (length <= 0)
			return [];
		double cosine = (end.X - start.X) / length;
		double sine = (end.Y - start.Y) / length;
		return SquigglyMarkupGeometry.Create(0, length, 0, spec.Thickness)
			.Select(wave => new WaveBezier(Map(wave.Start), Map(wave.Control1), Map(wave.Control2), Map(wave.End))).ToList();

		PdfPoint Map(PdfPoint point) =>
			new(start.X + point.X * cosine - point.Y * sine, start.Y + point.X * sine + point.Y * cosine);
	}

	public static List<TextMarkupBand> ExcludeCovered(IEnumerable<TextMarkupBand> requested, IEnumerable<TextMarkupBand> existing)
	{
		var covered = existing.ToArray();
		var output = new List<TextMarkupBand>();
		foreach (var band in requested)
		{
			var quad = band.Quad;
			double horizontalX = quad.TopEnd.X - quad.TopStart.X;
			double horizontalY = quad.TopEnd.Y - quad.TopStart.Y;
			double verticalX = quad.BottomStart.X - quad.TopStart.X;
			double verticalY = quad.BottomStart.Y - quad.TopStart.Y;
			double determinant = horizontalX * verticalY - horizontalY * verticalX;
			if (determinant <= 0)
				continue;
			double width = Math.Sqrt(horizontalX * horizontalX + horizontalY * horizontalY);
			double height = Math.Sqrt(verticalX * verticalX + verticalY * verticalY);
			var ranges = new List<(double Start, double End)>();
			foreach (var previous in covered)
			{
				if (!Intersects(band.Rect, previous.Rect))
					continue;
				var projected = previous.Quad.Transform(Project);
				var corners = projected.Corners();
				double top = corners.Min(point => point.Y);
				double bottom = corners.Max(point => point.Y);
				if (top > 0.55 || bottom < 0.45 || Math.Min(1, bottom) - Math.Max(0, top) < 0.4)
					continue;

				double first = (projected.TopStart.X + projected.BottomStart.X) / 2;
				double last = (projected.TopEnd.X + projected.Point(1, 1).X) / 2;
				double across = projected.TopEnd.Y - projected.TopStart.Y;
				if (Math.Abs(across) * height > Math.Abs(last - first) * width * 0.05)
					continue;
				double left = Math.Max(0, Math.Min(first, last));
				double right = Math.Min(1, Math.Max(first, last));
				if (right > left)
					ranges.Add((left, right));
			}
			if (ranges.Count == 0)
			{
				output.Add(band);
				continue;
			}
			double tolerance = 0.20 / width;
			double cursor = 0;
			foreach (var (start, end) in ranges.OrderBy(range => range.Start))
			{
				if (start - cursor > tolerance)
					AddSlice(cursor, start);
				cursor = Math.Max(cursor, end);
			}
			if (1 - cursor > tolerance)
				AddSlice(cursor, 1);

			PdfPoint Project(PdfPoint point)
			{
				double x = point.X - quad.TopStart.X;
				double y = point.Y - quad.TopStart.Y;
				return new((x * verticalY - y * verticalX) / determinant,
					(horizontalX * y - horizontalY * x) / determinant);
			}
			void AddSlice(double from, double to)
			{
				var slice = TextMarkupBand.FromQuad(new(quad.Point(from, 0), quad.Point(to, 0), quad.Point(from, 1)), band.Rotation);
				output.Add(band.Shape == null ? slice with { Shape = null } : slice);
			}
		}
		return output;

		static bool Intersects(PdfRect a, PdfRect b) => a.X < b.X + b.Width && b.X < a.X + a.Width &&
			a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
	}
}
