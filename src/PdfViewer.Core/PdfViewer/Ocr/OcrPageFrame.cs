namespace PdfViewer.Ocr;

public sealed record OcrPageFrame(double MediaLeft, double MediaBottom, double MediaWidth, double MediaHeight, double CropLeft, double CropBottom, double CropWidth, double CropHeight, int Rotation)
{
	public RegionBookmarkPage CropPage => new RegionBookmarkPage(CropWidth, CropHeight, Rotation);

	public PdfRect VisibleRegion => new PdfRect(CropLeft - MediaLeft, MediaBottom + MediaHeight - CropBottom - CropHeight, CropWidth, CropHeight);

	public PdfRect ToDisplay(PdfRect region)
	{
		return RegionBookmarkLayout.ToDisplay(new PdfRect(region.X - VisibleRegion.X, region.Y - VisibleRegion.Y, region.Width, region.Height), CropPage);
	}

	public PdfPoint FromDisplay(double x, double y)
	{
		PdfRect pdfRect = RegionBookmarkLayout.FromDisplay(new PdfRect(x, y, 0.0, 0.0), CropPage);
		return new PdfPoint(pdfRect.X + VisibleRegion.X, pdfRect.Y + VisibleRegion.Y);
	}

	public PdfPoint ImageToPage(PdfRect displayRegion, int width, int height, double x, double y)
	{
		return FromDisplay(displayRegion.X + x * displayRegion.Width / (double)width, displayRegion.Y + y * displayRegion.Height / (double)height);
	}
}
