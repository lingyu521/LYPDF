namespace PdfViewer.Cad;

public sealed record CadWarning(string Code, int? Page, string Detail, int Count = 1);
