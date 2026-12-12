namespace PdfViewer.Drawings;

public sealed record DrawingInfoField(string Key, string Name, PdfRect RegionFromCornerMm, bool Required = true, bool SingleLine = true, string Pattern = "");
