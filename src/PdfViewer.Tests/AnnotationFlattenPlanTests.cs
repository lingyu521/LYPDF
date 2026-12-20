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
    public void SymbolAboveAnEditableImageRequiresThatImageInTheSameSelection()
    {
        var image = Mark("photo", "A", "stamp");
        image.Pts = [new(0,0), new(400,400)];
        image.IsImageAnnotation = true;
        foreach (var tool in DraftingSymbols.ToolbarTools)
        {
            var parts = DraftingSymbols.Build(DraftingSymbols.At(tool, new(100,100)), a =>
            {
                a.TextContentWidth = a.TextBoxWidth = 4 + a.FontSize * a.Text!.Length * .55;
                a.TextContentHeight = a.TextBoxHeight = 4 + a.FontSize;
                return true;
            });
            var pages = new Dictionary<int, List<AnnotSpec>> { [0] = [image, .. parts] };
            var items = AnnotationFlattenPlan.Inspect(pages, []);
            RevuLabelUnderlays.ProtectSymbols(pages, items, [], default);
            var single = FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { parts.First().Id });
            Assert.Equal(FlattenProtection.Stacking, Assert.Single(single.Decisions).Reason);
            Assert.Empty(single.Selected);
            Assert.Equal(2, FlattenSelection.ByFilters(items, null, null, null).Selected.Length);
            pages[0] = [.. parts, image];
            items = AnnotationFlattenPlan.Inspect(pages, []);
            RevuLabelUnderlays.ProtectSymbols(pages, items, [], default);
            Assert.Single(FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { parts.First().Id }).Selected);
        }
    }

    [Fact]
    public void AFilteredRectangleOrNumberUnderASymbolDoesNotCoverItsTextAfterFlatten()
    {
        var parts = DraftingSymbols.Build(DraftingSymbols.At(
            DraftingSymbols.ToolbarTools.First(t => t.Kind == DraftKind.Level), new(100,100)), a =>
        {
            a.TextContentWidth = a.TextBoxWidth = 42;
            a.TextContentHeight = a.TextBoxHeight = 16;
            return true;
        });
        var fill = Mark("fill", "A");
        fill.FillColor = 0xff00cc00;
        fill.Pts = [new(5,5), new(200,200)];
        var oval = Mark("oval", "B", "ellipse", "Revu:g");
        oval.Pts = [new(60,60), new(160,145)];
        oval.FillColor = 0xffffffff;
        var number = Mark("number", "B", "text", "Revu:g");
        number.Pts = [new(80,80), new(140,120)];
        var pages = new Dictionary<int, List<AnnotSpec>> { [0] = [fill, oval, number, .. parts] };
        var items = AnnotationFlattenPlan.Inspect(pages, []);
        RevuLabelUnderlays.ProtectSymbols(pages, items, [], default);
        var symbol = items.Single(i => i.Kind.StartsWith("draft:", StringComparison.Ordinal));
        Assert.Contains(fill.Id, symbol.Underlays);
        Assert.Contains(oval.Id, symbol.Underlays);
        Assert.Empty(FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { parts.First().Id }).Selected);
        Assert.Equal(3, FlattenSelection.ByFilters(items, null, null, null).Selected.Length);
    }

    [Fact]
    public void NativeImageProtectsOnlyIntersectingSymbolsAboveItOnTheSamePage()
    {
        var parts = DraftingSymbols.Build(DraftingSymbols.At(
            DraftingSymbols.ToolbarTools.First(t => t.Kind == DraftKind.Level), new(100,100)), a =>
        {
            a.TextContentWidth = a.TextBoxWidth = 42;
            a.TextContentHeight = a.TextBoxHeight = 16;
            return true;
        });
        var pages = new Dictionary<int, List<AnnotSpec>> { [0] = parts.ToList() };
        var image = new ExternalPdfAnnotation(0, 4, PdfiumNative.FPDF_ANNOT_SQUARE, new(0,0,300,300),
            "Image", "", "", 0) { IsImageMarkup = true };
        FlattenProtection Reason(ExternalPdfAnnotation underlay, int slot)
        {
            foreach (var part in parts) part.SourceSlot = slot;
            var items = AnnotationFlattenPlan.Inspect(pages, []);
            RevuLabelUnderlays.ProtectSymbols(pages, items, [underlay], default);
            return Assert.Single(items).Protection;
        }
        Assert.Equal(FlattenProtection.Stacking, Reason(image, -1));
        Assert.Equal(FlattenProtection.Stacking, Reason(image, 7));
        Assert.Equal(FlattenProtection.None, Reason(image, 1));
        Assert.Equal(FlattenProtection.None, Reason(image with { Page = 1 }, 7));
        Assert.Equal(FlattenProtection.None, Reason(image with { Area = new(280,280,60,60) }, 7));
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

    [Fact]
    public void CollapsedDuplicateOnRootOrReplyProtectsTheWholeGroup()
    {
        foreach (var index in new[] { 0, 1, 2 })
        {
            var group = new[] { Mark("a", "A", group: "g"), Mark("b", "A", group: "g"),
                Mark("r", "B", "reply", parent: "a") };
            group[index].AmbiguousSourceId = true;
            var items = Items(group);
            var all = FlattenSelection.ByFilters(items, null, null, null);
            var member = FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { "b" });
            Assert.Equal(FlattenProtection.Incomplete, Assert.Single(all.Decisions).Reason);
            Assert.Equal(all.Decisions.Single(), member.Decisions.Single());
            Assert.Empty(member.Selected);
        }
    }

    [Fact]
    public void PreviewIsFrozenAndBoundToOnePreflight()
    {
        var marks = new[] { Mark("a","A"), Mark("b","B"), Mark("c","A","line"), Mark("r","B","reply",parent:"b") };
        var items = Items(marks);
        var pages = new HashSet<int> { 0 };
        var types = new HashSet<string> { "rect" };
        var authors = new HashSet<string> { "B" };
        var plan = FlattenSelection.ByFilters(items, pages, types, authors);
        pages.Clear();
        types.Clear();
        authors.Clear();
        Assert.True(plan.IsFor(items));
        Assert.False(plan.IsFor(Items(marks)));
        Assert.Equal((1, 1, 2), (plan.PageCount, plan.ReplyCount, plan.KeptCount));
        Assert.Equal("b", Assert.Single(plan.Selected).Members.Single());
        Assert.Equal(FlattenProtection.Author, plan.Decisions.Single(d => d.Item.Members.Contains("a")).Reason);
        Assert.Equal(FlattenProtection.Type, plan.Decisions.Single(d => d.Item.Members.Contains("c")).Reason);
        Assert.Empty(FlattenSelection.ByFilters(items, pages, null, null).Decisions);
        Assert.Empty(FlattenSelection.ByFilters(items, null, null, authors).Selected);
        Assert.False(FlattenSelection.Empty.TryResolve(items, out _));
    }

    [Fact]
    public void IdIsPageLocalAndAReplyCannotBeFlattenedAlone()
    {
        var pages = new Dictionary<int, List<AnnotSpec>> {
            [0] = [Mark("same","A")],
            [1] = [Mark("same","A"), Mark("r","B","reply",parent:"same"), Mark("s","C","reply",parent:"r")]
        };
        var items = AnnotationFlattenPlan.Inspect(pages, []);
        var ids = new HashSet<string> { "same" };
        Assert.Throws<ArgumentException>(() => FlattenSelection.ByMembers(items, null, null, ids));
        var plan = FlattenSelection.ByMembers(items, 1, null, ids);
        Assert.Equal(2, plan.ReplyCount);
        Assert.True(plan.TryResolve(items, out var removed));
        Assert.Equal(1, Assert.Single(removed).Key);
        Assert.True(removed[1].SetEquals(["same","r","s"]));
        Assert.Empty(FlattenSelection.ByMembers(items, 1, null, new HashSet<string> { "r" }).Selected);
        var all = FlattenSelection.ByFilters(items, null, null, null);
        Assert.True(all.TryResolve(items, out var both));
        Assert.Equal(2, both.Count);
        Assert.Single(both[0]);
        Assert.Equal(3, both[1].Count);
    }

    [Fact]
    public void RejectChangedGroupsOrRepliesBeforeAnyPageIsProcessed()
    {
        static AnnotSpec[] Fixture() => [Mark("solo","A"), Mark("x","A",group:"g"), Mark("y","B","line","g"),
            Mark("a","A","reply",parent:"x"), Mark("b","B","reply",parent:"a")];
        var items = Items(Fixture());
        var plan = FlattenSelection.ByFilters(items, null, null, null);
        Assert.True(plan.TryResolve(Items(Fixture().Reverse().ToArray()), out var ids));
        Assert.Equal(5, ids[0].Count);
        foreach (var change in new Action<AnnotSpec[]>[] {
            m => m[4].Locked = true, m => m[1].AmbiguousSourceId = true, m => m[2].Type = "rect",
            m => m[4].ParentId = "y", m => m[1].GroupId = "h", m => m[1].Id = "z",
            m => (m[1].Author, m[2].Author) = (m[2].Author, m[1].Author)
        })
        {
            var changed = Fixture();
            change(changed);
            Assert.False(plan.TryResolve(Items(changed), out var none));
            Assert.Empty(none);
        }
        Assert.False(plan.TryResolve(Items([.. Fixture(), Mark("new","B","reply",parent:"b")]), out _));
        Assert.False(plan.TryResolve(Items(Fixture()[..^1]), out _));
    }

    [Fact]
    public void MemberAndFilterSelectionsKeepTheSameProtectedGroups()
    {
        var reply = Mark("r","B","reply",parent:"a");
        var rows = Items(Mark("a","A",group:"g"), Mark("b","A","line","g"), reply, Mark("c","C"));
        var byType = FlattenSelection.ByMembers(rows, 0, new HashSet<string> { "line" }, null);
        var byGroup = FlattenSelection.ByFilters(rows, null, new HashSet<string> { "group" }, null);
        Assert.Same(Assert.Single(byGroup.Selected), Assert.Single(byType.Selected));
        var withoutB = FlattenSelection.ByFilters(rows, null, null, new HashSet<string> { "A" });
        Assert.Equal(FlattenProtection.ReplyAuthor, withoutB.Decisions.Single(d => d.Item.Kind == "group").Reason);
        reply.Locked = true;
        var locked = Items(Mark("a","A",group:"g"), Mark("b","A","line","g"), reply, Mark("c","C"));
        Assert.Equal(FlattenProtection.Locked, Assert.Single(FlattenSelection.ByMembers(locked, 0,
            null, new HashSet<string> { "b" }).Decisions).Reason);
        var remaining = FlattenSelection.ByFilters(locked, null, null, null);
        Assert.True(remaining.TryResolve(locked, out var removed));
        Assert.Equal("c", Assert.Single(removed[0]));
    }

    [Fact]
    public void EditableUnderlaysRespectPaintOrderFiltersAndMembers()
    {
        var fill = Mark("fill", "A");
        fill.Pts = [new(1, 1), new(120, 110)];
        fill.FillColor = 0xffff0000;
        var line = Mark("leader", "B", "line");
        line.Pts = [new(0, 30), new(120, 30)];
        var oval = Mark("oval", "B", "ellipse", "Revu:g");
        var label = Mark("label", "B", "text", "Revu:g");
        var above = Mark("front", "C");
        var items = WithUnderlays(fill, line, oval, label, above);
        var group = items.Single(i => i.Kind == "revu");
        Assert.Equal(new[] { "fill", "leader" }, group.Underlays.ToArray());
        var all = FlattenSelection.ByFilters(items, null, null, null);
        Assert.Equal(4, all.Selected.Length);
        Assert.True(all.TryResolve(items, out _));
        Assert.False(all.TryResolve(WithUnderlays(line, oval, label, fill, above), out _));
        Assert.Empty(FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { "oval" }).Selected);
        Assert.Single(FlattenSelection.ByFilters(items, null, null, new HashSet<string> { "B" }).Selected);
        var chosen = FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { "fill", "label", "leader" });
        Assert.Equal(3, chosen.Selected.Length);
        fill.Locked = true;
        Assert.DoesNotContain(FlattenSelection.ByFilters(WithUnderlays(fill, oval, label), null, null, null).Selected, i => i.Kind == "revu");
    }

    [Fact]
    public void RetainedImagesAndNativeLabelGroupsDoNotBecomeVectorPathCandidates()
    {
        var parents = new HashSet<(int, int)> { (0, 11) };
        var circle = new ExternalPdfAnnotation(0, 11, PdfiumNative.FPDF_ANNOT_CIRCLE, default, "", "", "A", 0);
        foreach (var item in new[] {
            circle, circle with { Index = 12, Subtype = PdfiumNative.FPDF_ANNOT_FREETEXT, GroupParentIndex = 11 },
            circle with { Index = 13, Subtype = PdfiumNative.FPDF_ANNOT_STAMP },
            circle with { Index = 14, Subtype = PdfiumNative.FPDF_ANNOT_SQUARE, IsImageMarkup = true }
        })
        {
            Assert.True(RevuGroupFlattening.IsLabelUnderlay(item, parents));
            Assert.False(RevuGroupFlattening.IsLabelUnderlay(item with { IsReply = true }, parents));
            Assert.False(FlattenPath.Candidate(item));
        }
        Assert.False(RevuGroupFlattening.IsLabelUnderlay(circle with { Page = 1 }, parents));
        Assert.False(RevuGroupFlattening.IsLabelUnderlay(circle with { Index = 9 }, parents));
    }

    [Fact]
    public void RevuLabelsKeepTheirOrderAcrossAuthorsEvenWhenTheLowerGroupIsLocked()
    {
        var bottom = Mark("bottom", "A", "ellipse", "Revu:g1");
        var first = Mark("first", "A", "text", "Revu:g1");
        var top = Mark("top", "B", "ellipse", "Revu:g2");
        var second = Mark("second", "B", "text", "Revu:g2");
        var items = WithUnderlays(bottom, first, top, second);
        Assert.Empty(items.Single(i => i.Members.Contains("first")).Underlays);
        Assert.Equal(new[] { "bottom", "first" }, items.Single(i => i.Members.Contains("second")).Underlays.ToArray());
        Assert.Equal(2, FlattenSelection.ByFilters(items, null, null, null).Selected.Length);
        Assert.Empty(FlattenSelection.ByFilters(items, null, null, new HashSet<string> { "B" }).Selected);
        Assert.Single(FlattenSelection.ByFilters(items, null, null, new HashSet<string> { "A" }).Selected);
        first.Locked = true;
        Assert.Empty(FlattenSelection.ByFilters(WithUnderlays(bottom, first, top, second), null, null, null).Selected);
        Assert.Single(FlattenSelection.ByFilters(WithUnderlays(top, second, bottom, first), null, null, null).Selected);
    }

    [Theory]
    [InlineData("stamp", true)]
    [InlineData("stamp", false)]
    [InlineData("snapshot", false)]
    public void PicturesAboveAndBelowNumbersRespectFiltersAndTheActualPictureBox(string type, bool image)
    {
        var picture = Mark("picture", "A", type);
        picture.IsImageAnnotation = image;
        picture.StampBox = new(1, 1, 120, 110);
        picture.Pts.Clear();
        var rim = Mark("rim", "B", "ellipse", "Revu:g");
        var text = Mark("text", "B", "text", "Revu:g");
        var below = WithUnderlays(picture, rim, text);
        Assert.Equal(2, FlattenSelection.ByFilters(below, null, null, null).Selected.Length);
        Assert.Empty(FlattenSelection.ByFilters(below, null, null, new HashSet<string> { "B" }).Selected);
        var above = WithUnderlays(rim, text, picture);
        Assert.Empty(FlattenSelection.ByMembers(above, 0, null, new HashSet<string> { "picture" }).Selected);
        rim.Locked = true;
        Assert.Empty(FlattenSelection.ByFilters(WithUnderlays(rim, text, picture), null, null, null).Selected);
        rim.Locked = false;
        picture.Locked = true;
        Assert.Empty(FlattenSelection.ByFilters(WithUnderlays(picture, rim, text), null, null, null).Selected);
        picture.StampBox = new(140, 1, 120, 110);
        Assert.Single(FlattenSelection.ByFilters(WithUnderlays(picture, rim, text), null, null, null).Selected);
    }

    [Fact]
    public void OnlyPaintedPathsProtectLabelsAndCalloutBranchesAreIncluded()
    {
        var oval = Mark("oval", "B", "ellipse", "Revu:g");
        var label = Mark("label", "B", "text", "Revu:g");
        var empty = Mark("outline", "A");
        empty.Pts = [new(1, 1), new(200, 150)];
        var triangle = Mark("triangle", "A", "polygon");
        triangle.FillColor = 0xff00ff00;
        triangle.Pts = [new(5, 180), new(200, 5), new(200, 180)];
        var leader = Mark("diagonal", "A", "text");
        leader.Pts = [new(5, 130), new(12, 140), new(14, 135), new(220, 0)];
        leader.Callout = AnnotationCallout.Arrow;
        Assert.Empty(WithUnderlays(empty, triangle, leader, oval, label).Single(i => i.Kind == "revu").Underlays);
        leader.Pts.Add(new(45, 0));
        leader.ExtraLeaderCount = 1;
        Assert.Equal("diagonal", Assert.Single(WithUnderlays(empty, triangle, leader, oval, label)
            .Single(i => i.Kind == "revu").Underlays));
        triangle.Pts = [new(0, 0), new(190, 0), new(95, 185)];
        Assert.Equal("triangle", Assert.Single(WithUnderlays(triangle, oval, label).Single(i => i.Kind == "revu").Underlays));
    }

    [Fact]
    public void KeepingAFillAlsoProtectsTheNumberAndLineAboveIt()
    {
        var fill = Mark("fill", "A");
        fill.FillColor = 0xff00ff00;
        var oval = Mark("oval", "B", "ellipse", "Revu:g");
        var label = Mark("label", "B", "text", "Revu:g");
        var line = Mark("upper", "B", "line");
        line.Pts = [new(80, 42), new(115, 60)];
        var clear = Mark("unrelated", "B", "line");
        clear.Pts = [new(120, 42), new(143, 60)];
        var items = WithUnderlays(fill, oval, label, line, clear);
        items.Reverse();
        Assert.Equal(4, FlattenSelection.ByFilters(items, null, null, null).Selected.Length);
        var partial = FlattenSelection.ByFilters(items, null, null, new HashSet<string> { "B" });
        Assert.Equal("unrelated", Assert.Single(partial.Selected).Members[0]);
        Assert.Equal(2, partial.Decisions.Count(d => d.Reason == FlattenProtection.Stacking));
        Assert.Empty(FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { "upper" }).Selected);
    }

    [Fact]
    public void OvalEdgeIsProtectedWithoutCountingEmptyBoundingBoxCorners()
    {
        var oval = Mark("oval", "B", "ellipse", "Revu:g");
        oval.Pts = [new(0, 0), new(110, 85)];
        var label = Mark("label", "B", "text", "Revu:g");
        var fill = Mark("fill", "A");
        fill.FillColor = 0xffff0000;
        fill.Pts = [new(2, 35), new(12, 45)];
        var corner = Mark("corner", "A", "line");
        corner.Pts = [new(0, 4), new(6, 0)];
        var text = Mark("title", "A", "text");
        text.Pts = [new(100, 30), new(133, 48)];
        var items = WithUnderlays(fill, corner, text, oval, label);
        Assert.Equal(new[] { "fill", "title" }, items.Single(i => i.Kind == "revu").Underlays.ToArray());
        Assert.Single(FlattenSelection.ByFilters(WithUnderlays(corner, oval, label), null, new HashSet<string> { "revu" }, null).Selected);
    }

    private static List<FlattenItem> WithUnderlays(params AnnotSpec[] marks)
    {
        var items = Items(marks);
        RevuLabelUnderlays.Protect(new Dictionary<int, List<AnnotSpec>> { [0] = marks.ToList() }, items, default);
        return items;
    }

    [Fact]
    public void NativeUnderlayRequiresMatchingPageSelectionAndUnchangedAppearance()
    {
        var label = Items(Mark("oval","B","ellipse","Revu:x"),Mark("label","B","text","Revu:x")).Single()
            with { Underlays = ["line"] };
        var path = AnnotationFlattenPlan.OriginalPath(new FlattenPath(0, 1, "line", "path:line", "A", "v1", "", default, 1));
        var items = new[] { label, path };
        var all = FlattenSelection.ByFilters(items, null, null, null);
        Assert.Equal(2, all.Selected.Length);
        Assert.True(all.TryResolve([path, label], out var ids));
        Assert.Equal(3, ids[0].Count);
        Assert.False(all.TryResolve([path with { Path = new FlattenPath(0, 1, "line", "path:line", "A", "v2", "", default, 1) }, label], out _));
        Assert.False(all.TryResolve([path, label with { Underlays = [] }], out _));
        var filtered = FlattenSelection.ByFilters(items, null, null, new HashSet<string> { "B" });
        Assert.Empty(filtered.Selected);
        Assert.Equal(FlattenProtection.Stacking, filtered.Decisions[0].Reason);
        Assert.Empty(FlattenSelection.ByMembers(items, 0, null, new HashSet<string> { "label" }).Selected);
        Assert.Single(FlattenSelection.ByFilters([label, path with { Page = 1 }], null, null, null).Selected);
        Assert.Single(FlattenSelection.ByFilters(items, null, new HashSet<string> { "path:line" }, null).Selected);
    }

    [Fact]
    public void OriginalShapePlacementRequiresMatchingBoxAndKnownOrientation()
    {
        var r = new PdfViewer.PdfiumNative.FS_RECTF { left = 10, bottom = 20, right = 60, top = 90 };
        float[] box = [10,20,60,90];
        Assert.True(FlattenPath.TryPlacement(box,[1,0,0,1,-10,-20],r,out var normal));
        Assert.Equal(0,normal.e);
        Assert.True(FlattenPath.TryPlacement(box,[-1,0,0,-1,60,90],r,out var rotated));
        Assert.Equal(70,rotated.e);
        Assert.Equal(110,rotated.f);
        Assert.False(FlattenPath.TryPlacement(box,[1,0,0,-1,0,0],r,out _));
        Assert.False(FlattenPath.TryPlacement([10,20,60,89],[1,0,0,1,0,0],r,out _));
        Assert.False(FlattenPath.TryPlacement(box,[1,0,0,1,float.NaN,0],r,out _));
        Assert.False(FlattenPath.TryPlacement(box,[0,1,-1,0,0,0],r,out _));
    }

    [Fact]
    public void APlainNativeDimensionCanCoverALabelButIsNotAFlattenCandidate()
    {
        var line = new ExternalPdfAnnotation(0, 3, PdfiumNative.FPDF_ANNOT_LINE, default, "", "", "A", 0)
            { Flags = 4, LineStyle = PdfMarkupLineStyle.Solid };
        Assert.True(FlattenPath.IsUnderlay(line));
        Assert.False(FlattenPath.Candidate(line));
        Assert.False(FlattenPath.IsUnderlay(line with { IsReply = true }));
        var label = Items(Mark("oval", "A", "ellipse", "Revu:x"), Mark("number", "A", "text", "Revu:x")).Single()
            with { Protection = FlattenProtection.Stacking };
        Assert.Equal(FlattenProtection.Stacking, label.Reason(null, null));
        Assert.Equal(FlattenProtection.Type, label.Reason(new HashSet<string> { "rect" }, null));
        Assert.Equal(FlattenProtection.Author, label.Reason(null, new HashSet<string> { "B" }));
    }

    [Fact]
    public void KeepLockedFillBelowTextWithoutTreatingCloudPaddingAsPaint()
    {
        var fill = new ExternalPdfAnnotation(0, 1, PdfiumNative.FPDF_ANNOT_POLYGON, default, "", "", "A", 0)
            { Flags = 132, FillColor = 0xff008800, LineStyle = PdfMarkupLineStyle.Solid };
        Assert.True(FlattenPath.IsUnderlay(fill));
        Assert.False(FlattenPath.IsUnderlay(fill with { LineStyle = PdfMarkupLineStyle.Cloudy }));
        Assert.False(FlattenPath.IsUnderlay(fill with { FillColor = null }));
        Assert.False(FlattenPath.IsUnderlay(fill with { IsReply = true }));
    }

    [Fact]
    public void OnlyBoundedVectorPathsAreAdmitted()
    {
        var r = new PdfViewer.PdfiumNative.FS_RECTF { left = 0, bottom = 0, right = 100, top = 100 };
        string head = "/BBGS gs 1 0 1 RG 2 w 1 0 1 rg ";
        string polygon = head + "5 10 m 80 10 l 70 80 l b";
        Assert.True(FlattenPath.ValidAppearance(polygon, false, r));
        Assert.False(FlattenPath.ValidAppearance(polygon + " /O Do", false, r));
        Assert.False(FlattenPath.ValidAppearance(polygon.Replace("80 10", "180 10"), false, r));
        Assert.False(FlattenPath.ValidAppearance(polygon.Replace("2 w", "0 w"), false, r));
        Assert.True(FlattenPath.ValidAppearance(head + "10 10 50 30 re B", false, r, true));
        Assert.False(FlattenPath.ValidAppearance(head + "10 10 50 93 re B", false, r, true));
        const string circle = " 5 5 m 5 6 6 7 7 7 c 8 7 9 6 9 5 c 9 4 8 3 7 3 c 6 3 5 4 5 5 c h s";
        string line = FlattenPath.Normalize("1 0 0 RG 2 w [4 3 2 3] 0 d 5 5 m 80 10 l S [] 0 d" + circle + circle);
        Assert.True(FlattenPath.ValidAppearance(line,true,r));
        Assert.False(FlattenPath.ValidAppearance(line.Replace("4 3 2 3","4 3 2"),true,r));
        Assert.False(FlattenPath.ValidAppearance(line.Replace("4 3 2 3","4 0 2 3"),true,r));
        Assert.False(FlattenPath.ValidAppearance(line + " 0 0 m",true,r));
    }
}
