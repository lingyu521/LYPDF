// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace PdfViewer.Annotations;

// One immutable starting pose per gesture. Outlines are relative to the glyph
// origin, already rotated and scaled to one em. Never re-shape imported text.
public sealed class TextFrameRotation
{
	private readonly PdfPoint _origin, _opposite;
	private readonly double? _boxWidth;
	private readonly double _boxHeight, _width, _height;
	private readonly List<List<PdfPoint>>? _outline;
	public PdfPoint Center { get; }
	public double Angle { get; }

	public TextFrameRotation(AnnotSpec text)
	{
		if (text.Type != "text" || text.HasCallout || text.Pts.Count < 2)
			throw new ArgumentException(nameof(text));
		_origin = text.Pts[0];
		_opposite = text.Pts[1];
		_boxWidth = text.TextBoxWidth;
		_boxHeight = text.TextBoxHeight;
		_width = TextAnnotationGeometry.FrameWidth(text);
		_height = TextAnnotationGeometry.FrameHeight(text);
		Angle = text.Rotation;
		_outline = text.TextOutline;
		Center = AnnotationPlacement.Rotate(_origin.Offset(_width / 2, _height / 2), _origin, Angle);
	}

	public static double Normalize(double angle) => (angle % 360 + 360) % 360;

	public void Restore(AnnotSpec text)
	{
		text.Pts[0] = _origin;
		text.Pts[1] = _opposite;
		text.TextBoxWidth = _boxWidth;
		text.TextBoxHeight = _boxHeight;
		text.Rotation = Angle;
		text.TextOutline = _outline;
	}

	public void RotateTo(AnnotSpec text, double degrees)
	{
		if (!double.IsFinite(degrees))
			return;
		double angle = Normalize(degrees);
		double delta = Math.IEEERemainder(angle - Angle, 360);
		if (Math.Abs(delta) < 1e-8)
		{
			Restore(text);
			return;
		}
		// Legacy frames may derive their size from the diagonal while unrotated.
		text.TextBoxWidth = _boxWidth ?? _width;
		text.TextBoxHeight = _boxHeight > 0 ? _boxHeight : _height;
		text.Rotation = angle;
		TextAnnotationGeometry.PlaceFrameAtOrigin(text, AnnotationPlacement.Rotate(_origin, Center, delta));
		var (sin, cos) = Math.SinCos(delta * Math.PI / 180);
		text.TextOutline = _outline?.ConvertAll(poly => poly.ConvertAll(p =>
			new PdfPoint(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos)));
	}

	public void Drag(AnnotSpec text, PdfPoint start, PdfPoint pointer, bool snap)
	{
		if (Math.Abs(pointer.X - Center.X) + Math.Abs(pointer.Y - Center.Y) < 1e-6)
			return;
		double Direction(PdfPoint p) => Math.Atan2(p.Y - Center.Y, p.X - Center.X);
		double angle = Angle + (Direction(pointer) - Direction(start)) * 180 / Math.PI;
		RotateTo(text, snap ? Math.Round(angle / 15) * 15 : Math.Round(angle, 2));
	}
}
