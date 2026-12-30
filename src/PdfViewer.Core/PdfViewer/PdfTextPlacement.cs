namespace PdfViewer;

public sealed record PdfTextPlacement(PdfPoint Baseline, PdfPoint XAxis, PdfPoint DownAxis, double InkWidth, double InkHeight)
{
	public double AdvanceWidth { get; init; }

	// Page-space adjustments after each source glyph. Ordinary text needs no array.
	internal double[]? Tracking { get; init; }
}
