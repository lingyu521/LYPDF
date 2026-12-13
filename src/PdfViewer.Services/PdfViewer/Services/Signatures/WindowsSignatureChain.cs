using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Signatures;

internal static class WindowsSignatureChain
{
	internal sealed record Result(PdfSignatureCheck Trust, PdfSignatureCheck Revocation, IReadOnlyList<string> Errors);

	private struct EnhancedUsage
	{
		public uint Count;

		public nint Identifiers;
	}

	private struct UsageMatch
	{
		public uint Type;

		public EnhancedUsage Usage;
	}

	private struct ChainParameters
	{
		public uint Size;

		public UsageMatch RequestedUsage;

		public UsageMatch RequestedIssuancePolicy;

		public uint UrlRetrievalTimeout;

		public int CheckRevocationFreshnessTime;

		public uint RevocationFreshnessTime;

		public nint CacheResync;

		public nint StrongSignParameters;

		public uint StrongSignFlags;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct TrustStatus
	{
		public uint Error;

		public uint Info;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ChainContextPrefix
	{
		public uint Size;

		public TrustStatus Trust;

		public uint ChainCount;
	}

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

	private const uint CacheOnlyUrls = 4u;

	private const uint DisableRootUpdates = 256u;

	private const uint DisableAia = 8192u;

	private const uint AccumulativeTimeout = 134217728u;

	private const uint CheckChainExcludeRoot = 1073741824u;

	private const uint RevocationCacheOnly = 2147483648u;

	internal static async Task<Result> CheckAsync(X509Certificate2 certificate, X509Certificate2Collection certificates, bool allowNetwork, int timeoutMilliseconds, DateTimeOffset? verificationTime, CancellationToken cancellationToken)
	{
		if (!OperatingSystem.IsWindows())
		{
			return Unknown("platformUnsupported");
		}
		if (timeoutMilliseconds <= 0)
		{
			return Unknown("networkBudgetExceeded");
		}
		Stopwatch elapsed = Stopwatch.StartNew();
		if (!(await Gate.WaitAsync(timeoutMilliseconds, cancellationToken).ConfigureAwait(continueOnCapturedContext: false)))
		{
			return Unknown("verificationBusy");
		}
		timeoutMilliseconds -= (int)Math.Min(2147483647L, elapsed.ElapsedMilliseconds);
		if (timeoutMilliseconds <= 0)
		{
			Gate.Release();
			return Unknown("networkBudgetExceeded");
		}
		X509Certificate2 ownedCertificate = null;
		X509Certificate2Collection ownedCertificates = new X509Certificate2Collection();
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			ownedCertificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
			foreach (X509Certificate2 certificate2 in certificates)
			{
				ownedCertificates.Add(X509CertificateLoader.LoadCertificate(certificate2.RawData));
			}
		}
		catch
		{
			ownedCertificate?.Dispose();
			foreach (X509Certificate2 item in ownedCertificates)
			{
				item.Dispose();
			}
			Gate.Release();
			throw;
		}
		Task<Result> task = Task.Run(() =>
		{
			try
			{
				return Check(ownedCertificate, ownedCertificates, allowNetwork, timeoutMilliseconds, verificationTime);
			}
			finally
			{
				ownedCertificate.Dispose();
				foreach (X509Certificate2 item2 in ownedCertificates)
				{
					item2.Dispose();
				}
				Gate.Release();
			}
		}, CancellationToken.None);
		try
		{
			return await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds + 500), cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (TimeoutException)
		{
			return Unknown("networkBudgetExceeded");
		}
	}

