namespace PdfViewer.Drawings;

public sealed record DrawingFolderPaperMatch(DrawingFolderPaper? Paper, double ErrorMm, bool Ambiguous);
