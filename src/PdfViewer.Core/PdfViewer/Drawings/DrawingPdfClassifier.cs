using System;
using System.IO;

namespace PdfViewer.Drawings;

public static class DrawingPdfClassifier
{
	private const double MillimetersPerPoint = 25.4 / 72;
	private const int MaximumSampledPages = 4;

	private static readonly string[] DrawingApplications =
	[
		"AutoCAD", "pdfplot", "DWG To PDF", "Revit", "MicroStation",
		"BricsCAD", "ZWCAD", "GstarCAD", "ArchiCAD", "Vectorworks", "Tekla Structures"
	];

	private static readonly string[] DrawingNameMarkers =
	[
		"-DWG-", "_DWG_", "图纸目录", "平面图", "布置图", "立面图", "剖面图", "详图", "施工图",
		"floor plan", "shop drawing"
	];

	// Called under the PDFium gate while opening a document.
	public static bool IsDrawing(PdfDocument document)
	{
		if (HasMarker(ReadMetadata(document, "Creator"), DrawingApplications) ||
			HasMarker(ReadMetadata(document, "Producer"), DrawingApplications))
		{
			return true;
		}

		string name = Path.GetFileNameWithoutExtension(document.FilePath);
		bool hasDrawingName = HasMarker(name, DrawingNameMarkers);
		int sampleCount = Math.Min(document.PageCount, MaximumSampledPages);
		int drawingPages = 0;
		for (int sample = 0; sample < sampleCount; sample++)
		{
			int page = sampleCount == 1 ? 0 : (int)((long)sample * (document.PageCount - 1) / (sampleCount - 1));
			var (width, height) = document.GetMediaBox(page);
			if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
			{
				continue;
			}

			DrawingFolderPaper? paper = DrawingFolderPaperCatalog.Recognize(
				width * MillimetersPerPoint, height * MillimetersPerPoint).Paper;
			if (paper != null && (paper.HeightMm >= 594 || (hasDrawingName && paper.HeightMm >= 420)))
			{
				drawingPages++;
			}
		}

		// A cover page can precede a drawing set. A few isolated large pages in a report do not dominate the sample.
		return drawingPages > 0 && drawingPages * 2 >= sampleCount;
	}

	private static bool HasMarker(string value, string[] markers)
	{
		foreach (string marker in markers)
		{
			if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static unsafe string ReadMetadata(PdfDocument document, string tag)
	{
		Span<char> buffer = stackalloc char[512];
		fixed (char* address = buffer)
		{
			uint capacity = (uint)(buffer.Length * sizeof(char));
			uint bytes = PdfiumNative.FPDF_GetMetaText(document.DocPtr, tag, (nint)address, capacity);
			if (bytes < sizeof(char) || bytes > capacity || bytes % sizeof(char) != 0)
			{
				return string.Empty;
			}
			return new string(buffer[..((int)bytes / sizeof(char) - 1)]);
		}
	}
}
