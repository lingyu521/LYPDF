using System.IO;

namespace PdfViewer.Annotations;

public sealed class AnnotationPageApplyLimitException : IOException
{
	public AnnotationPageApplyLimitException()
		: base("Annotation page-copy batch exceeds its resource budget.")
	{
	}
}
