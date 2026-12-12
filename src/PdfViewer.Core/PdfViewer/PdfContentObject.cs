using System;
using System.Collections.Generic;

namespace PdfViewer;

public sealed record PdfContentObject(int Index, PdfContentKind Kind, PdfRect Bounds, string Text = "", double FontSize = 0.0)
{
	public IReadOnlyList<PdfContentObject> TextParts { get; init; } = Array.Empty<PdfContentObject>();

	public IReadOnlyList<PdfContentObject> TextLines { get; init; } = Array.Empty<PdfContentObject>();

	public double TextBlockWidth { get; init; }

	public double TextLineHeight { get; init; }

	public PdfRect? TextClipBounds { get; init; }

	public bool ReflowText { get; init; }

	public string FontFamily { get; init; } = "";

	public double EffectiveFontSize
	{
		get
		{
			PdfTextPlacement textPlacement = TextPlacement;
			if ((object)textPlacement == null)
			{
				return FontSize;
			}
			return FontSize * Math.Sqrt(textPlacement.DownAxis.X * textPlacement.DownAxis.X + textPlacement.DownAxis.Y * textPlacement.DownAxis.Y);
		}
	}

	public double TextAngle { get; init; }

	public PdfTextPlacement? TextPlacement { get; init; }

	public bool Contains(PdfPoint point, double tolerance = 0.0)
	{
		if (point.X >= Bounds.X - tolerance && point.Y >= Bounds.Y - tolerance && point.X <= Bounds.X + Bounds.Width + tolerance)
		{
			return point.Y <= Bounds.Y + Bounds.Height + tolerance;
		}
		return false;
	}
}
