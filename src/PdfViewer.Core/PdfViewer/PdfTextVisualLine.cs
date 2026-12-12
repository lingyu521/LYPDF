namespace PdfViewer;

public sealed record PdfTextVisualLine(int Start, int Length, PdfPoint Baseline, PdfPoint End);
