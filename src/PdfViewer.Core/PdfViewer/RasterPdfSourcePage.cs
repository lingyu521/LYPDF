namespace PdfViewer;

internal sealed record RasterPdfSourcePage(RasterRenderSource? Renderer, RasterPagePlan Plan, int Rotation = 0);
