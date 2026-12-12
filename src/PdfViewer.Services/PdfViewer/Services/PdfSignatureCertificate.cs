using System;

namespace PdfViewer.Services;

public sealed record PdfSignatureCertificate(string Signer, string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, string SerialNumber, string Sha256Fingerprint, string PublicKeyAlgorithm, string CertificateSignatureAlgorithm, byte[] Der);
