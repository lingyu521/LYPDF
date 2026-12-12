using System;
using System.Collections.Generic;
using System.Formats.Asn1;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfViewer.Services;

public static class PdfSignatureReader
{
	private sealed record CertificateCandidate(PdfSignatureCertificate Info, byte[] Issuer, byte[] Serial, byte[]? Ski);

	private static readonly Asn1Tag Context0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);

	private static readonly Asn1Tag Context1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);

	public static PdfSignatureInfo Read(PdfSignatureData signature)
	{
		try
		{
			AsnReader asnReader = new AsnReader(signature.Contents, AsnEncodingRules.BER).ReadSequence();
			if (asnReader.ReadObjectIdentifier() != "1.2.840.113549.1.7.2")
			{
				throw new InvalidDataException("The signature is not a CMS SignedData container.");
			}
			AsnReader asnReader2 = asnReader.ReadSequence(Context0).ReadSequence();
			asnReader2.ReadInteger();
			asnReader2.ReadSetOf();
			asnReader2.ReadSequence();
			List<CertificateCandidate> list = new List<CertificateCandidate>();
			if (asnReader2.HasData && asnReader2.PeekTag().HasSameClassAndValue(Context0))
			{
				AsnReader asnReader3 = asnReader2.ReadSetOf(skipSortOrderValidation: true, Context0);
				while (asnReader3.HasData)
				{
					ReadOnlyMemory<byte> readOnlyMemory = asnReader3.ReadEncodedValue();
					if (readOnlyMemory.Length > 4194304 || list.Count >= 256)
					{
						throw new InvalidDataException("The CMS certificate collection exceeds its size limit.");
					}
					if (readOnlyMemory.Span[0] == 48)
					{
						list.Add(ReadCertificate(readOnlyMemory.ToArray()));
					}
				}
			}
			if (asnReader2.HasData && asnReader2.PeekTag().HasSameClassAndValue(Context1))
			{
				asnReader2.ReadEncodedValue();
			}
			AsnReader asnReader4 = asnReader2.ReadSetOf(skipSortOrderValidation: true);
			if (!asnReader4.HasData)
			{
				throw new InvalidDataException("The CMS container has no SignerInfo.");
			}
			AsnReader asnReader5 = asnReader4.ReadSequence();
			asnReader5.ReadInteger();
			byte[] sidIssuer = null;
			byte[] sidSerial = null;
			byte[] sidSki = null;
			if (asnReader5.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
			{
				sidSki = asnReader5.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
			}
			else
			{
				AsnReader asnReader6 = asnReader5.ReadSequence();
				sidIssuer = asnReader6.ReadEncodedValue().ToArray();
				sidSerial = NormalizeSerial(asnReader6.ReadIntegerBytes().Span);
			}
			string digestAlgorithm = ReadAlgorithm(asnReader5.ReadSequence());
			DateTimeOffset? time = null;
			if (asnReader5.HasData && asnReader5.PeekTag().HasSameClassAndValue(Context0))
			{
				ReadAttributes(asnReader5.ReadSetOf(skipSortOrderValidation: true, Context0), ref time);
			}
			string signatureAlgorithm = ReadAlgorithm(asnReader5.ReadSequence());
			asnReader5.ReadOctetString();
			bool hasUnverifiedTimestamp = asnReader5.HasData && asnReader5.PeekTag().HasSameClassAndValue(Context1) && ReadAttributes(asnReader5.ReadSetOf(skipSortOrderValidation: true, Context1), ref time, readTime: false);
			CertificateCandidate[] array = list.Where((CertificateCandidate c) =>
			{
				if (sidSki == null)
				{
					if (sidIssuer != null && sidSerial != null && ((ReadOnlySpan<byte>)c.Issuer.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)sidIssuer))
					{
						return ((ReadOnlySpan<byte>)c.Serial.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)sidSerial);
					}
					return false;
				}
				return c.Ski != null && ((ReadOnlySpan<byte>)c.Ski.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)sidSki);
			}).ToArray();
			return new PdfSignatureInfo(signature, (array.Length == 1) ? array[0].Info : null, digestAlgorithm, signatureAlgorithm, time, hasUnverifiedTimestamp, (array.Length == 1) ? null : "The CMS signer certificate cannot be identified uniquely.");
		}
		catch (Exception ex) when ((ex is AsnContentException || ex is CryptographicException || ex is InvalidDataException || ex is ArgumentException || ex is OverflowException))
		{
			return new PdfSignatureInfo(signature, null, "", "", null, HasUnverifiedTimestamp: false, ex.Message);
		}
	}

	private static CertificateCandidate ReadCertificate(byte[] bytes)
	{
		using X509Certificate2 x509Certificate = X509CertificateLoader.LoadCertificate(bytes);
		AsnReader asnReader = new AsnReader(bytes, AsnEncodingRules.BER).ReadSequence().ReadSequence();
		if (asnReader.PeekTag().HasSameClassAndValue(Context0))
		{
			asnReader.ReadEncodedValue();
		}
		byte[] serial = NormalizeSerial(asnReader.ReadIntegerBytes().Span);
		asnReader.ReadSequence();
		byte[] issuer = asnReader.ReadEncodedValue().ToArray();
		byte[] ski = x509Certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()?.SubjectKeyIdentifierBytes.ToArray();
		return new CertificateCandidate(new PdfSignatureCertificate(x509Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false), x509Certificate.Subject, x509Certificate.Issuer, new DateTimeOffset(x509Certificate.NotBefore.ToUniversalTime()), new DateTimeOffset(x509Certificate.NotAfter.ToUniversalTime()), x509Certificate.SerialNumber, Convert.ToHexString(SHA256.HashData(bytes)), AlgorithmName(x509Certificate.PublicKey.Oid.Value ?? ""), AlgorithmName(x509Certificate.SignatureAlgorithm.Value ?? ""), bytes), issuer, serial, ski);
	}

	private static byte[] NormalizeSerial(ReadOnlySpan<byte> bytes)
	{
		while (bytes.Length > 1 && bytes[0] == 0)
		{
			bytes = bytes.Slice(1);
		}
		return bytes.ToArray();
	}

	private static string ReadAlgorithm(AsnReader sequence)
	{
		return AlgorithmName(sequence.ReadObjectIdentifier());
	}

	private static bool ReadAttributes(AsnReader attributes, ref DateTimeOffset? time, bool readTime = true)
	{
		bool result = false;
		while (attributes.HasData)
		{
			AsnReader asnReader = attributes.ReadSequence();
			string text = asnReader.ReadObjectIdentifier();
			AsnReader asnReader2 = asnReader.ReadSetOf(skipSortOrderValidation: true);
			if (text == "1.2.840.113549.1.9.16.2.14")
			{
				result = true;
			}
			if (readTime && text == "1.2.840.113549.1.9.5" && asnReader2.HasData)
			{
				time = ((asnReader2.PeekTag().TagValue == 23) ? asnReader2.ReadUtcTime() : asnReader2.ReadGeneralizedTime());
			}
		}
		return result;
	}

	private static string AlgorithmName(string oid)
	{
		return oid switch
		{
			"1.2.840.113549.1.1.1" => "RSA", 
			"1.2.840.113549.1.1.5" => "SHA-1 with RSA", 
			"1.2.840.113549.1.1.11" => "SHA-256 with RSA", 
			"1.2.840.113549.1.1.12" => "SHA-384 with RSA", 
			"1.2.840.113549.1.1.13" => "SHA-512 with RSA", 
			"1.2.840.113549.1.1.10" => "RSA-PSS", 
			"1.2.840.10045.2.1" => "EC", 
			"1.2.840.10045.4.3.2" => "SHA-256 with ECDSA", 
			"1.2.840.113549.2.5" => "MD5", 
			"1.3.14.3.2.26" => "SHA-1", 
			"2.16.840.1.101.3.4.2.1" => "SHA-256", 
			"2.16.840.1.101.3.4.2.2" => "SHA-384", 
			"2.16.840.1.101.3.4.2.3" => "SHA-512", 
			"1.2.156.10197.1.301" => "SM2", 
			"1.2.156.10197.1.401" => "SM3", 
			_ => oid, 
		};
	}
}
