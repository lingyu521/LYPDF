namespace PdfViewer.Drawings;

public sealed record DrawingFolderSchemeRule(string PaperId, string? Orientation, DrawingFolderTemplateReference Template, bool Family = false);
