using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PdfViewer.Services.Diagnostics;

internal static class CurrentUserReportProtection
{
	// With no LOCAL_MACHINE flag, Windows DPAPI scopes the data to the current user.
	private const int UiForbidden = 1;

	public static byte[] Protect(byte[] data) => Transform(data, encrypt: true);
	public static byte[] Unprotect(byte[] data) => Transform(data, encrypt: false);

	private static unsafe byte[] Transform(byte[] data, bool encrypt)
	{
		fixed (byte* input = data)
		{
			var source = new DataBlob { Size = data.Length, Data = (nint)input };
			DataBlob output = default;
			try
			{
				bool succeeded = encrypt
					? CryptProtectData(in source, 0, 0, 0, 0, UiForbidden, out output)
					: CryptUnprotectData(in source, 0, 0, 0, 0, UiForbidden, out output);
				if (!succeeded) throw new Win32Exception(Marshal.GetLastWin32Error());
				return new ReadOnlySpan<byte>((void*)output.Data, output.Size).ToArray();
			}
			finally
			{
				if (output.Data != 0)
				{
					if (!encrypt) CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data, output.Size));
					LocalFree(output.Data);
				}
			}
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct DataBlob
	{
		public int Size;
		public nint Data;
	}

	[DllImport("crypt32.dll", SetLastError = true, ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptProtectData(in DataBlob input, nint description, nint entropy, nint reserved,
		nint prompt, int flags, out DataBlob output);

	[DllImport("crypt32.dll", SetLastError = true, ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptUnprotectData(in DataBlob input, nint descriptionOut, nint entropy, nint reserved,
		nint prompt, int flags, out DataBlob output);

	[DllImport("kernel32.dll", ExactSpelling = true)]
	private static extern nint LocalFree(nint memory);
}

