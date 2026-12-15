namespace PdfViewer;

public sealed class AnnoStyleDefault
{
	public int? ColorArgb { get; set; }

	public double Thickness { get; set; }

	// Distinguish a new, deliberate choice of the former defaults from legacy presets.
	public bool ExplicitStrokePreset { get; set; }

	public string? LineStyle { get; set; }
	public double? CloudIntensity { get; set; }

	public string? FillStyle { get; set; }
	public bool UseSavedFillPattern { get; set; }

	public int? FillColorArgb { get; set; }

	public int? TextFrameColorArgb { get; set; }

	public bool? TextFrame { get; set; }

	public int? TextVerticalAlignment { get; set; }

	public double? TextBoxMinHeight { get; set; }

	public int? HatchColorArgb { get; set; }

	public double FillOpacity { get; set; } = 1.0;

	public bool IsFillHighlight { get; set; }
	public bool UseSavedFillHighlight { get; set; }

	public string? Arrow { get; set; }

	public string? ArrowTail { get; set; }

	public double? FillScale { get; set; }
	public double? FillScaleAt100Percent { get; set; }
	public bool UseCalibratedHatch { get; set; }

	public double FillLineWidth { get; set; }

	public double FillDotSize { get; set; }
}
