namespace PdfViewer;

public sealed record PdfSignatureRevisionAnalysis(string Status, string FailureCode, string Detail, long SignedRevisionLength, bool CoversCurrentDocument, bool HasLaterRevisions, uint DeclaredDocMdpPermission, string ModificationAssessment)
{
	public bool IsStructurallyValid => Status == "valid";
}
