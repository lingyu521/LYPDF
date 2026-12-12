using System;

namespace PdfViewer.Services;

public sealed record PdfSignatureInfo(PdfSignatureData Data, PdfSignatureCertificate? Certificate, string DigestAlgorithm, string SignatureAlgorithm, DateTimeOffset? CmsDeclaredTime, bool HasUnverifiedTimestamp, string? MetadataError)
{
	public bool UsesLegacyDigest
	{
		get
		{
			string digestAlgorithm = DigestAlgorithm;
			if (digestAlgorithm == "SHA-1" || digestAlgorithm == "MD5")
			{
				return true;
			}
			return false;
		}
	}
}
