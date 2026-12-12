namespace PdfViewer.WinUI;

internal sealed record OverlayExportJob(string A, string B, string Output, string Result, int PageA, int PageB, uint ColorA, uint ColorB, int Rotation, OverlayCompositor.AlignMode Align, OverlayCompositor.DisplayMode Mode = OverlayCompositor.DisplayMode.Blend, double ToleranceMm = 0.0, int Dpi = 0, string? Progress = null);
