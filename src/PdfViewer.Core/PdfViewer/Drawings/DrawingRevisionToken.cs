namespace PdfViewer.Drawings;

public sealed record DrawingRevisionToken(string Text, PdfRect Bounds, double Confidence = 1.0);
