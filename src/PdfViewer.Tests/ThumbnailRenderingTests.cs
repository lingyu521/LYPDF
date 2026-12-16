// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ThumbnailRenderingTests
{
    [Fact]
    public void UnreadyViewportEstimatesTheScrolledRowsAndHonorsRealIndices()
    {
        Assert.Equal((4, 5, 2), ThumbnailColumns.Resolve(-1, -1, 2, 6, 460, 240, 225));
        Assert.Equal((0, 3, 2), ThumbnailColumns.Resolve(0, -1, 2, 6, 0, 180, 225));
        Assert.Equal((2, 4, 1), ThumbnailColumns.Resolve(2, 4, 1, 6, 0, 180, 225));
        Assert.Equal((0, 0, 1), ThumbnailColumns.Resolve(-1, -1, 1, 0, 0, 0, 0));
    }

    private static RenderedBitmap Complete() => new(2, 2, 96, 96, new byte[16]);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void IncompleteOrFailedRenderFallsBackOnlyOnce(int failure)
    {
        int calls = 0;
        var bitmap = ThumbnailRendering.Read(() => failure switch
        {
            0 => default,
            1 => new RenderedBitmap(2, 2, 96, 96, new byte[4]),
            _ => throw new IOException()
        }, () => { calls++; return Complete(); }, () => false);
        Assert.Equal(16, bitmap.Pixels.Length);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void FinishedAndCancelledWorkNeverTriggerAnExtraPass()
    {
        var original = Complete();
        var good = ThumbnailRendering.Read(() => original, () => throw new Exception(), () => false);
        Assert.Same(original.Pixels, good.Pixels);
        bool interrupted = false;
        var cancelled = ThumbnailRendering.Read(() => { interrupted = true; return default; },
            () => throw new Exception(), () => interrupted);
        Assert.Null(cancelled.Pixels);
        interrupted = false;
        var stale = ThumbnailRendering.Read(() => default,
            () => { interrupted = true; return original; }, () => interrupted);
        Assert.Null(stale.Pixels);
    }

    [Fact]
    public void AFailedFallbackIsReportedInsteadOfBeingDisplayedAsSuccess()
    {
        Assert.Throws<IOException>(() => ThumbnailRendering.Read(() => default, () => default, () => false));
    }
}
