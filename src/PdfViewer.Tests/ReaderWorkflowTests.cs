// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using PdfViewer.Ocr;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ReaderWorkflowTests
{
    [Theory]
    [InlineData(292, 164, 1)]
    [InlineData(328, 164, 2)]
    [InlineData(552, 164, 3)]
    [InlineData(12, 164, 1)]
    public void ThumbnailColumnsRespectViewport(double width, double cell, int expected) =>
        Assert.Equal(expected, ThumbnailColumns.Count(width, cell));

    [Fact]
    public void MixedRowsDoNotInheritTheTallestPage()
    {
        double[] tops = [0, 124, 248, 520, 644];
        Assert.Equal((0, 2, 3), ThumbnailColumns.Visible(tops, 3, 10, 0, 124));
        Assert.Equal((3, 8, 3), ThumbnailColumns.Visible(tops, 3, 10, 124, 160));
        Assert.Equal((6, 8, 3), ThumbnailColumns.Visible(tops, 3, 10, 248, 272));
        Assert.Equal((9, 9, 3), ThumbnailColumns.Visible(tops, 3, 10, 520, 130));
        Assert.Equal((0, 0, 1), ThumbnailColumns.Visible([0], 1, 0, 0, 0));
    }

    [Theory]
    [InlineData("T")]
    [InlineData("Shift+P")]
    [InlineData("F3")]
    [InlineData("Ctrl++")]
    [InlineData("Ctrl+-")]
    [InlineData("Ctrl+Shift+Tab")]
    [InlineData("Alt+2")]
    [InlineData("Ctrl+Alt+C")]
    public void ShortcutRoundTrip(string text)
    {
        Assert.True(ShortcutKey.TryParse(text, out var key));
        Assert.Equal(text, key.ToString());
    }

    [Theory]
    [InlineData("Ctrl+V")]
    [InlineData("Alt+F4")]
    [InlineData("F8")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Win+S")]
    [InlineData("Tab")]
    [InlineData("F13")]
    public void ReservedAndMalformedShortcutsAreRejected(string value) =>
        Assert.False(ShortcutKey.TryParse(value, out _));

    [Fact]
    public void AssignmentsSupportSwapsClearAndConflictRecovery()
    {
        var defaults = new Dictionary<string, string> { ["one"] = "A", ["two"] = "B", ["three"] = "C" };
        var swaps = new Dictionary<string, string> { ["one"] = "B", ["two"] = "A", ["three"] = "" };
        Assert.Equal(swaps, ShortcutKey.Resolve(defaults, swaps));
        swaps["three"] = "A";
        Assert.Equal(defaults, ShortcutKey.Resolve(defaults, swaps));
    }

    [Fact]
    public void InvisibleFontMapsRealUnicodeIncludingSurrogatePairs()
    {
        var symbols = new Dictionary<Rune, uint> { [new Rune('图')] = 1, [new Rune(0x20000)] = 2 };
        for (int n = 0; n < 99; ++n) symbols.Add(new Rune(0x500 + n), (uint)n + 3);
        string map = PdfOcrTextLayer.UnicodeMap(symbols);
        Assert.Contains("100 beginbfchar", map);
        Assert.Contains("1 beginbfchar", map);
        Assert.Contains("<0001> <56FE>", map);
        Assert.Contains("<0002> <D840DC00>", map);
    }
}
