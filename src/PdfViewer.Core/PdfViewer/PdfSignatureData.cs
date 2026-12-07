namespace PdfViewer;

public sealed record PdfSignatureData(int Index, byte[] Contents, int[] ByteRange, string SubFilter, string Reason, string DeclaredTime, uint DocMdpPermission);
