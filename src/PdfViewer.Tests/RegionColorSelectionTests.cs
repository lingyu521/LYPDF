// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using Xunit;

namespace PdfViewer.Tests;

public sealed class RegionColorSelectionTests
{
    [Theory]
    [InlineData(0, 0, 2384, 1684, 20, 1559)]
    [InlineData(150, 220, 530, 490, 170, 365)]
    [InlineData(-240, -350, 120, -15, -220, -140)]
    public void UsesTheUnrotatedVisibleOriginOnce(float l, float b, float r, float t, double x, double y)
    {
        var bounds = new PdfiumNative.FS_RECTF { left = l, bottom = b, right = r, top = t };
        Assert.True(RegionColorSelection.TryMapToPdf(new PdfRect(20, 35, 100, 90), bounds, out var selection));
        Assert.Equal(new PdfRect(x, y, 100, 90), selection);
        var crossing = new PdfRect(x + 90, y + 30, 25, 10);
        var outside = new PdfRect(x + 101, y + 30, 10, 10);
        Assert.True(RegionColorSelection.Matches(crossing, Matrix3x2.Identity, selection, RegionColorMode.TouchingObjects));
        Assert.False(RegionColorSelection.Matches(crossing, Matrix3x2.Identity, selection, RegionColorMode.WithinRegion));
        Assert.False(RegionColorSelection.Matches(outside, Matrix3x2.Identity, selection, RegionColorMode.TouchingObjects));
    }

    [Theory]
    [InlineData(float.NaN, 0, 100, 100)]
    [InlineData(0, 0, float.PositiveInfinity, 100)]
    [InlineData(30, 0, 30, 100)]
    [InlineData(0, 100, 100, 99)]
    public void RejectsUnusablePageBounds(float l, float b, float r, float t)
    {
        var bounds = new PdfiumNative.FS_RECTF { left = l, bottom = b, right = r, top = t };
        Assert.False(RegionColorSelection.TryMapToPdf(new PdfRect(20, 35, 10, 10), bounds, out _));
    }
}
