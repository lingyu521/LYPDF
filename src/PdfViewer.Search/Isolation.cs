// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

[assembly: SupportedOSPlatform("windows")]
[assembly: InternalsVisibleTo("PdfViewer.Search.Tests")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace PdfViewer.Search;

// Always synchronous. Long-running workers, Parallel.ForEach and notification replay
// can run on different threads. Never hold this scope over an await or invoke UI here.
internal readonly ref struct PlaceholderScope
{
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    internal static extern sbyte RtlQueryThreadPlaceholderCompatibilityMode();

    private readonly sbyte previous;
    private PlaceholderScope(sbyte mode) => previous = mode;

    internal static PlaceholderScope Enter()
    {
        const sbyte expose = 2;
        sbyte before = RtlQueryThreadPlaceholderCompatibilityMode();
        if (before is < 0 or > 2) throw new PlatformNotSupportedException();
        if (before != expose)
        {
            RtlSetThreadPlaceholderCompatibilityMode(expose);
            if (RtlQueryThreadPlaceholderCompatibilityMode() != expose)
            {
                RtlSetThreadPlaceholderCompatibilityMode(before);
                throw new PlatformNotSupportedException();
            }
        }
        return new(before);
    }

    public void Dispose()
    {
        if (previous != 2) RtlSetThreadPlaceholderCompatibilityMode(previous);
    }
}

// Windows DPAPI, current user only. No dialog, plaintext fallback or external package.
internal static unsafe class UserProtection
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public byte* Bytes; }

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CryptProtectData(ref Blob input, nint description, ref Blob entropy,
        nint reserved, nint prompt, uint flags, out Blob result);
    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy,
        nint reserved, nint prompt, uint flags, out Blob result);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint pointer);

    internal static byte[] Protect(byte[] plain, byte[] salt) => Transform(plain, salt, true);
    internal static byte[] Unprotect(byte[] data, byte[] salt) => Transform(data, salt, false);

    private static byte[] Transform(byte[] bytes, byte[] salt, bool encrypt)
    {
        fixed (byte* p = bytes, s = salt)
        {
            var data = new Blob { Size = bytes.Length, Bytes = p };
            var entropy = new Blob { Size = salt.Length, Bytes = s };
            const uint noUi = 1;
            Blob result;
            bool ok = encrypt
                ? CryptProtectData(ref data, 0, ref entropy, 0, 0, noUi, out result)
                : CryptUnprotectData(ref data, 0, ref entropy, 0, 0, noUi, out result);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            try { return new ReadOnlySpan<byte>(result.Bytes, result.Size).ToArray(); }
            finally
            {
                if (!encrypt) CryptographicOperations.ZeroMemory(new Span<byte>(result.Bytes, result.Size));
                LocalFree((nint)result.Bytes);
            }
        }
    }
}
