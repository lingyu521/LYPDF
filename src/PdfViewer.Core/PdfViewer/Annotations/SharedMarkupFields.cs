using System;
using System.Linq;

namespace PdfViewer.Annotations;

internal enum PdfMarkupLineEnding
{
	None, Square, Circle, Diamond, OpenArrow, ClosedArrow, Butt,
	ReverseOpenArrow, ReverseClosedArrow, Slash, Unknown
}

internal static class SharedMarkupFields
{
	// Revu edits the PDF blend mode without updating an older LYPDF style snapshot.
	// Legacy local appearances can carry the blend mode only inside their AP.
	internal static bool FillHighlight(string blendMode, bool saved = false) => blendMode switch
	{
		"Multiply" => true,
		"Normal" => false,
		_ => saved
	};

	internal static float[] ReadNumbers(nint annotation, string key, int capacity, string dictionary = "")
	{
		var values = new float[capacity];
		int count = (int)PdfiumNative.FPDFAnnot_GetLypdfAnnotationNumbers(
			annotation, dictionary, key, values, (nuint)values.Length);
		return count == values.Length ? values : values[..count];
	}

	internal static PdfMarkupLineEnding[] ReadLineEndings(nint annotation)
	{
		var values = new int[2];
		int count = (int)PdfiumNative.FPDFAnnot_GetLypdfAnnotationLineEndings(annotation, values, (nuint)values.Length);
		return values.Take(count).Select(value => (PdfMarkupLineEnding)value).ToArray();
	}
}
