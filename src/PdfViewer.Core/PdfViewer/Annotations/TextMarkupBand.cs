using System;

namespace PdfViewer.Annotations;

// Attachment points use reading order: top start, top end, bottom start, bottom end.
public readonly record struct TextMarkupQuad(PdfPoint TopStart, PdfPoint TopEnd, PdfPoint BottomStart)
{
	public PdfPoint Point(double u, double v) => new(
		TopStart.X + u * (TopEnd.X - TopStart.X) + v * (BottomStart.X - TopStart.X),
		TopStart.Y + u * (TopEnd.Y - TopStart.Y) + v * (BottomStart.Y - TopStart.Y));

	public PdfPoint[] Corners() => [TopStart, TopEnd, Point(1, 1), BottomStart];

	public TextMarkupQuad Transform(Func<PdfPoint, PdfPoint> map) =>
		new(map(TopStart), map(TopEnd), map(BottomStart));

	public bool IsNormalized()
	{
		double area = (TopEnd.X - TopStart.X) * (BottomStart.Y - TopStart.Y) -
			(TopEnd.Y - TopStart.Y) * (BottomStart.X - TopStart.X);
		return area > 0 && Inside(TopStart) && Inside(TopEnd) && Inside(BottomStart) && Inside(Point(1, 1));

		static bool Inside(PdfPoint point) =>
			point.X is >= -0.0001 and <= 1.0001 && point.Y is >= -0.0001 and <= 1.0001;
	}
}

public readonly record struct TextMarkupBand(PdfRect Rect, double Rotation, TextMarkupQuad? Shape = null)
{
	// Shape stores fractions of the bounding rectangle, so it follows existing move and resize operations.
	public TextMarkupQuad Quad => Shape is { } shape ? shape.Transform(ToPage) : new(
		CardinalPoint(0, 0), CardinalPoint(1, 0), CardinalPoint(0, 1));

	public static TextMarkupBand FromQuad(TextMarkupQuad quad, double rotation)
	{
		var opposite = quad.Point(1, 1);
		double left = Math.Min(Math.Min(quad.TopStart.X, quad.TopEnd.X), Math.Min(quad.BottomStart.X, opposite.X));
		double right = Math.Max(Math.Max(quad.TopStart.X, quad.TopEnd.X), Math.Max(quad.BottomStart.X, opposite.X));
		double top = Math.Min(Math.Min(quad.TopStart.Y, quad.TopEnd.Y), Math.Min(quad.BottomStart.Y, opposite.Y));
		double bottom = Math.Max(Math.Max(quad.TopStart.Y, quad.TopEnd.Y), Math.Max(quad.BottomStart.Y, opposite.Y));
		var bounds = new PdfRect(left, top, right - left, bottom - top);
		return new(bounds, rotation, quad.Transform(point => new(
			(point.X - left) / bounds.Width, (point.Y - top) / bounds.Height)));
	}

	private PdfPoint ToPage(PdfPoint point) =>
		new(Rect.X + Rect.Width * point.X, Rect.Y + Rect.Height * point.Y);

	private PdfPoint CardinalPoint(double u, double v)
	{
		var offset = (((int)Math.Round(Rotation / 90.0) % 4 + 4) % 4) switch
		{
			1 => new PdfPoint(1 - v, u),
			2 => new PdfPoint(1 - u, 1 - v),
			3 => new PdfPoint(v, 1 - u),
			_ => new PdfPoint(u, v)
		};
		return ToPage(offset);
	}
}
