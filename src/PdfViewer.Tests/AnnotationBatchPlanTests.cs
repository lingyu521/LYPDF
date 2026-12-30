// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationBatchPlanTests
{
	private static readonly AnnotationPageFrame Sheet = new(new OcrPageFrame(0, 0, 600, 800, 0, 0, 600, 800, 0));
	private static AnnotSpec Box(string id) => new() { Id = id, Created = new DateTime(2026, 1, 3), Author = "A",
		Note = "备注", IssueDescription = "问题", Pts = [new(300, 400), new(420, 475)] };

	private static List<AnnotSpec> Discussion()
	{
		var a = Box("a");
		var b = Box("b");
		b.Pts = [new(320, 401), new(435, 490)];
		a.GroupId = b.GroupId = "g";
		var reply = Box("c");
		reply.Type = "reply";
		reply.ParentId = "a";
		reply.Text = "复核";
		var nested = Box("d");
		nested.Type = "reply";
		nested.ParentId = "c";
		nested.Text = "复核完成";
		return [a, b, reply, nested];
	}

	private static AnnotationBatchDocument Document(int count, Dictionary<int,List<AnnotSpec>> pages,
		Dictionary<int, AnnotationPageFrame>? frames = null, Dictionary<int,IReadOnlyList<ExternalPdfAnnotation>>? external = null) =>
		new(count, pages, frames ?? Enumerable.Range(0, count).ToDictionary(p => p, _ => Sheet), external ?? []);

	private static AnnotationBatchPlan Review(List<AnnotSpec> source, List<AnnotSpec> existing,
		bool apply = false, bool skip = true) => AnnotationBatchPlan.Review([new(0, 1)],
			Document(2, new() { [0] = source }), Document(2, new() { [1] = existing }),
			new(skip, apply ? source.Select(a => a.Id).ToHashSet() : null));

	[Fact]
	public void PhysicalPagesFilterAndExcludeAfterResolvingTheWholeTree()
	{
		var scope = PdfExtractionSelection.Parse("2-6,3,4", 70);
		Assert.Equal([2], AnnotationBatchPlan.Filter(scope, 70, 1, "5", 0));
		Assert.Equal([1, 5], AnnotationBatchPlan.Filter(scope, 70, 2, "4", 0));
		Assert.Empty(AnnotationBatchPlan.Filter(scope, 70, 1, "3", 4));
		var tree = PdfExtractionSelection.Bookmarks([
			new OutlineItem { Page = 0, Title = "甲", Children = [new() { Page = 2, Title = "同名" }] },
			new OutlineItem { Page = 5, Title = "同名" }], 9);
		Assert.Equal([2, 4], AnnotationBatchPlan.Filter(PdfExtractionSelection.FromBookmarks([tree[0],tree[1]], true),
			9, 1, "", 0));
		Assert.Equal([2], AnnotationBatchPlan.Filter(PdfExtractionSelection.FromBookmarks([tree[1],tree[2]], false),
			9, 0, "6"));
		var labels = PdfExtractionSelection.MatchLabels(["A", "B", "A"], "A").Single();
		Assert.Equal([2], AnnotationBatchPlan.Filter(new(labels.Pages, 0), 3, 0, "1"));
		Assert.Throws<FormatException>(() => AnnotationBatchPlan.Filter(scope, 70, 0, "71"));
		Assert.Throws<ArgumentOutOfRangeException>(() => AnnotationBatchPlan.Filter(new([-1], 0), 70, 0, ""));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ExactGroupsWithIndependentIdsCanBeSkippedOrCopiedAgain(bool apply)
	{
		var source = Discussion();
		var previous = Review(source, [], apply).Prepare().Single().CreateItems();
		Assert.Equal(previous[0].Id, previous[2].ParentId);
		Assert.Equal(previous[2].Id, previous[3].ParentId);
		Assert.NotEqual(source[0].GroupId, previous[0].GroupId);
		if (apply) previous[0].Created = previous[0].Created.AddDays(-1);
		var match = Review(source, previous, apply);
		Assert.False(match.CanCommit);
		var row = Assert.Single(match.Rows);
		Assert.Equal((1, 1, 1, 0, 0), (row.Existing, row.Duplicates, row.SkippedDuplicates, row.Count, row.Different));
		Assert.Throws<InvalidOperationException>(() => match.Prepare());
		var keep = Review(source, previous, apply, false);
		Assert.True(keep.CanCommit);
		Assert.Equal((1, 0, 1, 2), (keep.Rows[0].Duplicates, keep.Rows[0].SkippedDuplicates, keep.Rows[0].Count, keep.Rows[0].Replies));
		Assert.False(keep.Prepare()[0].Ids.Overlaps(previous.Select(x => x.Id)));
	}

	[Theory]
	[InlineData("reply")]
	[InlineData("parent")]
	[InlineData("missing")]
	[InlineData("issue")]
	[InlineData("text")]
	[InlineData("author")]
	[InlineData("note")]
	[InlineData("lock")]
	[InlineData("asset")]
	[InlineData("date")]
	public void SimilarPlacementIsNeverEnoughToSkip(string change)
	{
		var source = Discussion();
		var existing = Review(source, []).Prepare()[0].CreateItems();
		switch (change)
		{
			case "reply": existing[3].Text = "新回复"; break;
			case "parent": existing[2].ParentId = existing[1].Id; break;
			case "missing": existing.RemoveAt(3); break;
			case "issue": existing[0].IssueDescription = ""; break;
			case "text": existing[1].Text = "另一条"; break;
			case "author": existing[2].Author = "B"; break;
			case "note": existing[0].Note += "1"; break;
			case "lock": existing[1].Locked = true; break;
			case "asset": existing[0].VectorPdf = [1, 2, 3]; break;
			case "date": existing[2].Created = existing[2].Created.AddMinutes(1); break;
		}
		var candidate = Review(source, existing);
		Assert.True(candidate.CanCommit);
		var row = candidate.Rows.Single();
		Assert.Equal((0, 0, 1, 1, 2), (row.Duplicates, row.SkippedDuplicates, row.Different, row.Count, row.Replies));
		Assert.Equal(4, candidate.Prepare()[0].CreateItems().Count);
	}

	[Fact]
	public void TwoIdenticalSourcesAndOneDestinationOnlySkipOne()
	{
		var plan = Review([Box("a"), Box("b")], [Box("old")]);
		Assert.Equal((1, 1, 1), (plan.Rows[0].Count, plan.Rows[0].Duplicates, plan.Rows[0].SkippedDuplicates));
		Assert.Single(plan.Prepare()[0].CreateItems());
	}

	[Fact]
	public void PartialDuplicateKeepsMediaOrderHistoryAndEntireDiscussion()
	{
		var source = Discussion();
		source[1].VectorPdf = [8, 9, 10];
		var duplicate = Box("dupe");
		duplicate.VectorPdf = [4];
		source.Insert(1, duplicate);
		var existing = Review([duplicate], []).Prepare()[0].CreateItems();
		var old = existing.Single();
		var plan = Review(source, existing);
		Assert.Equal((1, 1), (plan.Rows[0].SkippedDuplicates, plan.Rows[0].Count));
		source[2].VectorPdf![0] = 90;
		var pages = new Dictionary<int,List<AnnotSpec>> { [1] = existing };
		var insertion = new AnnotationPageInsertion(pages, plan.Prepare());
		insertion.Insert(pages, 2);
		Assert.Same(old, pages[1][0]);
		Assert.Equal(5, existing.Count);
		Assert.Equal(8, existing[2].VectorPdf![0]);
		Assert.Null(existing[1].VectorPdf);
		Assert.Equal(existing[1].Id, existing[3].ParentId);
		Assert.Equal(existing[3].Id, existing[4].ParentId);
		string[] ids = existing.Select(x => x.Id).ToArray();
		existing[2].VectorPdf![0] = 99;
		insertion.Remove(pages);
		Assert.Same(old, Assert.Single(existing));
		insertion.Insert(pages, 2);
		Assert.Equal(ids, existing.Select(x => x.Id));
		Assert.Equal(8, existing[2].VectorPdf![0]);
	}

	[Fact]
	public void ActualDisplayFootprintHandlesCropRotationAndUserUnitAndBlocksTheEntireUnsafeCommit()
	{
		var source = Document(1, new() { [0] = [Box("a")] });
		var rotated = new AnnotationPageFrame(new OcrPageFrame(-20, -20, 500, 400, 10, 20, 400, 300, 1), 2);
		var small = new AnnotationPageFrame(new OcrPageFrame(0,0,100,100,0,0,100,100,0));
		var target = Document(3, new(), new() { [0] = Sheet, [1] = rotated, [2] = small });
		var plan = AnnotationBatchPlan.Review([new(0, 0), new(0, 1)], source, target, new());
		Assert.True(plan.Rows[1].Resized && plan.Rows[1].Rotated);
		var copy = plan.Prepare()[1].CreateItems();
		Assert.Equal(rotated.Frame.ToDisplay(AnnotationClipboard.Bounds(copy)), plan.Rows[1].DisplayBounds);
		var overflow = AnnotationBatchPlan.Review([new(0, 0), new(0, 2)], source, target, new());
		Assert.True(overflow.Rows[1].Outside);
		Assert.False(overflow.CanCommit);
		Assert.Throws<InvalidOperationException>(() => overflow.Prepare());
		Assert.Empty(target.Pages);
		Assert.Throws<InvalidDataException>(() => AnnotationBatchPlan.Review([new(0, 0), new(0, 0)], source, target, new()));
		Assert.Throws<InvalidDataException>(() => AnnotationBatchPlan.Review([new(0, 0), new(0, 3)], source, target, new()));
	}

	[Fact]
	public void RotatedTextUsesAllFourCornersAndTheVisibleLeader()
	{
		var text = Box("text");
		text.Type = "text";
		text.Text = "净高";
		text.Rotation = 45;
		text.TextBoxWidth = 100;
		text.TextBoxHeight = 60;
		text.Pts = [new(3, 150), AnnotationPlacement.Rotate(new(103,210), new(3,150), 45)];
		Assert.All(text.Pts, p => Assert.True(p.X > 0));
		var plan = Review([text], []);
		Assert.True(plan.Rows[0].Outside);
		Assert.True(plan.Rows[0].Placements.Single().X < 0);
		text.Rotation = 0;
		text.Callout = AnnotationCallout.Arrow;
		text.Pts = [new(100, 150), new(200,210), new(75,180), new(-20,180)];
		Assert.True(Review([text], []).Rows[0].Outside);
	}

	[Fact]
	public void LargeGroupIsNotChargedTheCrossDocumentMemberLimitWhenApplying()
	{
		var group = Enumerable.Range(1, 150).Select(i => Box(i.ToString())).ToList();
		foreach (var item in group) item.GroupId = "g";
		MigrationPair[] pairs = [.. Enumerable.Range(1, 69).Select(i => new MigrationPair(0, i))];
		var source = Document(70, new() { [0] = group });
		var target = Document(70, []);
		var plan = AnnotationBatchPlan.Review(pairs, source, target, new(Selection: new HashSet<string> { "1" }));
		Assert.Equal(69, plan.PageCount);
		Assert.Equal(10350, plan.Rows.Sum(row => row.Placements.Count));
		Assert.Equal("Copies", Assert.Throws<AnnotationPageApplyLimitException>(() =>
			AnnotationBatchPlan.Review(pairs, source, target, new())).Reason);
	}

	[Fact]
	public void SelectedMemberIncludesItsGroupAndNestedRepliesAndNativeThreadsRemainUntouched()
	{
		var source = Document(2, new() { [0] = Discussion() });
		var native = new ExternalPdfAnnotation(1, 2, 5, new(0,0,20,20), "external", "", "", 0);
		var dest = Document(2, new(), external: new() { [1] = [native] });
		var options = new AnnotationBatchOptions(Selection: new HashSet<string> { "b" });
		var plan = AnnotationBatchPlan.Review([new(0, 1)], source, dest, options);
		Assert.Equal(4, plan.Prepare()[0].Ids.Count);
		Assert.Equal(1, plan.Rows[0].Existing);
		source.Pages[0][0].Locked = true;
		source = source with { External = new Dictionary<int,IReadOnlyList<ExternalPdfAnnotation>>
			{ [0] = [native with { Page = 0, ParentMarkupId = "a", IsReply = true }] } };
		Assert.False(AnnotationBatchPlan.Review([new(0, 1)], source, dest, new()).CanCommit);
		Assert.Throws<InvalidDataException>(() => AnnotationBatchPlan.Review([new(0, 1)], source, dest, options));
	}

	private sealed class CancelAfterBatch(CancellationTokenSource stop) : IProgress<int>
	{
		public void Report(int progress) { if (progress >= 16) stop.Cancel(); }
	}

	[Fact]
	public void CancelDuringReviewOrPreparationPublishesNothingAndRetainsThe69TargetBudget()
	{
		var group = Discussion();
		group[0].Type = "snapshot";
		group[0].RasterW = group[0].RasterH = 512;
		group[0].RasterBgra = new byte[512 * 512 * 4];
		MigrationPair[] pairs = [.. Enumerable.Range(1, 69).Select(i => new MigrationPair(0, i))];
		var source = Document(70, new() { [0] = group });
		var target = Document(70, []);
		var options = new AnnotationBatchOptions(Selection: new HashSet<string> { "a" });
		using var first = new CancellationTokenSource();
		Assert.Throws<OperationCanceledException>(() => AnnotationBatchPlan.Review(pairs, source, target, options,
			first.Token, new CancelAfterBatch(first)));
		var plan = AnnotationBatchPlan.Review(pairs, source, target, options);
		Assert.Equal(69, plan.PageCount);
		using var next = new CancellationTokenSource();
		Assert.Throws<OperationCanceledException>(() => plan.Prepare(next.Token, new CancelAfterBatch(next)));
		Assert.Empty(target.Pages);
		Assert.Equal(4, group.Count);
		group[0].VectorPdf = new byte[5 * 1024 * 1024];
		Assert.Throws<AnnotationPageApplyLimitException>(() => AnnotationBatchPlan.Review(pairs, source, target, options));
		Assert.Empty(target.Pages);
	}
}
