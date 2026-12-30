// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.Navigation;
using Xunit;

namespace PdfViewer.Tests;

public sealed class QuickFindTests
{
    private static QuickFindIndex Atlas() => QuickFindIndex.Build(12,
        page => page switch { 3 => "A-04", 10 or 11 => "D-01", _ => "" },
        [
            new(0, 2, "建筑", "GoTo"), new(1, 3, "平面图", "GoTo"), new(1, 6, "立面图", ""),
            new(0, -1, "结构", ""), new(1, 10, "平面图", ""), new(1, 11, "平面图", "GoTo"),
            new(0, 11, "地下室详图", "GoTo")
        ], [(3, "首层"), (10, "梁配筋"), (11, "梁配筋")]);

    [Theory]
    [InlineData("D-01")]
    [InlineData("  ｄ－０１  ")]
    [InlineData("d‑01")]
    [InlineData("D-01 梁配筋")]
    [InlineData("结构 > 平面图")]
    [InlineData("结构/平面图")]
    [InlineData("结构 梁配筋")]
    public void DuplicatesKeepTheirPhysicalPage(string text) =>
        Assert.Equal([10, 11], Atlas().Find(text).Select(x => x.Page));

    [Fact]
    public void MultipleRoutesKeepOneRowAndShowTheMatchingPath()
    {
        var index = Atlas();
        var hit = Assert.Single(index.Find("建筑 › 平面图"));
        Assert.Equal(3, hit.Page);
        Assert.Equal("A-04", hit.Label);
        Assert.Equal("首层", hit.Drawing);
        Assert.Equal("建筑 › 平面图", hit.Path);
        Assert.Equal("地下室详图", Assert.Single(index.Find("D-01 详图")).Path);
        Assert.Empty(index.Find("结构 地下室详图"));
        Assert.Equal([3, 10, 11], index.Find("平面图").Select(x => x.Page));
        Assert.Equal("结构 › 平面图", index.Describe(11).Path);
    }

    [Theory]
    [InlineData("4")]
    [InlineData("P004")]
    [InlineData("第 ４ 页")]
    [InlineData("Page 4")]
    [InlineData("#4")]
    public void PhysicalPageIsFirstEvenWithConflictingLabels(string text)
    {
        var index = QuickFindIndex.Build(12, p => p == 0 ? "4" : "", [], []);
        Assert.Equal(3, index.Find(text).First().Page);
        Assert.Equal([3, 0], index.Find("4").Select(x => x.Page));
    }

    [Fact]
    public void ExactSheetLabelRanksAboveAPartialAndQueriesDoNotConcatenateNumbers()
    {
        var index = QuickFindIndex.Build(20, n => n switch
        {
            0 => "D-010", 4 => "D-01", 12 => "D-01", 13 => "1/2", _ => ""
        }, [], []);
        Assert.Equal([4, 12, 0], index.Find("Ｄ－０１").Select(x => x.Page));
        Assert.Equal(13, Assert.Single(index.Find("1/2")).Page);
        Assert.Empty(QuickFindIndex.NumbersOnly(20).Find("1 2"));
        Assert.Equal(19, Assert.Single(QuickFindIndex.NumbersOnly(20).Find("20")).Page);
    }

