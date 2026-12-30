// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Xunit;

namespace PdfViewer.Tests;

public sealed class FilesAndSplitTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void RememberMergesChangesFromAnotherWindowAndDoesNotReviveClearedEntries()
    {
        string file = Path.Combine(_dir.FullName, "recent.json");
        var first = RecentFilesStore.Load(file);
        var second = RecentFilesStore.Load(file);
        Assert.True(first.Remember("A.pdf"));
        Assert.True(second.Remember("B.pdf"));
        Assert.Equal(2, RecentFilesStore.Load(file).Count);
        second.Clear();
        second.Save();
        Assert.True(first.Remember("C.pdf"));
        Assert.Equal(Path.GetFullPath("C.pdf"), Assert.Single(RecentFilesStore.Load(file).Items).Path);
        Assert.True(first.Remember("c.PDF"));
        Assert.Single(RecentFilesStore.Load(file).Items);
    }

    [Fact]
    public void ClearHistoryCommitsOnlyUnderLockAndStaleWindowCannotResurrectEntries()
    {
        string file = Path.Combine(_dir.FullName, "recent.json");
        var first = RecentFilesStore.Load(file);
        Assert.True(first.Remember("A.pdf"));
        var second = RecentFilesStore.Load(file);
        var stale = RecentFilesStore.Load(file);
        Assert.True(second.Remember("B.pdf"));
        using (File.Open(file + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(first.TryClearHistory());
            Assert.Single(first.Items);
            Assert.Equal(2, RecentFilesStore.Load(file).Count);
        }
        Assert.True(first.TryClearHistory());
        Assert.Empty(first.Items);
        Assert.Empty(RecentFilesStore.Load(file).Items);
        second.Refresh();
        Assert.Empty(second.Items);
        Assert.True(stale.Remember("C.pdf"));
        Assert.Equal(Path.GetFullPath("C.pdf"), Assert.Single(RecentFilesStore.Load(file).Items).Path);
    }

    [Fact]
    public void DamagedHistoryIsNotReplacedByOneItem()
    {
        string file = Path.Combine(_dir.FullName, "recent.json");
        File.WriteAllText(file, "[{");
        var store = RecentFilesStore.Load(file);
        Assert.False(store.Remember("A.pdf"));
        Assert.Single(store.Items);
        Assert.Equal("[{", File.ReadAllText(file));
    }

    [Fact]
    public void FailedWritePreservesOriginalAndRemovesStagingFile()
    {
        string file = Path.Combine(_dir.FullName, "important.pdf");
        File.WriteAllText(file, "original");
        Assert.Throws<IOException>(() => AtomicFile.Write(file, stream =>
        {
            stream.WriteByte(1);
            throw new IOException("simulated interruption");
        }));
        Assert.Throws<IOException>(() => AtomicFile.WriteNew(file, [42]));
        Assert.Equal("original", File.ReadAllText(file));
        Assert.Empty(_dir.GetFiles("*.lypdf-tmp"));
    }

    [Fact]
    public void SplitPreservesBookmarkOrderDuplicatePagesAndUserSelectionOrder()
    {
        var children = new List<OutlineItem> {
            new() { Page = 7, Title = "B" }, new() { Page = 2, Title = "A" },
            new() { Page = 2, Title = "alias" }, new() { Page = -1 }, new() { Page = 11 }
        };
        var parts = PdfAssembly.ByBookmarks([9, 7, 6, 1, 2, 6, 0], [new() { Children = children }], 2);
        Assert.Equal(new[] { "书签前页面", "A", "B" }, parts.Select(p => p.Name));
        Assert.Equal(new[] { 1, 0 }, parts[0].Pages);
        Assert.Equal(new[] { 6, 2, 6 }, parts[1].Pages);
        Assert.Equal(new[] { 9, 7 }, parts[2].Pages);
    }

    [Fact]
    public void BookmarkSplitMatchesIntervalReference()
    {
        var random = new Random(42);
        for (int n = 0; n < 100; n++)
        {
            var tree = Enumerable.Range(0, 50).Select(i => new OutlineItem {
                Page = random.Next(120), Title = i.ToString() }).ToList();
            int[] pages = Enumerable.Range(0, n).Select(_ => random.Next(150)).ToArray();
            var marks = tree.OrderBy(x => x.Page).DistinctBy(x => x.Page)
                .Prepend(new OutlineItem { Page = -1, Title = "书签前页面" }).ToArray();
            var expected = marks.Select((m, i) => new PdfSplitPart(m.Title,
                pages.Where(p => p >= m.Page && (i + 1 == marks.Length || p < marks[i + 1].Page)).ToArray()))
                .Where(p => p.Pages.Length != 0).ToArray();
            var actual = PdfAssembly.ByBookmarks(pages, tree, 1);
            Assert.Equal(expected.Select(x => x.Name), actual.Select(x => x.Name));
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i].Pages, actual[i].Pages);
        }
    }

    [Fact]
    public void RangesPreserveOrdinalsAndSkipUnselectedPages()
    {
        var parts = PdfAssembly.ByRanges([0, 2, 5], 6, "1-3；4;6-1,6");
        Assert.Equal(new[] { "1", "3" }, parts.Select(p => p.Name));
        Assert.Equal(new[] { 0, 2 }, parts[0].Pages);
        Assert.Equal(new[] { 5, 2, 0, 5 }, parts[1].Pages);
        Assert.Throws<FormatException>(() => PdfAssembly.ByRanges([0], 6, "1-7"));
    }

    [Fact]
    public void SplitNamesDoNotTruncateHalfASurrogatePair()
    {
        var name = PdfAssembly.SafeFileName(new string('x', 99) + "𠀀.pdf");
        Assert.Equal(99, name.Length);
        Assert.Equal(name, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)));
    }
}
