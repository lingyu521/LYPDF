using PdfViewer.Cad;
using PdfViewer.Ocr;

namespace PdfViewer.Drawings;

public static class DrawingFolderPageGeometryReader
{
	public static DrawingFolderPageGeometry Read(PdfDocument doc, int page = 0)
	{
		return Read(doc, page, OcrPdfRenderer.Frame(doc, page));
	}

	public static DrawingFolderPageGeometry Read(PdfDocument doc, int page, OcrPageFrame ocrPageFrame)
	{
		double num = CadPdfPageUnits.Read(doc)[page];
		double num2 = 0.35277777777777775 * num;
		return new DrawingFolderPageGeometry(ocrPageFrame.MediaWidth * num2, ocrPageFrame.MediaHeight * num2, ocrPageFrame.CropPage.DisplayWidth * num2, ocrPageFrame.CropPage.DisplayHeight * num2, ocrPageFrame.Rotation * 90, num);
	}
}
