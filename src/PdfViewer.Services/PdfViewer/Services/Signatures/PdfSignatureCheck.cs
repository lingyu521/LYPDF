namespace PdfViewer.Services.Signatures;

public sealed record PdfSignatureCheck(string Status, string Code, string Details)
{
	public static PdfSignatureCheck NotChecked(string code = "notChecked", string details = "")
	{
		return new PdfSignatureCheck("notChecked", code, details);
	}
}
