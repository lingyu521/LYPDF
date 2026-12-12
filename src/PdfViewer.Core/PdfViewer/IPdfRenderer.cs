namespace PdfViewer;

public interface IPdfRenderer
{
	RenderedBitmap Render(int pageIndex, double zoom, int rotation);

	RenderedBitmap RenderRegion(int pageIndex, double dpi, double srcX, double srcY, double srcW, double srcH, bool transparentBackground = false);

	RenderedBitmap RenderThumbnail(int pageIndex, int maxWidth = 130);
}
