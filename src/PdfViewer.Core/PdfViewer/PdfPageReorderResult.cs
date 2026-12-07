namespace PdfViewer;

public sealed record PdfPageReorderResult(byte[] Pdf, PdfPageMovePlan Plan)
{
	public PdfPageReorderMetrics? Metrics { get; init; }
}