	private static Result Check(X509Certificate2 certificate, X509Certificate2Collection certificates, bool allowNetwork, int timeoutMilliseconds, DateTimeOffset? verificationTime)
	{
		nint num = IntPtr.Zero;
		nint chain = IntPtr.Zero;
		nint num2 = IntPtr.Zero;
		try
		{
			num = CertOpenStore(new IntPtr(2), 0u, IntPtr.Zero, 0u, IntPtr.Zero);
			if (num == IntPtr.Zero)
			{
				return Unknown("chainUnavailable");
			}
			foreach (X509Certificate2 certificate2 in certificates)
			{
				if (!CertAddCertificateContextToStore(num, certificate2.Handle, 4u, IntPtr.Zero))
				{
					return Unknown("chainUnavailable");
				}
			}
			ChainParameters parameters = new ChainParameters
			{
				Size = (uint)Marshal.SizeOf<ChainParameters>(),
				UrlRetrievalTimeout = (uint)Math.Clamp(timeoutMilliseconds, 1, 30000)
			};
			uint num3 = 1207968004u;
			if (!allowNetwork)
			{
				num3 |= 0x80000000u;
			}
			if (verificationTime.HasValue)
			{
				DateTimeOffset valueOrDefault = verificationTime.GetValueOrDefault();
				num2 = Marshal.AllocHGlobal(8);
				Marshal.WriteInt64(num2, valueOrDefault.UtcDateTime.ToFileTimeUtc());
			}
			if (!CertGetCertificateChain(IntPtr.Zero, certificate.Handle, num2, num, ref parameters, num3, IntPtr.Zero, out chain))
			{
				return Unknown("chainUnavailable");
			}
			uint errors = Marshal.PtrToStructure<ChainContextPrefix>(chain).Trust.Error;
			List<string> list = (from value in Enum.GetValues<X509ChainStatusFlags>()
				where value != X509ChainStatusFlags.NoError && (errors & (uint)value) != 0
				select value.ToString()).ToList();
			uint num4 = Enum.GetValues<X509ChainStatusFlags>().Aggregate(0u, (uint mask, X509ChainStatusFlags value) => mask | (uint)value);
			if ((errors & ~num4) != 0)
			{
				list.Add("UnrecognizedChainError:0x" + (errors & ~num4).ToString("X8"));
			}
			uint num5 = errors & 0xFEFFFFBBu;
			uint num6 = 65568u;
			PdfSignatureCheck trust;
			if (num5 != 0)
			{
				trust = (((num5 & ~num6) == 0) ? new PdfSignatureCheck("unknown", "untrustedOrIncompleteChain", "The certificate chain cannot be established to a locally trusted root.") : new PdfSignatureCheck("invalid", "certificatePolicyFailed", "The certificate chain has validity, usage, signature, constraint or explicit distrust errors."));
			}
			else
			{
				trust = new PdfSignatureCheck("valid", "windowsSystemTrusted", "The chain is trusted by this Windows user at the checked time; this is not an Adobe AATL/EUTL or legal identity assertion.");
			}
			PdfSignatureCheck pdfSignatureCheck;
			if ((errors & 4) != 0)
			{
				pdfSignatureCheck = new PdfSignatureCheck("invalid", "certificateRevoked", "Windows reports a revoked certificate in the signing chain.");
			}
			else
			{
				pdfSignatureCheck = (((errors & 0x1000040) != 0 || (errors & 0x10000) != 0) ? new PdfSignatureCheck("unknown", allowNetwork ? "revocationUnavailable" : "offlineRevocationUnknown", "No sufficient current revocation evidence was available; this does not mean that the certificate is unrevoked.") : new PdfSignatureCheck("valid", allowNetwork ? "revocationChecked" : "cachedRevocationChecked", "Windows completed revocation checking of the chain excluding the root using the permitted evidence sources."));
			}
			if (pdfSignatureCheck.Status != "invalid" && (errors & 0x20) != 0 && ((ReadOnlySpan<byte>)certificate.SubjectName.RawData.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)certificate.IssuerName.RawData))
			{
				pdfSignatureCheck = new PdfSignatureCheck("unknown", "revocationUnavailable", "No trusted issuer revocation evidence is available for the self-signed certificate.");
			}
			return new Result(trust, pdfSignatureCheck, list);
		}
		catch (Exception ex) when ((ex is CryptographicException || ex is ArgumentException || ex is ExternalException))
		{
			return Unknown("chainUnavailable");
		}
		finally
		{
			if (num2 != IntPtr.Zero)
			{
				Marshal.FreeHGlobal(num2);
			}
			if (chain != IntPtr.Zero)
			{
				CertFreeCertificateChain(chain);
			}
			if (num != IntPtr.Zero)
			{
				CertCloseStore(num, 0u);
			}
		}
	}

	private static Result Unknown(string code)
	{
		return new Result(new PdfSignatureCheck("unknown", code, "Windows certificate chain checking did not complete."), new PdfSignatureCheck("unknown", code, "Certificate revocation status is unknown."), [code]);
	}

	[DllImport("crypt32.dll", SetLastError = true)]
	private static extern nint CertOpenStore(nint provider, uint encoding, nint cryptProvider, uint flags, nint parameter);

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CertAddCertificateContextToStore(nint store, nint certificate, uint disposition, nint output);

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CertGetCertificateChain(nint engine, nint certificate, nint time, nint additionalStore, ref ChainParameters parameters, uint flags, nint reserved, out nint chain);

	[DllImport("crypt32.dll")]
	private static extern void CertFreeCertificateChain(nint chain);

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CertCloseStore(nint store, uint flags);
}
