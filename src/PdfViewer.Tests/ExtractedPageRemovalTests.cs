// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.WinUI.Dialogs;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ExtractedPageRemovalTests
{
    [Fact]
    public async Task RemovalRequiresMatchingOutputAndProperSubset()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var staged = new MemoryStream([1, 2, 3]);
            int calls = 0;
            Task<bool> Run(int[] pages) => ExtractedPageRemoval.TryRemoveAsync(staged, path, 3, pages,
                default, () => { }, (items, check) =>
                {
                    check();
                    calls++;
                    Assert.Equal([2, 0], items);
                    return Task.FromResult(true);
                });
            File.WriteAllBytes(path, [3, 2, 1]);
            Assert.False(await Run([2, 0]));
            File.WriteAllBytes(path, [1, 2, 3]);
            foreach (var bad in new int[][] { [], [0, 1, 2], [2, 2], [-1], [3] })
                Assert.False(await Run(bad));
            Assert.True(await Run([2, 0]));
            Assert.Equal(1, calls);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CancellationOrChangedSessionAtSwapPreservesPublishedFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            using var staged = new MemoryStream([1, 2, 3]);
            File.WriteAllBytes(path, staged.ToArray());
            using var cancel = new CancellationTokenSource();
            bool changed = false;
            Task<bool> Run(bool stale) => ExtractedPageRemoval.TryRemoveAsync(staged, path, 3, [1], cancel.Token,
                () => { if (changed) throw new IOException(); }, (_, check) =>
                {
                    if (stale) changed = true;
                    else cancel.Cancel();
                    check();
                    return Task.FromResult(true);
                });
            await Assert.ThrowsAsync<IOException>(() => Run(true));
            changed = false;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(false));
            Assert.Equal(staged.ToArray(), File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }
}
