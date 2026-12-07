namespace PdfViewer;

public sealed class HatchEllipse : HatchElement
{
	public float Cx { get; set; }

	public float Cy { get; set; }

	public float Rx { get; set; }

	public float Ry { get; set; }

	public bool Fill { get; set; } = true;

	public bool Stroke { get; set; }
}
