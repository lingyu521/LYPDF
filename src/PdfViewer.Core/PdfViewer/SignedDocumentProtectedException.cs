using System.IO;

namespace PdfViewer;

public sealed class SignedDocumentProtectedException : IOException
{
	public SignedDocumentProtectedException()
		: base("This PDF contains certificate signatures and is protected against rewriting. Use the unsigned original for editing, or save a byte-for-byte original copy.")
	{
	}
}
