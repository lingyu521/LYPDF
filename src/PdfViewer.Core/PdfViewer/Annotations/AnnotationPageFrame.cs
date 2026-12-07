using System.Linq;
using PdfViewer.Cad;
using PdfViewer.Ocr;

namespace PdfViewer.Annotations;

public sealed record AnnotationPageFrame(OcrPageFrame Frame, double UserUnit = 1.0)
{
	public bool IsValid
	{
		get
		{
			if (Frame.CropPage.IsValid && double.IsFinite(UserUnit) && UserUnit > 0.0 && UserUnit <= 75000.0)
			{
				return new double[6] { Frame.MediaLeft, Frame.MediaBottom, Frame.MediaWidth, Frame.MediaHeight, Frame.CropLeft, Frame.CropBottom }.All(double.IsFinite);
			}
			return false;
		}
	}

	public static AnnotationPageFrame Read(PdfDocument document, int page)
	{
		return new AnnotationPageFrame(OcrPdfRenderer.Frame(document, page), CadPdfPageUnits.Read(document)[page]);
	}
}
