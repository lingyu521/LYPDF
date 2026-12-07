namespace PdfViewer.Services.Cad;

public sealed record CadFontMapping(string SourceFont, string CadStyle, string FontFile, bool Fallback, bool Cjk, double CapHeightFactor = 1.0);
