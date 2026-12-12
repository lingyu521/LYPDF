namespace PdfViewer.Cad;

public sealed record CadTextEntity : CadEntity
{
	public string Text { get; init; } = "";

	public string FontName { get; init; } = "";

	public CadPoint Position { get; init; }

	public double HeightMm { get; init; }

	public double RotationDegrees { get; init; }

	public double WidthFactor { get; init; } = 1.0;

	public bool Bold { get; init; }

	public bool Italic { get; init; }
}
