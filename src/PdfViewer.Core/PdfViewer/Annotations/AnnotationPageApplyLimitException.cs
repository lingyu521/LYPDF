using System.IO;

namespace PdfViewer.Annotations;

public sealed class AnnotationPageApplyLimitException : IOException
{
	public string Reason { get; }
	public int MaxTargetPages { get; }

	public AnnotationPageApplyLimitException()
		: this("Memory", 0) { }

	internal AnnotationPageApplyLimitException(string reason, int maxTargetPages)
		: base("Annotation page-copy batch exceeds its resource budget.")
	{
		Reason = reason;
		MaxTargetPages = maxTargetPages;
	}
}
