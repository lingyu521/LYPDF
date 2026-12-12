namespace PdfViewer.Services.Signatures;

public sealed record PdfSignatureVerificationOptions(bool AllowNetwork = false, int NetworkTimeoutSeconds = 10);
