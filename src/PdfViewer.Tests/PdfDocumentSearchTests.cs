// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfDocumentSearchTests
{
    private static ExternalPdfAnnotation Label(string text, double x = 10, double y = 20) =>
        new(0, 1, PdfiumNative.FPDF_ANNOT_SQUARE, new(x, y, 60, 12), "", text, "AutoCAD SHX Text", 0)
        { HasInvisibleCadShxAppearance = true, Flags = 64 };

    private static List<DocumentFindHit> Search(string query, params ExternalPdfAnnotation[] labels) =>
        PdfDocumentSearch.Match(0, null, null, labels, query, 10000, default);

    [Fact]
    public void NoTextLayerStillSearchesLockedHelpersAndSkipsOrdinaryComments()
    {
        var item = Label("配电间");
        var hit = Assert.Single(Search("配电间", item with { Flags = 128 }, item with { Page = 1 },
            Label("配电间", 100) with { Author = "Reviewer" }, Label("配电间", 200) with { IsReply = true },
            Label("配电间", 300) with { HasInvisibleCadShxAppearance = false },
            Label("配电间", 400) with { GroupParentIndex = 2 }, item with { Area = default }));
        Assert.True(hit.IsShx);
        Assert.Equal("配电间", hit.Snippet);
        Assert.Equal(item.Area, Assert.Single(hit.Rects));
    }

    [Fact]
    public void RepeatedCharactersAndSeparateLocationsRemainNavigable()
    {
        var item = Label("AaAa");
        var hits = Search("aa", item, item with { Index = 2 }, Label("AAAA", 10.1), Label("AAAA", 10, 33));
        Assert.Equal(4, hits.Count);
        Assert.Equal(new PdfRect(10, 20, 30, 12), hits[0].Rects[0]);
        Assert.Equal(new PdfRect(40, 20, 30, 12), hits[1].Rects[0]);
    }

    [Fact]
    public void PreferNativeGlyphsAtTheSamePositionAfterCropAndRotation()
    {
        var chars = new[] { new PdfCharInfo(40, 70, 338, 350, 'A'), new PdfCharInfo(70, 100, 338, 350, 'B') };
        var snapshot = new PdfTextSnapshot(0, chars, 0, 400);
        var frame = new OcrPageFrame(0, 0, 400, 400, 30, 20, 350, 350, 3);
        var hits = PdfDocumentSearch.Match(0, snapshot, frame, [Label("AB"), Label("AB", 80)], "ab", 20, default);
        Assert.Equal(2, hits.Count);
        Assert.False(hits[0].IsShx);
        Assert.Equal(2, hits[0].Rects.Length);
        Assert.True(hits[1].IsShx);
        Assert.Equal(80, hits[1].Rects[0].X);
    }

    [Fact]
    public void PartialAndMultilineMatchesUseOnlyTheMatchingSpan()
    {
        var a = Assert.Single(Search("乙", Label("甲乙丙") with { Area = new(12, 30, 10, 90) }));
        Assert.Equal(new PdfRect(12, 60, 10, 30), a.Rects[0]);
        var b = Assert.Single(Search("下层", Label("上层\r\n下层")));
        Assert.Equal(new PdfRect(10, 26, 60, 6), b.Rects[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PrintedSheetDeterminesFirstAndLastGlyphForSearchAndConversion(int rotation)
    {
        var frame = new OcrPageFrame(-20, -15, 500, 700, 12, 30, 430, 620, rotation);
        var display = new PdfRect(35, 50, 80, 16);
        var label = Label("甲乙丙丁") with { Area = RegionBookmarkLayout.FromDisplay(display, frame.CropPage) };
        var line = PdfShxTextLayer.Lines([label], frame.VisibleRegion, rotation).Single();
        foreach (var (query, i) in new[] { ("甲", 0), ("丁", 3) })
        {
            var hit = Assert.Single(PdfDocumentSearch.Match(0, null, frame, [label], query, 100, default));
            var expected = new PdfRect(35 + 20 * i, 50, 20, 16);
            Assert.Equal(expected, RegionBookmarkLayout.ToDisplay(Assert.Single(hit.Rects), frame.CropPage));
            Assert.Equal(expected, frame.ToDisplay(PdfShxTextLayer.SpanBox(line.Quad, 4, i, 1)));
        }
        var vertical = label with { Area = RegionBookmarkLayout.FromDisplay(new(20, 80, 16, 24), frame.CropPage) };
        var first = PdfDocumentSearch.Match(0, null, frame, [vertical], "甲", 100, default).Single();
        Assert.Equal(new PdfRect(20, 98, 16, 6), RegionBookmarkLayout.ToDisplay(first.Rects.Single(), frame.CropPage));
    }

    [Fact]
    public void LegacyUnitMatrixKeepsOriginalRectangleWhileReversingTheWrongBaseline()
    {
        var up = new PdfiumNative.FS_MATRIX { b = 6, c = -10, e = 58, f = 200 };
        var chars = "ABCD".Select((c, i) => new PdfCharInfo(50, 60, 200 + i * 6, 206 + i * 6, c)).ToArray();
        PdfShxTextLayer.CorrectLegacyRun(chars, 3, up);
        Assert.Equal((50d, 60d, 218d, 224d), (chars[0].L, chars[0].R, chars[0].B, chars[0].T));
        Assert.Equal((50d, 60d, 200d, 206d), (chars[3].L, chars[3].R, chars[3].B, chars[3].T));
        var across = new PdfiumNative.FS_MATRIX { a = 6, d = 10, e = 30, f = 202 };
        var pair = "AB".Select((c, i) => new PdfCharInfo(30 + 6 * i, 36 + 6 * i, 200, 210, c)).ToArray();
        PdfShxTextLayer.CorrectLegacyRun(pair, 2, across);
        Assert.Equal((36d, 42d, 200d, 210d), (pair[0].L, pair[0].R, pair[0].B, pair[0].T));
    }

    [Fact]
    public void DoNotInventMatchesBetweenSeparateConvertedLabels()
    {
        var chars = "AABB".Select((c, i) => new PdfCharInfo(20 * i, 20 * (i + 1), 0, 10, c)).ToArray();
        var frame = new OcrPageFrame(0, 0, 100, 100, 0, 0, 100, 100, 0);
        var snap = new PdfTextSnapshot(0, chars, 0, 100, [0, 2, 4]);
        Assert.Empty(PdfDocumentSearch.Match(0, snap, frame, [], "AB", 10, default));
        Assert.Single(PdfDocumentSearch.Match(0, snap, frame, [], "BB", 10, default));
        Assert.Equal(new PdfRect(50, 20, 20, 12), Search("丙", Label("甲𠀀丙")).Single().Rects.Single());
    }

    [Fact]
    public void CancellationAndTheRemainingBudgetStopScanning()
    {
        IEnumerable<ExternalPdfAnnotation> Items()
        {
            yield return Label("A");
            throw new InvalidOperationException("Read past the result limit.");
        }
        Assert.Single(PdfDocumentSearch.Match(0, null, null, Items(), "a", 1, default));
        Assert.Empty(PdfDocumentSearch.Match(0, null, null, Items(), "a", 0, default));
        Assert.Throws<OperationCanceledException>(() =>
            PdfDocumentSearch.Match(0, null, null, Items(), "a", 10, new CancellationToken(true)));
    }
}
