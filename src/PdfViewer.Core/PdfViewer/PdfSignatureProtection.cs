using System;
using System.Collections.Concurrent;
using System.IO;

namespace PdfViewer;

public static class PdfSignatureProtection
{
	private static readonly ConcurrentDictionary<nint, byte> SignedHandles = new ConcurrentDictionary<nint, byte>();

	public static void Register(nint document, int signatureCount)
	{
		if (document != IntPtr.Zero && signatureCount > 0)
		{
			SignedHandles[document] = 0;
		}
	}

	public static void Unregister(nint document)
	{
		SignedHandles.TryRemove(document, out var _);
	}

	public static int CountSignedSignatures(nint document)
	{
		int num = PdfiumNative.FPDF_GetSignatureCount(document);
		if (num < 0)
		{
			throw new IOException("Cannot inspect the certificate signature inventory; PDF rewriting was stopped.");
		}
		if (num > 10000)
		{
			throw new IOException("Certificate signature inventory exceeds its safety limit.");
		}
		return num;
	}

	public static void RequireUnsignedForRewrite(nint document)
	{
		if (document != IntPtr.Zero)
		{
			if (SignedHandles.ContainsKey(document))
			{
				throw new SignedDocumentProtectedException();
			}
			if (CountSignedSignatures(document) > 0)
			{
				throw new SignedDocumentProtectedException();
			}
		}
	}
}
