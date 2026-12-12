using System;
using System.Collections.Generic;

namespace PdfViewer.Services.Signatures;

public sealed record PdfSignatureVerificationResult(int Index, string Signer, string SubFilter, long SignedRevisionLength, bool HasLaterRevisions, DateTimeOffset? DeclaredTime, DateTimeOffset? TrustedTimestampTime, PdfSignatureCheck ByteRange, PdfSignatureCheck Cryptographic, PdfSignatureCheck CertificateTrust, PdfSignatureCheck Revocation, PdfSignatureCheck Timestamp, PdfSignatureCheck AlgorithmPolicy, PdfSignatureCheck Revision, IReadOnlyList<string> CertificateChainStatus);
