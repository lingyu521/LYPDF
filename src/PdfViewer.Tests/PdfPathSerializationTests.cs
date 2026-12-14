// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfPathSerializationTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, -1)]
    [InlineData(-1, 0)]
    public void FourCollinearPointsMustRetainTheLastLeg(int dx, int dy)
    {
        PdfPoint At(int t) => new(10 + t * dx, 20 + t * dy);
        PdfPoint[] points = [At(0), At(3), At(7), At(11)];
        Assert.True(PdfPathSerialization.NeedsProtection(points, closed: false, normalized: false));
        Assert.True(PdfPathSerialization.NeedsProtection(points, closed: true, normalized: false));
    }

    [Fact]
    public void OpenPolylineDoesNotAcquireAFourthEdge()
    {
        PdfPoint[] u = [new(0, 0), new(0, 10), new(5, 10), new(5, 0)];
        Assert.True(PdfPathSerialization.NeedsProtection(u, closed: false, normalized: false));
        Assert.False(PdfPathSerialization.NeedsProtection(u, closed: true, normalized: false));
        PdfPoint[] box = [.. u, u[0]];
        Assert.False(PdfPathSerialization.NeedsProtection(box, closed: true, normalized: false));
        Assert.True(PdfPathSerialization.NeedsProtection(box, closed: true, normalized: true));
    }

    [Fact]
    public void OtherPathsAreNotMarkedDirty()
    {
        PdfPoint[] path = [new(1, 2), new(1, 10), new(7, 10), new(8, 9), new(8, 1)];
        Assert.False(PdfPathSerialization.NeedsProtection(path.AsSpan(0, 3), false, false));
        Assert.False(PdfPathSerialization.NeedsProtection(path.AsSpan(0, 4), false, false));
        Assert.False(PdfPathSerialization.NeedsProtection(path, false, false));
    }
}
