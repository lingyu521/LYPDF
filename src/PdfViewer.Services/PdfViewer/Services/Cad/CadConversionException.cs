using System.IO;

namespace PdfViewer.Services.Cad;

public sealed class CadConversionException(string code) : IOException(CadConversionErrors.MessageFor(code))
{
	public string Code { get; } = CadConversionErrors.Normalize(code);
}
