using System;
using System.IO;

namespace PdfViewer;

public static class PdfBlankDocument
{
	public const int MaximumPages = 100;

	public static void WriteNew(string path, double widthPoints, double heightPoints, int pageCount) =>
		AtomicFile.WriteNew(path, CreateBytes(widthPoints, heightPoints, pageCount));

	public static byte[] CreateBytes(double widthPoints, double heightPoints, int pageCount)
	{
		if (!double.IsFinite(widthPoints) || widthPoints <= 0)
			throw new ArgumentOutOfRangeException(nameof(widthPoints));
		if (!double.IsFinite(heightPoints) || heightPoints <= 0)
			throw new ArgumentOutOfRangeException(nameof(heightPoints));
		if (pageCount < 1 || pageCount > MaximumPages)
			throw new ArgumentOutOfRangeException(nameof(pageCount));

		byte[] bytes;
		using (PdfiumGate.Enter())
		{
			nint document = PdfiumNative.FPDF_CreateNewDocument();
			if (document == 0)
				throw new IOException("PDFium could not create a document.");
			try
			{
				for (int index = 0; index < pageCount; index++)
				{
					nint page = PdfiumNative.FPDFPage_New(document, index, widthPoints, heightPoints);
					if (page == 0)
						throw new IOException("PDFium could not create a blank page.");
					PdfiumNative.FPDF_ClosePage(page);
				}
				using MemoryStream output = new();
				if (!PdfiumSave.SaveTo(document, output).ok)
					throw new IOException("PDFium could not write the blank document.");
				bytes = output.ToArray();
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(document);
			}
			using PdfDocument validated = new(bytes);
			if (validated.PageCount != pageCount)
				throw new IOException("The blank PDF has an unexpected number of pages.");
		}
		return bytes;
	}
}