    [Fact]
    public void LocalDestinationsOnlyAndNeverAnImplicitFallback()
    {
        var index = QuickFindIndex.Build(4, _ => "", [
            new(0, 0, "web", "URI"), new(0, 1, "outside", "GoToR"), new(0, 4, "invalid", "GoTo"),
            new(0, -1, "section", ""), new(1, 2, "detail", "GoTo")], []);
        foreach (string query in new[] { "", " ", "web", "outside", "invalid", "0", "5", "-1", "99999999999" })
            Assert.Empty(index.Find(query));
        Assert.Equal(2, Assert.Single(index.Find("section")).Page);
        Assert.Throws<ArgumentOutOfRangeException>(() => index.Describe(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.Find(new string('X', QuickFindIndex.MaxQuery + 1)));
    }

    [Theory]
    [InlineData(DraftKind.SheetTitle, 1, true)]
    [InlineData(DraftKind.SheetTitle, 2, true)]
    [InlineData(DraftKind.SheetTitle, 3, false)]
    [InlineData(DraftKind.Title, 0, true)]
    [InlineData(DraftKind.Title, 1, false)]
    [InlineData(DraftKind.Detail, 1, true)]
    [InlineData(DraftKind.SectionIndex, 1, false)]
    [InlineData(DraftKind.Level, 0, false)]
    public void OnlyTitleAndSheetFieldsAreSearchable(DraftKind kind, int field, bool eligible)
    {
        var item = new AnnotSpec { Type = "text", Text = "A-201", Draft = new(kind, 0, field) };
        Assert.Equal(eligible ? item.Text : null, QuickFindIndex.DrawingText(item));
        item.Draft = null;
        Assert.Null(QuickFindIndex.DrawingText(item));
    }

    [Fact]
    public void BoundedMetadataPreservesPhysicalLookupAndCancelsStaleQueries()
    {
        var index = QuickFindIndex.Build(2400, n => n == 5 ? new string('X', 4096) : "",
            [new(0, -1, "root", ""), new(2, 8, "invalid depth", "")], []);
        Assert.True(index.IsPartial);
        Assert.True(index.Describe(5).Label.Length <= 512);
        Assert.Empty(index.Find("invalid depth"));
        Assert.Equal(2399, Assert.Single(index.Find("2400")).Page);
        using var stop = new CancellationTokenSource();
        int reads = 0;
        Assert.Throws<OperationCanceledException>(() => QuickFindIndex.Build(2000,
            _ => { if (++reads == 14) stop.Cancel(); return ""; }, [], [], stop.Token));
        Assert.Equal(14, reads);
        Assert.Throws<OperationCanceledException>(() => index.Find("root", stop.Token));
    }

    [Fact]
    public void RapidBackAndForwardAreIndependentOfTypingOrFailedJumps()
    {
        var index = Atlas();
        var history = new QuickFindHistory(12);
        int page = 0;
        void Visit(int next) { history.Record(page, next); page = next; }
        bool Navigate(int next) { page = next; return true; }
        Visit(index.Find("D-01")[1].Page);
        Visit(Assert.Single(index.Find("建筑 › 平面图")).Page);
        Assert.Equal([3, 11, 0], history.Recent(page));
        Assert.False(history.Move(page, false, _ => false));
        Assert.Equal(11, history.Target(page, false));
        Assert.True(history.Move(page, false, Navigate));
        Assert.Equal(11, page);
        Assert.Equal(3, history.Target(page, true));
        Assert.Single(index.Find("A-04"));
        Visit(page);
        Assert.True(history.Move(page, true, Navigate));
        Assert.Equal(3, page);
        Assert.True(history.Move(page, false, Navigate));
        Visit(6);
        Assert.Null(history.Target(page, true));
        Assert.Equal([6, 11, 3, 0], history.Recent(page));
        Assert.True(history.Move(page, false, Navigate));
        Assert.True(history.Move(page, false, Navigate));
        Assert.Equal(0, page);
        Assert.False(history.Move(page, false, Navigate));
    }

    [Fact]
    public void ScrollingToADestinationSkipsItAndHistoryIsBounded()
    {
        var history = new QuickFindHistory(347);
        history.Record(-1, 0);
        history.Record(0, 347);
        Assert.Empty(history.Recent(-1));
        for (int page = 1; page < 347; page++) history.Record(page - 1, page);
        Assert.Equal(QuickFindHistory.RecentLimit, history.Recent(346).Distinct().Count());
        int current = 345;
        Assert.Equal(344, history.Target(current, false));
        int jumps = 0;
        while (history.Move(current, false, p => { current = p; return true; })) jumps++;
        Assert.Equal(QuickFindHistory.Capacity - 1, jumps);
        Assert.Equal(346 - QuickFindHistory.Capacity, current);
        for (int i = 0; i < jumps; i++)
            Assert.True(history.Move(current, true, p => { current = p; return true; }));
        Assert.Equal(345, current);
        Assert.Null(history.Target(current, true));
        Assert.Null(new QuickFindHistory(347).Target(current, false));
    }
}
