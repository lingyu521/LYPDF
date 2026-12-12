namespace PdfViewer;

public readonly struct RenderedBitmap(int w, int h, double dpiX, double dpiY, byte[] px)
{
	public readonly int Width = w;

	public readonly int Height = h;

	public readonly double DpiX = dpiX;

	public readonly double DpiY = dpiY;

	public readonly byte[] Pixels = px;
}
