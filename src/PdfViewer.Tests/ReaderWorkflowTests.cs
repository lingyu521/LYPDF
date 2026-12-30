// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using PdfViewer.Ocr;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ReaderWorkflowTests
{
    [Fact]
    public void SearchWidthsPreserveFolderAcrossResizes()
    {
        foreach (double w in new double[] { 1, 32, 320, 420, 500, 699, 700, 1024, 2400 })
        foreach (double ratio in new double[] { .16, .34, .75 })
        {
            var (name, size, date) = SearchResultLayout.Widths(w, ratio, 100, 0);
            Assert.True(name > 0 && size > 0 && date > 0 && name + size + date < w);
            if (w >= 500) Assert.True(w - name - size - date >= 130);
        }
    }

    [Fact]
    public void ProjectFilterAcceptsOnlyAbsoluteLocalFolderSyntax()
    {
        foreach (var value in new[] { "", @"\\server\share", @"\\?\C:\folder", "A:relative", "C:/A/../B", "D:/A/*", "E:/A:stream" })
            Assert.Null(SearchResultLayout.ProjectPath(value));
        if (System.OperatingSystem.IsWindows())
            Assert.Equal(@"Z:\图纸\一期", SearchResultLayout.ProjectPath(" Z:/图纸/一期/ "));
    }

    [Fact]
    public void SearchRetainsDistinctParentsAndMapsBackToOriginalFolder()
    {
        const string a = @"C:\drawings\phaseA\common\plans\shared";
        const string b = @"C:\drawings\phaseB\common\plans\shared";
        int common = SearchResultLayout.CommonTail(a, b);
        foreach (int width in new[] { 10, 16, 24, 80 })
        {
            var v = SearchResultLayout.Slice(a, width, common);
            Assert.Contains("A", a[v.Start..v.End]);
            Assert.NotEqual(a[v.Start..v.End], b[v.Start..v.End]);
        }
    }

    [Fact]
    public void SearchTailAndBurstHandling()
    {
        Assert.Equal(@"C:\A", SearchResultLayout.Tail(@"C:\A", 8));
        Assert.EndsWith("报审版", SearchResultLayout.Tail(@"C:\一级目录\二级目录\报审版", 16));
        Assert.EndsWith("🗂", SearchResultLayout.Tail(@"D:\01234567890123456789\🗂", 10));
        Assert.Equal(0, SearchResultLayout.Delay(100));
        Assert.True(SearchResultLayout.Delay(10) > SearchResultLayout.Delay(40));
    }

    [Fact]
    public void LocalSearchDoesNotStealAnExistingReaderShortcut()
    {
        var defaults = new System.Collections.Generic.Dictionary<string, string>
        {
            ["MenuPdfSearch"] = "Ctrl+Shift+F", ["MenuOpen"] = "Ctrl+O", ["QuickFind"] = "Ctrl+Shift+J"
        };
        var keys = ShortcutKey.Resolve(defaults, new System.Collections.Generic.Dictionary<string, string> { ["MenuOpen"] = "Ctrl+Shift+F" });
        Assert.Equal("", keys["MenuPdfSearch"]);
        Assert.Equal("Ctrl+Shift+F", keys["MenuOpen"]);
        Assert.Equal("Ctrl+Shift+J", keys["QuickFind"]);
        Assert.Equal("Ctrl+Shift+F", ShortcutKey.Resolve(defaults, null)["MenuPdfSearch"]);
        Assert.Equal("Ctrl+Alt+F", ShortcutKey.Resolve(defaults,
            new System.Collections.Generic.Dictionary<string,string> { ["MenuPdfSearch"] = "Ctrl+Alt+F" })["MenuPdfSearch"]);
    }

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
    public void QuickFindKeepsExistingBindings()
    {
        const string find = "Ctrl+Shift+J";
        Assert.True(ShortcutKey.TryParse(find, out _));
        var defaults = new Dictionary<string, string> { ["Group"] = "Ctrl+G", ["GoToPage"] = "Ctrl+J",
            ["QuickFind"] = find, ["Other"] = "" };
        var keys = ShortcutKey.Resolve(defaults, new Dictionary<string, string> { ["Other"] = find });
        Assert.Equal("", keys["QuickFind"]);
        Assert.Equal(find, keys["Other"]);
        Assert.Equal("Ctrl+G", keys["Group"]);
        Assert.Equal("Ctrl+J", keys["GoToPage"]);
    }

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
