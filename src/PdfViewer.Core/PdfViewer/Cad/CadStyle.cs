using System;

namespace PdfViewer.Cad;

public sealed record CadStyle
{
	public string LayerId { get; init; } = "unlayered";

	public CadColor Stroke { get; init; } = new CadColor(0, 0, 0);

	public CadColor Fill { get; init; } = new CadColor(0, 0, 0);

	public double LineWeightMm { get; init; }

	public double[] DashPatternMm { get; init; } = Array.Empty<double>();

	public double DashPhaseMm { get; init; }

	public int LineCap { get; init; }

	public int LineJoin { get; init; }
}
