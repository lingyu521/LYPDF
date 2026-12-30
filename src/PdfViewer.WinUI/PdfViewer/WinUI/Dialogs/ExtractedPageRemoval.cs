// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.WinUI.Dialogs;

internal static class ExtractedPageRemoval
{
    // Caller holds the source lease. Keep the verified destination leased until
    // the operation has either swapped the source session or safely declined.
    internal static async Task<bool> TryRemoveAsync(Stream verified, string destination, int pageCount,
        int[] pages, CancellationToken token, Action checkSession, Func<int[], Action, Task<bool>> remove)
    {
        token.ThrowIfCancellationRequested();
        var frozen = pages.ToArray();
        if (frozen.Length == 0 || frozen.Length >= pageCount || frozen.Any(p => (uint)p >= pageCount) ||
            frozen.Distinct().Count() != frozen.Length) return false;
        checkSession();
        using var output = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        verified.Position = 0;
        if (output.Length != verified.Length) return false;
        var publishedHash = await SHA256.HashDataAsync(output, token);
        var verifiedHash = await SHA256.HashDataAsync(verified, token);
        if (!publishedHash.SequenceEqual(verifiedHash)) return false;
        Current();
        return await remove(frozen, Current);

        void Current()
        {
            token.ThrowIfCancellationRequested();
            checkSession();
        }
    }
}
