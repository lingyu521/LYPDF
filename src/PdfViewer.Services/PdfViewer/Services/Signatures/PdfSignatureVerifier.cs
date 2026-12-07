using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Asn1;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Signatures;

public static class PdfSignatureVerifier
{
	private sealed record TimestampResult(PdfSignatureCheck Check, DateTimeOffset? TrustedTime);

	private const int MaximumSignedBytes = 268435456;

	private const string TimestampAttribute = "1.2.840.113549.1.9.16.2.14";

	private static readonly HashSet<string> SupportedDigests = new HashSet<string> { "1.3.14.3.2.26", "2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.2", "2.16.840.1.101.3.4.2.3" };

	private static readonly HashSet<string> SupportedSignatures = new HashSet<string> { "1.2.840.113549.1.1.1", "1.2.840.113549.1.1.5", "1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13", "1.2.840.113549.1.1.10", "1.2.840.10045.4.1", "1.2.840.10045.4.3.2", "1.2.840.10045.4.3.3", "1.2.840.10045.4.3.4" };

	public static Task<PdfSignatureVerificationReport> VerifyAsync(ReadOnlyMemory<byte> source, PdfSignatureInventory inventory, PdfSignatureVerificationOptions? options = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(inventory, "inventory");
		if ((object)options == null)
		{
			options = new PdfSignatureVerificationOptions();
		}
		int networkTimeoutSeconds = options.NetworkTimeoutSeconds;
		if ((networkTimeoutSeconds < 1 || networkTimeoutSeconds > 30))
		{
			throw new ArgumentOutOfRangeException("options", "The network budget must be between 1 and 30 seconds.");
		}
		if (inventory.Signatures.Count > 256)
		{
			throw new InvalidDataException("Too many signatures to verify.");
		}
		cancellationToken.ThrowIfCancellationRequested();
		long num = 0L;
		foreach (PdfSignatureData signature in inventory.Signatures)
		{
			num += signature.Contents.LongLength;
			if (signature.Contents.Length > 16777216 || num > 67108864 || signature.ByteRange.Length > 1024)
			{
				throw new InvalidDataException("The signature inventory exceeds the bounded verification metadata budget.");
			}
		}
		if (source.Length > 301989888)
		{
			throw new InvalidDataException("The original PDF exceeds the bounded verification input budget.");
		}
		source = source.ToArray();
		inventory = new PdfSignatureInventory(inventory.Signatures.Select((PdfSignatureData value) => value with
		{
			Contents = (byte[])value.Contents.Clone(),
			ByteRange = (int[])value.ByteRange.Clone()
		}).ToArray(), Array.Empty<PdfSignatureWidget>());
		return Task.Run(async () =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			string hash = Convert.ToHexString(SHA256.HashData(source.Span));
			List<PdfSignatureVerificationResult> results = new List<PdfSignatureVerificationResult>();
			Stopwatch networkBudget = Stopwatch.StartNew();
			foreach (PdfSignatureData signature2 in inventory.Signatures)
			{
				cancellationToken.ThrowIfCancellationRequested();
				List<PdfSignatureVerificationResult> list = results;
				list.Add(await VerifyOneAsync(source, signature2, options, networkBudget, cancellationToken).ConfigureAwait(continueOnCapturedContext: false));
			}
			cancellationToken.ThrowIfCancellationRequested();
			return new PdfSignatureVerificationReport(hash, DateTimeOffset.UtcNow, options.AllowNetwork ? "online" : "offline", results);
		}, cancellationToken);
	}

	private static async Task<PdfSignatureVerificationResult> VerifyOneAsync(ReadOnlyMemory<byte> source, PdfSignatureData signature, PdfSignatureVerificationOptions options, Stopwatch budget, CancellationToken cancellationToken)
	{
		PdfSignatureInfo pdfSignatureInfo = PdfSignatureReader.Read(signature);
		PdfSignatureRevisionAnalysis pdfSignatureRevisionAnalysis = PdfSignatureRevisionAnalyzer.Analyze(source, signature, cancellationToken);
		PdfSignatureVerificationResult result = new PdfSignatureVerificationResult(signature.Index, pdfSignatureInfo.Certificate?.Signer ?? "", signature.SubFilter, pdfSignatureRevisionAnalysis.SignedRevisionLength, pdfSignatureRevisionAnalysis.HasLaterRevisions, pdfSignatureInfo.CmsDeclaredTime, null, new PdfSignatureCheck(pdfSignatureRevisionAnalysis.Status, pdfSignatureRevisionAnalysis.FailureCode, pdfSignatureRevisionAnalysis.Detail), PdfSignatureCheck.NotChecked(), PdfSignatureCheck.NotChecked(), PdfSignatureCheck.NotChecked(), PdfSignatureCheck.NotChecked(), PdfSignatureCheck.NotChecked(), RevisionCheck(pdfSignatureRevisionAnalysis), Array.Empty<string>());
		if (!pdfSignatureRevisionAnalysis.IsStructurallyValid)
		{
			return result;
		}
		string subFilter = signature.SubFilter;
		if ((!(subFilter == "adbe.pkcs7.detached") && !(subFilter == "ETSI.CAdES.detached")))
		{
			return result with
			{
				Cryptographic = new PdfSignatureCheck("unsupported", "subFilterUnsupported", "This PDF signature SubFilter is not supported.")
			};
		}
		long num = (long)signature.ByteRange[1] + (long)signature.ByteRange[3];
		if (num > 268435456)
		{
			return result with
			{
				Cryptographic = new PdfSignatureCheck("unsupported", "verificationSizeBudget", "The signed content exceeds the 256 MiB verification budget.")
			};
		}
		byte[] signedContent = null;
		SignedCms cms = null;
		try
		{
			byte[] encodedMessage = ReadExactCms(signature.Contents, requireDetached: true);
			signedContent = GC.AllocateUninitializedArray<byte>((int)num);
			ReadOnlySpan<byte> readOnlySpan = source.Span.Slice(0, signature.ByteRange[1]);
			readOnlySpan.CopyTo(signedContent);
			readOnlySpan = source.Span;
			readOnlySpan.Slice(signature.ByteRange[2], signature.ByteRange[3]).CopyTo(signedContent.AsSpan(signature.ByteRange[1]));
			cancellationToken.ThrowIfCancellationRequested();
			cms = new SignedCms(new ContentInfo(signedContent), detached: true);
			cms.Decode(encodedMessage);
			if (cms.SignerInfos.Count != 1 || cms.Certificates.Count > 256)
			{
				return result with
				{
					Cryptographic = new PdfSignatureCheck("unsupported", "cmsSignerCountUnsupported", "Exactly one CMS SignerInfo and a bounded certificate collection are supported per PDF signature.")
				};
			}
			SignerInfo signer = cms.SignerInfos[0];
			using X509Certificate2 signerCertificate = signer.Certificate;
			PdfSignatureCheck pdfSignatureCheck = AlgorithmCheck(signer);
			result = result with
			{
				AlgorithmPolicy = pdfSignatureCheck
			};
			if (pdfSignatureCheck.Status == "unsupported")
			{
				return result with
				{
					Cryptographic = new PdfSignatureCheck("unsupported", "algorithmUnsupported", "The CMS digest or signature algorithm is not supported by this verifier.")
				};
			}
			if (signerCertificate == null)
			{
				return result with
				{
					Cryptographic = new PdfSignatureCheck("unknown", "signerCertificateMissing", "The CMS signer certificate was not found; no external certificate download was attempted.")
				};
			}
			try
			{
				cms.CheckSignature(verifySignatureOnly: true);
			}
			catch (CryptographicException exception)
			{
				return result with
				{
					Cryptographic = new PdfSignatureCheck(IsUnsupportedAlgorithm(exception) ? "unsupported" : "invalid", IsUnsupportedAlgorithm(exception) ? "algorithmUnsupported" : "cmsSignatureMismatch", IsUnsupportedAlgorithm(exception) ? "The platform does not implement this cryptographic algorithm." : "The CMS signature or signed message digest does not match the covered PDF bytes.")
				};
			}
			PdfSignatureCheck pdfSignatureCheck2 = CheckSigningCertificateBinding(signer, signature.SubFilter == "ETSI.CAdES.detached");
			if (pdfSignatureCheck2 != null)
			{
				return result with
				{
					Cryptographic = pdfSignatureCheck2
				};
			}
			result = result with
			{
				Cryptographic = new PdfSignatureCheck("valid", "cmsSignatureValid", "The mathematical CMS signature matches the original bytes covered by this signature; trust and later modifications are separate checks.")
			};
			WindowsSignatureChain.Result result2 = await WindowsSignatureChain.CheckAsync(signerCertificate, cms.Certificates, options.AllowNetwork, RemainingBudget(options, budget), null, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			result = result with
			{
				CertificateTrust = result2.Trust,
				Revocation = result2.Revocation,
				CertificateChainStatus = result2.Errors
			};
			X509KeyUsageExtension x509KeyUsageExtension = signerCertificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
			if (x509KeyUsageExtension != null && (x509KeyUsageExtension.KeyUsages & (X509KeyUsageFlags.NonRepudiation | X509KeyUsageFlags.DigitalSignature)) == 0)
			{
				result = result with
				{
					CertificateTrust = new PdfSignatureCheck("invalid", "certificateUsageInvalid", "The signer certificate key usage does not permit digital signatures or content commitment.")
				};
			}
			TimestampResult timestampResult = await CheckTimestampAsync(signer, options, budget, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			return result with
			{
				Timestamp = timestampResult.Check,
				TrustedTimestampTime = timestampResult.TrustedTime
			};
		}
		catch (Exception ex) when ((ex is AsnContentException || ex is CryptographicException || ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is InvalidOperationException))
		{
			return result with
			{
				Cryptographic = new PdfSignatureCheck("unknown", "cmsMalformedOrUnreadable", "The CMS container could not be interpreted safely; no trust conclusion is available.")
			};
		}
		finally
		{
			if (cms != null)
			{
				foreach (X509Certificate2 certificate in cms.Certificates)
				{
					certificate.Dispose();
				}
			}
			if (signedContent != null)
			{
				CryptographicOperations.ZeroMemory(signedContent);
			}
		}
	}

	private static PdfSignatureCheck RevisionCheck(PdfSignatureRevisionAnalysis analysis)
	{
		if (analysis.IsStructurallyValid)
		{
			if (!analysis.HasLaterRevisions)
			{
				return new PdfSignatureCheck("valid", "noLaterRevision", "The signature covers the current file revision. This is a byte-coverage statement and does not certify the visual content or the signer's identity.");
			}
			return new PdfSignatureCheck("unknown", "laterRevisionsNeedReview", "There are revisions after this signature. Their semantic changes and DocMDP/FieldMDP permission compliance have not been established; a valid historical CMS signature does not validate the current presentation.");
		}
		return new PdfSignatureCheck(analysis.Status, analysis.FailureCode, analysis.Detail);
	}

	private static int RemainingBudget(PdfSignatureVerificationOptions options, Stopwatch stopwatch)
	{
		if (!options.AllowNetwork)
		{
			return 3000;
		}
		return Math.Max(0, (int)((long)options.NetworkTimeoutSeconds * 1000L - stopwatch.ElapsedMilliseconds));
	}

	private static PdfSignatureCheck AlgorithmCheck(SignerInfo signer)
	{
		string text = signer.DigestAlgorithm.Value ?? "";
		string text2 = signer.SignatureAlgorithm.Value ?? "";
		string text3 = signer.Certificate?.PublicKey.Oid.Value ?? "";
		bool flag = !SupportedDigests.Contains(text) || !SupportedSignatures.Contains(text2);
		if (!flag)
		{
			bool flag2 = text3.Length > 0;
			if (flag2)
			{
				bool flag3 = ((text3 == "1.2.840.113549.1.1.1" || text3 == "1.2.840.10045.2.1"));
				flag2 = !flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			return new PdfSignatureCheck("unsupported", "algorithmUnsupported", $"Digest={text}; signature={text2}; publicKey={text3}.");
		}
		flag = text == "1.3.14.3.2.26";
		if (!flag)
		{
			bool flag2 = ((text2 == "1.2.840.113549.1.1.5" || text2 == "1.2.840.10045.4.1"));
			flag = flag2;
		}
		if (flag)
		{
			return new PdfSignatureCheck("warning", "sha1Legacy", "SHA-1 is a legacy collision-weakened digest. Mathematical verification does not make it suitable for new signatures.");
		}
		using RSA rSA = signer.Certificate?.GetRSAPublicKey();
		if (rSA != null && rSA.KeySize < 2048)
		{
			return new PdfSignatureCheck("warning", "weakPublicKey", "The RSA signing key is smaller than 2048 bits.");
		}
		using ECDsa eCDsa = signer.Certificate?.GetECDsaPublicKey();
		if (eCDsa != null && eCDsa.KeySize < 256)
		{
			return new PdfSignatureCheck("warning", "weakEllipticCurveKey", "The elliptic-curve signing key is smaller than 256 bits.");
		}
		return new PdfSignatureCheck("valid", "supportedModernAlgorithm", "The CMS uses a supported SHA-2 digest and supported public-key algorithm.");
	}

	private static byte[] ReadExactCms(ReadOnlyMemory<byte> padded, bool requireDetached)
	{
		ReadOnlyMemory<byte> data = new AsnReader(padded, AsnEncodingRules.BER).ReadEncodedValue();
		ReadOnlySpan<byte> readOnlySpan = padded.Span.Slice(data.Length);
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			if (readOnlySpan[i] != 0)
			{
				throw new InvalidDataException("Nonzero data follows the CMS container.");
			}
		}
		AsnReader asnReader = new AsnReader(data, AsnEncodingRules.BER);
		AsnReader asnReader2 = asnReader.ReadSequence();
		if (asnReader2.ReadObjectIdentifier() != "1.2.840.113549.1.7.2")
		{
			throw new InvalidDataException("Not CMS SignedData.");
		}
		AsnReader asnReader3 = asnReader2.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true));
		AsnReader asnReader4 = asnReader3.ReadSequence();
		asnReader3.ThrowIfNotEmpty();
		asnReader2.ThrowIfNotEmpty();
		asnReader.ThrowIfNotEmpty();
		asnReader4.ReadInteger();
		asnReader4.ReadSetOf(skipSortOrderValidation: true);
		AsnReader asnReader5 = asnReader4.ReadSequence();
		string text = asnReader5.ReadObjectIdentifier();
		if (requireDetached && (text != "1.2.840.113549.1.7.1" || asnReader5.HasData))
		{
			throw new InvalidDataException("A detached PDF CMS signature must omit encapsulated content.");
		}
		return data.ToArray();
	}

	private static PdfSignatureCheck? CheckSigningCertificateBinding(SignerInfo signer, bool required)
	{
		CryptographicAttributeObject[] array = signer.SignedAttributes.Cast<CryptographicAttributeObject>().Where((CryptographicAttributeObject a) =>
		{
			string value = a.Oid.Value;
			return (value == "1.2.840.113549.1.9.16.2.12" || value == "1.2.840.113549.1.9.16.2.47");
		}).ToArray();
		if (array.Length == 0)
		{
			if (!required)
			{
				return null;
			}
			return new PdfSignatureCheck("unsupported", "cadesCertificateBindingMissing", "The CAdES signature has no supported signed signing-certificate binding.");
		}
		CryptographicAttributeObject[] array2 = array;
		foreach (CryptographicAttributeObject cryptographicAttributeObject in array2)
		{
			if (cryptographicAttributeObject.Values.Count != 1)
			{
				return new PdfSignatureCheck("invalid", "signingCertificateBindingInvalid", "The signed certificate binding is ambiguous.");
			}
			AsnReader asnReader = new AsnReader(cryptographicAttributeObject.Values[0].RawData, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence();
			HashAlgorithmName hashAlgorithmName = (cryptographicAttributeObject.Oid.Value.EndsWith(".12", StringComparison.Ordinal) ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
			if (cryptographicAttributeObject.Oid.Value.EndsWith(".47", StringComparison.Ordinal) && asnReader.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
			{
				hashAlgorithmName = HashName(asnReader.ReadSequence().ReadObjectIdentifier());
				if (hashAlgorithmName == default(HashAlgorithmName))
				{
					return new PdfSignatureCheck("unsupported", "certificateBindingAlgorithmUnsupported", "The signing-certificate hash algorithm is unsupported.");
				}
			}
			byte[] array3 = asnReader.ReadOctetString();
			if (!CryptographicOperations.FixedTimeEquals(right: HashData(hashAlgorithmName, signer.Certificate.RawData), left: array3))
			{
				return new PdfSignatureCheck("invalid", "signingCertificateBindingMismatch", "The signed signing-certificate hash does not match the CMS signer certificate.");
			}
		}
		return null;
	}

	private static async Task<TimestampResult> CheckTimestampAsync(SignerInfo signer, PdfSignatureVerificationOptions options, Stopwatch budget, CancellationToken cancellationToken)
	{
		CryptographicAttributeObject[] array = (from CryptographicAttributeObject a in signer.UnsignedAttributes
			where a.Oid.Value == "1.2.840.113549.1.9.16.2.14"
			select a).ToArray();
		if (array.Length == 0)
		{
			return new TimestampResult(new PdfSignatureCheck("notChecked", "timestampAbsent", "No RFC 3161 signature timestamp is present. CMS/PDF declared signing time is not trusted time evidence."), null);
		}
		if (array.Length != 1 || array[0].Values.Count != 1)
		{
			return new TimestampResult(new PdfSignatureCheck("unsupported", "timestampCountUnsupported", "Multiple or ambiguous timestamp values are not supported."), null);
		}
		SignedCms tokenCms = null;
		X509Certificate2 tsaCertificate = null;
		try
		{
			byte[] rawData = array[0].Values[0].RawData;
			if (!Rfc3161TimestampToken.TryDecode(rawData, out Rfc3161TimestampToken token, out int bytesConsumed) || token == null || bytesConsumed != rawData.Length)
			{
				return new TimestampResult(new PdfSignatureCheck("unknown", "timestampUnreadable", "The timestamp token could not be parsed safely."), null);
			}
			tokenCms = token.AsSignedCms();
			if (tokenCms.SignerInfos.Count != 1)
			{
				return new TimestampResult(new PdfSignatureCheck("unsupported", "timestampCountUnsupported", "The timestamp must have exactly one CMS signer."), null);
			}
			PdfSignatureCheck tsaPolicy = AlgorithmCheck(tokenCms.SignerInfos[0]);
			if (tsaPolicy.Status == "unsupported" || !SupportedDigests.Contains(token.TokenInfo.HashAlgorithmId.Value ?? ""))
			{
				return new TimestampResult(new PdfSignatureCheck("unsupported", "timestampAlgorithmUnsupported", "The timestamp uses an unsupported signature or message-imprint algorithm."), null);
			}
			if (!token.VerifySignatureForSignerInfo(signer, out tsaCertificate) || tsaCertificate == null)
			{
				return new TimestampResult(new PdfSignatureCheck("invalid", "timestampSignatureOrBindingInvalid", "The timestamp signature, TSA certificate constraints, or message-imprint binding to the PDF signature value failed."), null);
			}
			DateTimeOffset time = token.TokenInfo.Timestamp;
			if (time > DateTimeOffset.UtcNow.AddMinutes(5.0))
			{
				return new TimestampResult(new PdfSignatureCheck("invalid", "timestampInFuture", "The timestamp generation time is in the future relative to the system clock."), null);
			}
			X509EnhancedKeyUsageExtension x509EnhancedKeyUsageExtension = tsaCertificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault();
			if (x509EnhancedKeyUsageExtension == null || !x509EnhancedKeyUsageExtension.Critical || x509EnhancedKeyUsageExtension.EnhancedKeyUsages.Count != 1 || x509EnhancedKeyUsageExtension.EnhancedKeyUsages[0].Value != "1.3.6.1.5.5.7.3.8")
			{
				return new TimestampResult(new PdfSignatureCheck("invalid", "tsaCertificateUsageInvalid", "RFC 3161 requires an exclusive critical timeStamping extended-key usage."), null);
			}
			WindowsSignatureChain.Result result = await WindowsSignatureChain.CheckAsync(tsaCertificate, tokenCms.Certificates, options.AllowNetwork, RemainingBudget(options, budget), time, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (result.Trust.Status == "invalid" || result.Revocation.Status == "invalid")
			{
				return new TimestampResult(new PdfSignatureCheck("invalid", "timestampCertificateInvalid", "The timestamp mathematics and binding passed, but the TSA chain or revocation check failed: " + string.Join(",", result.Errors)), null);
			}
			if (result.Trust.Status != "valid" || result.Revocation.Status != "valid")
			{
				return new TimestampResult(new PdfSignatureCheck("unknown", "timestampTrustUnknown", "The timestamp mathematics and binding passed; TSA trust or revocation remains unknown: " + string.Join(",", result.Errors)), null);
			}
			if (tsaPolicy.Status == "warning" || token.TokenInfo.HashAlgorithmId.Value == "1.3.14.3.2.26")
			{
				return new TimestampResult(new PdfSignatureCheck("warning", "timestampLegacyAlgorithm", "The timestamp mathematics, binding and Windows trust checks passed, but a legacy algorithm prevents treating it as trusted time evidence."), null);
			}
			return new TimestampResult(new PdfSignatureCheck("valid", "timestampVerified", "The RFC 3161 signature, message-imprint binding, TSA usage, Windows trust and revocation checks passed. This does not provide an archived PAdES-LTV validation record."), time);
		}
		catch (Exception ex) when ((ex is AsnContentException || ex is CryptographicException || ex is ArgumentException || ex is InvalidOperationException))
		{
			return new TimestampResult(new PdfSignatureCheck("unknown", "timestampUnreadable", "The timestamp could not be validated safely."), null);
		}
		finally
		{
			tsaCertificate?.Dispose();
			if (tokenCms != null)
			{
				foreach (X509Certificate2 certificate in tokenCms.Certificates)
				{
					certificate.Dispose();
				}
			}
		}
	}

	private static HashAlgorithmName HashName(string oid)
	{
		return oid switch
		{
			"1.3.14.3.2.26" => HashAlgorithmName.SHA1, 
			"2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256, 
			"2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384, 
			"2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512, 
			_ => default, 
		};
	}

	private static byte[] HashData(HashAlgorithmName algorithm, byte[] bytes)
	{
		return algorithm.Name switch
		{
			"SHA1" => SHA1.HashData(bytes), 
			"SHA256" => SHA256.HashData(bytes), 
			"SHA384" => SHA384.HashData(bytes), 
			"SHA512" => SHA512.HashData(bytes), 
			_ => throw new CryptographicException("Unsupported certificate hash."), 
		};
	}

	private static bool IsUnsupportedAlgorithm(CryptographicException exception)
	{
		int hResult = exception.HResult;
		if (hResult == -2146893816 || hResult == -2146893783 || hResult == -2146889726)
		{
			return true;
		}
		return false;
	}
}
