using System;
using System.Collections.Generic;

namespace PdfViewer.Services.Signatures;

public sealed record PdfSignatureVerificationReport(string SourceSha256, DateTimeOffset VerifiedAt, string Mode, IReadOnlyList<PdfSignatureVerificationResult> Signatures);
