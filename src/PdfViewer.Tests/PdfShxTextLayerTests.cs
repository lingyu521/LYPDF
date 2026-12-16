// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfShxTextLayerTests
{
    private static readonly ExternalPdfAnnotation Helper = new(0, 1, PdfiumNative.FPDF_ANNOT_SQUARE,
        new(12, 20, 96, 24), "", "楼梯间", "AutoCAD SHX Text", 0)
        { HasInvisibleCadShxAppearance = true, Flags = 64 };

    [Fact]
    public void OnlyStandaloneInvisibleTextIsConvertible()
    {
        Assert.True(PdfShxTextLayer.CanConvert(Helper));
        foreach (var other in new[] {
            Helper with { Author = "Reviewer" }, Helper with { Subtype = PdfiumNative.FPDF_ANNOT_TEXT },
            Helper with { HasInvisibleCadShxAppearance = false }, Helper with { IsReply = true },
            Helper with { GroupParentIndex = 0 }, Helper with { Flags = 128 }, Helper with { Flags = 512 },
            Helper with { Contents = " \r\n" }, Helper with { Contents = "\0A" },
            Helper with { Contents = "\uFFFD" }, Helper with { Area = default },
            Helper with { Area = new(double.NaN, 0, 1, 1) } })
            Assert.False(PdfShxTextLayer.CanConvert(other));
    }

    [Fact]
    public void RepeatedLabelsInDifferentRoomsStayDistinct()
    {
        var rows = PdfShxTextLayer.Lines([Helper, Helper with { Index = 2 },
            Helper with { Area = new(150, 30, 96, 24) }, Helper with { Contents = "A-12" }], default).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(2, rows.Count(r => r.Text == "楼梯间"));
    }

    [Fact]
    public void MultiLineTextUsesCropOffsetAndRetainsEmptyRowSpacing()
    {
        var rows = PdfShxTextLayer.Lines([Helper with { Contents = "上层\r\n\r\n下层" }], new(50, 10, 300, 500)).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(new PdfPoint(62, 30), rows[0].Quad[0]);
        Assert.Equal(new PdfPoint(158, 38), rows[0].Quad[2]);
        Assert.Equal(new PdfPoint(62, 46), rows[1].Quad[0]);
        Assert.Equal(new PdfPoint(158, 54), rows[1].Quad[2]);
    }

    [Fact]
    public void TallLabelBaselineStaysInsideItsOriginalRectangle()
    {
        var line = PdfShxTextLayer.Lines([Helper with { Area = new(10, 20, 12, 90) }], default).Single();
        Assert.Equal(new PdfPoint(10, 110), line.Quad[0]);
        Assert.Equal(new PdfPoint(10, 20), line.Quad[1]);
        Assert.Equal(new PdfPoint(22, 20), line.Quad[2]);
    }
}
