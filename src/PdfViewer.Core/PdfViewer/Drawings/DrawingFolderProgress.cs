namespace PdfViewer.Drawings;

public sealed record DrawingFolderProgress(string Stage, int Done, int Total, DrawingFolderRow? Row = null, string? Path = null);
