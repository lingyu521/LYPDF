// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public class ContentDraftHistoryTests
{
    [Fact]
    public void ReplacementWidthUndoAndBranch()
    {
        var h = new ContentDraftHistory();
        var a = new ContentDraftHistory.Frame("甲乙丙", 1, 1, PdfTextWidthMode.Auto, 90);
        h.Record(a);
        var b = a with { Text = "甲文丙", Start = 2, Length = 0 };
        h.Record(b);
        h.Record(b with { Mode = PdfTextWidthMode.Fixed, Width = 70 });
        Assert.Equal(b, h.Step(false));
        Assert.Equal(a, h.Step(false));
        Assert.Equal(b, h.Step(true));
        h.Record(b with { Start = 0 });
        Assert.Equal(70, h.Step(true)!.Value.Width);
        Assert.Equal(0, h.Step(false)!.Value.Start);
        h.Record(a with { Text = "新" });
        Assert.Null(h.Step(true));
    }

    [Fact]
    public void UndoRestoresReverseSelectionAcrossWholeTextElements()
    {
        var h = new ContentDraftHistory();
        var a = new ContentDraftHistory.Frame("甲😀e\u0301乙", 2, 2, PdfTextWidthMode.Auto, 120, true);
        h.Record(a);
        h.Record(a with { Text = "甲中乙", Start = 2, Length = 0, Backwards = false });
        Assert.Equal((5, 1), h.Step(false)!.Value.Selection());
        Assert.Equal((2, 2), h.Step(true)!.Value.Selection());
        Assert.Equal((1, 3), (a with { Text = "甲\r\n乙", Start = 1, Length = 1, Backwards = false }).Selection());
    }

    [Theory]
    [InlineData(1,127)]
    [InlineData(65536,7)]
    public void Limits(int size, int expected)
    {
        var h = new ContentDraftHistory();
        for (int i=0;i<180;i++) h.Record(new(new string((char)i,size),0,0,PdfTextWidthMode.Auto,100));
        int count = 0;
        while (h.Step(false) != null) count++;
        Assert.Equal(expected,count);
    }
}
