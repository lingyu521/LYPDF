using System;
using System.Collections.Generic;

namespace PdfViewer;

public enum PdfContentTextScope { Object, Line, Paragraph }
public enum PdfTextEditRestriction { None, UnicodeMapping, UnsupportedLayout, ResourceLimit, Empty, UnsafeRewrite }
public enum PdfTextWidthMode { Auto, Extend, Fixed }

[Flags]
public enum PdfTextLayoutWarning { None = 0, OutsidePage = 1, ExceedsWidth = 2, NearbyContent = 4 }

public sealed record PdfContentObject(int Index, PdfContentKind Kind, PdfRect Bounds, string Text = "", double FontSize = 0.0)
{
	public PdfTextEditRestriction TextRestriction { get; init; }

	public bool CanEditText => Kind == PdfContentKind.Text && TextRestriction == PdfTextEditRestriction.None;

	public bool InPlaceOnly { get; init; }

	public bool PreserveStream { get; init; }

	public PdfTextWidthMode WidthMode { get; init; }

	public bool FallbackOnly { get; init; }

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
