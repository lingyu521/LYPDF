namespace PdfViewer.Cad;

public sealed record CadProgress(string Stage, int CompletedPages, int TotalPages, int EntityCount = 0);
