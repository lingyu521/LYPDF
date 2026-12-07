namespace PdfViewer.Annotations;

public sealed record TextFormatRun(int Start, int Length, string FontFamily, double FontSize);
