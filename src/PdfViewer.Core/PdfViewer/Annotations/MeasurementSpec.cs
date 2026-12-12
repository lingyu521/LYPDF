using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

public sealed class MeasurementSpec
{
	public const int AlignedDimensionVersion = 3;
	public const int RoundedDisplayVersion = 4;
	public const int ConfiguredPrecisionVersion = 5;
	public const int DefaultLengthRoundingMm = 1;

	public static int NormalizeLengthRoundingMm(int value) => value is 1 or 5 or 10 ? value : DefaultLengthRoundingMm;

	public int Version { get; set; } = 2;

	public MeasurementKind Kind { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasStyledPathAppearance { get; set; }

	public MeasurementScale Scale { get; set; } = MeasurementScale.FromRatio(1.0);

	public string Unit { get; set; } = "m";

	public int Precision { get; set; } = 2;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? LengthRoundingMm { get; set; }

	public string Name { get; set; } = "";

	public string Category { get; set; } = "";

	// The view at creation defines the projection axes and the side of an aligned dimension.
	public double ProjectionRotation { get; set; }

	public PdfPoint LabelOffset { get; set; }

	public List<List<PdfPoint>>? LabelOutline { get; set; }

	public double LabelWidth { get; set; }

	public double LabelHeight { get; set; }

	public string LabelCacheKey { get; set; } = "";
}
