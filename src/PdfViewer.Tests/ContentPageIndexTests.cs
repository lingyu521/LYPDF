// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ContentPageIndexTests
{
    [Fact]
    public void KeyboardCyclesVisibleTextWithoutSelectingEmptyOrOffscreenItems()
    {
        var view = new PdfRect(10, 10, 80, 80);
        PdfContentObject a = new(5, PdfContentKind.Text, new(70, 35, 20, 15), "title");
        var b = a with { Index = 7, Bounds = new(0, 5, 15, 10), TextRestriction = PdfTextEditRestriction.UnicodeMapping };
        var index = new ContentPageIndex([a with { Index = 1, Kind = PdfContentKind.Path },
            a with { Index = 2, TextRestriction = PdfTextEditRestriction.Empty },
            a with { Index = 3, Bounds = new(90, 30, 2, 3) }, a with { Index = 4, Text = " " }, a, b], 100, 100);
        Assert.Same(a, index.NextText(view, null));
        Assert.Same(b, index.NextText(view, a));
        Assert.Same(a, index.NextText(view, b));
        Assert.Null(index.NextText(new(95,95,4,4), a));
        Assert.Null(index.NextText(default, null));
    }

    [Fact]
    public void DenseIndexPreservesOriginalDrawingOrderAndFrameHit()
    {
        var random = new Random(305);
        var objects = Enumerable.Range(0, 15000).Select(i => new PdfContentObject(i,
            i % 31 == 0 ? PdfContentKind.Text : PdfContentKind.Path,
            new PdfRect(random.Next(-50, 1100), random.Next(-25, 830), random.Next(0, 60), random.Next(0, 25)))).ToList();
        objects.Add(new(objects.Count, PdfContentKind.Path, new(-50, -100, 1800, 1900)));
        var index = new ContentPageIndex(objects, 1024, 800);
        foreach (bool text in new[] { false, true })
        foreach (double units in new[] { .15, 1, 4 })
        for (int i = 0; i < 40; i++)
        {
            var point = new PdfPoint(random.Next(-20, 1050), random.Next(-10, 860));
            var found = index.Hit(point, units, text);
            bool Match(PdfContentObject o) => !text || o.Kind == PdfContentKind.Text;
            var selected = found.FirstOrDefault(o => o.Kind == PdfContentKind.Text);
            var expected = PdfContentInteraction.PickWithFrame(objects, point, units, selected, Match);
            var actual = PdfContentInteraction.PickWithFrame(found, point, units, selected, Match);
            Assert.Same(expected.Object, actual.Object);
            Assert.Equal(expected.OnFrame, actual.OnFrame);
            Assert.True(found.Count < 500);
        }
    }

    [Fact]
    public void IndexStorageDoesNotReplicateLargeGraphicsAcrossCells()
    {
        // Exclude the source list and the warm-up instance from the index budget.
        var frame = new PdfContentObject(0, PdfContentKind.Path, new(-10, -10, 1024, 1024));
        var page = Enumerable.Repeat(frame, 400_000).ToArray();
        page[^1] = new PdfContentObject(page.Length - 1, PdfContentKind.Text, new(2,2,4,5), "A");
        _ = new ContentPageIndex([frame], 1000, 1000);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var index = new ContentPageIndex(page, 1000, 1000);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.InRange(bytes, 0L, 2L * 1024 * 1024);
        Assert.Same(page[^1], Assert.Single(index.Hit(new(4,5), 1, true)));
    }

    [Fact]
    public void EvenWhenFilteredTextRetainsCollisionWithGraphicsAndCapsOverlaps()
    {
        var items = Enumerable.Range(0, 9000).Select(i => new PdfContentObject(i,
            i == 1 ? PdfContentKind.Text : PdfContentKind.Path, new(4, 6, 9, 4))).ToArray();
        var index = new ContentPageIndex(items, 300, 300);
        Assert.Single(index.Hit(new(5,7), 1, true));
        Assert.Same(items, index.Hit(new(5,7), 1));
        var nearby = index.Nearby(new("A", [], [new(5,7,1,1)], true), out bool limited);
        Assert.True(limited);
        Assert.Equal(8192, nearby.Count);
        Assert.Contains(items[0], nearby);
    }
}
