// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationPageInsertionTests
{
    private static AnnotSpec Box(string id) => new() { Id = id, Pts = [new(12, 14), new(32, 48)] };

    [Fact]
    public void LaterConflictOrInvalidPageDoesNotInsertEarlierPages()
    {
        var existing = Box("existing");
        Dictionary<int, List<AnnotSpec>> pages = new() { [2] = [existing] };
        var batch = new AnnotationPageInsertion(pages, [
            new(1, AnnotationClipboard.Encode([Box("first")]), new HashSet<string>{"first"}),
            new(2, AnnotationClipboard.Encode([existing]), new HashSet<string>{"existing"})
        ]);
        Assert.Throws<InvalidDataException>(() => batch.Insert(pages, 3));
        Assert.Throws<InvalidDataException>(() => batch.Insert(pages, 2));
        Assert.Same(existing, Assert.Single(Assert.Single(pages).Value));
    }

    [Fact]
    public void UndoAndRedoAcross69TargetsKeepGroupsIndependentAndExistingListsIntact()
    {
        var a = Box("A");
        a.Type = "stamp";
        a.IsImageAnnotation = true;
        a.RasterW = a.RasterH = 1;
        a.RasterBgra = [10, 20, 30, 255];
        var b = Box("B");
        a.GroupId = b.GroupId = "group";
        var plan = AnnotationPageApplyPlan.Create(AnnotationPageApplyPlan.Capture([a, b]), 0, 70,
            Enumerable.Range(0, 70).Append(1), DateTime.Now);
        var original = new List<AnnotSpec> { Box("fixed") };
        Dictionary<int, List<AnnotSpec>> pages = new() { [0] = [a, b], [2] = original, [3] = [] };
        var batch = new AnnotationPageInsertion(pages, plan);
        batch.Insert(pages, 70);
        Assert.Equal(70, pages.Count);
        Assert.Equal(69, plan.Select(row => pages[row.Page].Last().GroupId).Distinct().Count());
        Assert.All(plan, row => Assert.Equal(pages[row.Page][^1].GroupId, pages[row.Page][^2].GroupId));
        var first = pages[1][0];
        first.Note = "edited";
        first.RasterBgra![0] = 42;
        Assert.Equal(10, pages[2][1].RasterBgra![0]);
        Assert.Equal(10, a.RasterBgra[0]);
        Assert.NotEqual(first.Note, pages[2][1].Note);
        batch.Remove(pages);
        Assert.Equal(3, pages.Count);
        Assert.Empty(pages[3]);
        Assert.Same(original, pages[2]);
        Assert.Single(original);
        batch.Insert(pages, 70);
        Assert.Equal(first.Id, pages[1][0].Id);
        Assert.Equal(10, pages[1][0].RasterBgra![0]);
        Assert.NotEqual(first.Note, pages[1][0].Note);
        Assert.Equal(2, pages[69].Count);
        Assert.Equal(2, pages[0].Count);
    }
}
