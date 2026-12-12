namespace PdfViewer.Services.Drawings;

public sealed record DrawingSetPageResult(DrawingSetPageMatch Match, DrawingPageInfo? Information, string TemplateName, string Error = "");
