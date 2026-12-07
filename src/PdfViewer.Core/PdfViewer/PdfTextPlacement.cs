namespace PdfViewer;

public sealed record PdfTextPlacement(PdfPoint Baseline, PdfPoint XAxis, PdfPoint DownAxis, double InkWidth, double InkHeight)
{
	public double AdvanceWidth { get; init; }
}
