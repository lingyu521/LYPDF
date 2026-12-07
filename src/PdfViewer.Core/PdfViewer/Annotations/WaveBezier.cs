namespace PdfViewer.Annotations;

public readonly record struct WaveBezier(PdfPoint Start, PdfPoint Control1, PdfPoint Control2, PdfPoint End);
