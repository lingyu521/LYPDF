using System.IO;

namespace PdfViewer;

public sealed class PdfSignatureReadBudgetException : IOException
{
	public PdfSignatureReadBudgetException()
		: base("Certificate signature details exceed the read budget.")
	{
	}
}
