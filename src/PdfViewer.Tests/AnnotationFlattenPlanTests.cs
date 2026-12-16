// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationFlattenPlanTests
{
    private static AnnotSpec Mark(string id, string name, string type = "rect", string? group = null, string? parent = null) =>
        new() { Id = id, Author = name, Type = type, GroupId = group, ParentId = parent, Pts = [new(20, 20), new(90, 65)] };
    private static List<FlattenItem> Items(params AnnotSpec[] marks) =>
        AnnotationFlattenPlan.Inspect(new Dictionary<int, List<AnnotSpec>> { [0] = marks.ToList() }, []);

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1,")]
    [InlineData("2-1")]
    [InlineData("2-7")]
    [InlineData("1,,3")]
    [InlineData("4-")]
    [InlineData("0-3")]
    [InlineData("3-4-5")]
    public void InvalidRangesFailClosed(string range)
    {
        Assert.False(AnnotationFlattenPlan.TryPages(range, 6, out var pages));
        Assert.Empty(pages);
    }

    [Fact]
    public void PageNumbersArePhysicalAndDeduplicated()
    {
        Assert.True(AnnotationFlattenPlan.TryPages("1, 3-5，5", 6, out var result));
        Assert.Equal(new[] { 0, 2, 3, 4 }, result.Order());
        Assert.True(AnnotationFlattenPlan.TryPages("全部", 6, out result));
        Assert.Equal(6, result.Count);
    }

    [Fact]
    public void TypeAndAuthorIntersectWithoutMergingAliases()
    {
        var rows = Items(Mark("1", " A "), Mark("2", "a"), Mark("3", "A", "line"), Mark("4", "  "));
        Assert.Equal("1", Assert.Single(rows, r => r.Reason(new HashSet<string>{"rect"}, new HashSet<string>{"A"}) == FlattenProtection.None).Members[0]);
        Assert.Equal("4", Assert.Single(rows, r => r.Reason(null, new HashSet<string>{""}) == FlattenProtection.None).Members[0]);
        Assert.DoesNotContain(rows, r => r.Reason(null, new HashSet<string>()) == FlattenProtection.None);
        Assert.DoesNotContain(rows, r => r.Reason(new HashSet<string>(), null) == FlattenProtection.None);
    }

    [Fact]
    public void MixedGroupAndNestedRepliesCannotBeSplit()
    {
        var marks = new[] { Mark("1","A",group:"g"), Mark("2","B","line","g"),
            Mark("3","A","reply",parent:"2"), Mark("4","C","reply",parent:"3") };
        var item = Assert.Single(Items(marks));
        Assert.Equal("group", item.Kind);
        Assert.Equal(2, item.Replies.Length);
        Assert.Equal(FlattenProtection.Type, item.Reason(new HashSet<string>{"rect"}, null));
        Assert.Equal(FlattenProtection.GroupAuthor, item.Reason(null, new HashSet<string>{"A"}));
        Assert.Equal(FlattenProtection.ReplyAuthor, item.Reason(null, new HashSet<string>{"A","B"}));
        Assert.Equal(FlattenProtection.None, item.Reason(null, new HashSet<string>{"A","B","C"}));
        marks[3].Locked = true;
        Assert.Equal(FlattenProtection.Locked, Assert.Single(Items(marks)).Reason(null, null));
    }

    [Fact]
    public void AllDrawingSymbolsAreAtomicAndIncompleteOnesAreProtected()
    {
        foreach (var tool in DraftingSymbols.ToolbarTools)
        {
            var marks = DraftingSymbols.Build(DraftingSymbols.At(tool, new(100,100)), a =>
            {
                a.TextContentWidth = a.TextBoxWidth = 4 + a.FontSize * a.Text!.Length * .55;
                a.TextContentHeight = a.TextBoxHeight = 4 + a.FontSize;
                return true;
            });
            var item = Assert.Single(Items(marks.ToArray()));
            Assert.Equal("draft:" + tool.Kind, item.Kind);
            Assert.Equal(FlattenProtection.None, item.Protection);
            Assert.Equal(FlattenProtection.Incomplete, Assert.Single(Items(marks.Skip(1).ToArray())).Protection);
        }
    }

    [Fact]
    public void DuplicatesAreProtectedOnOnePageAndIndependentOnDifferentPages()
    {
        Assert.Equal(FlattenProtection.Incomplete, Assert.Single(Items(Mark("x","A"), Mark("x","B"))).Protection);
        var two = AnnotationFlattenPlan.Inspect(new Dictionary<int,List<AnnotSpec>> { [0]=[Mark("x","A")], [1]=[Mark("x","B")] }, []);
        Assert.Equal(2, two.Count);
        Assert.All(two, row => Assert.Equal(FlattenProtection.None, row.Protection));
    }

    [Fact]
    public void ShxIsNeverAFlattenCandidateAndVisibleExternalItemsAreReported()
    {
        var helper = new ExternalPdfAnnotation(0,0,PdfiumNative.FPDF_ANNOT_SQUARE,default,"","","AutoCAD SHX Text",0)
            { HasInvisibleCadShxAppearance = true };
        var external = helper with { Index=1, Author="B", HasInvisibleCadShxAppearance=false };
        var only = Assert.Single(AnnotationFlattenPlan.Inspect(new Dictionary<int,List<AnnotSpec>>(), [helper,external]));
        Assert.Equal(FlattenProtection.External, only.Protection);
        Assert.Equal("B", Assert.Single(only.Authors));
    }
}
