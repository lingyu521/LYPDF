// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationIssueTests
{
	private static readonly DateTime Created = new(2026, 4, 1, 9, 11, 12);
	private static readonly AnnotationPageFrame Sheet = new(new OcrPageFrame(0, 0, 600, 800, 0, 0, 600, 800, 0));

	internal static AnnotationIssueReview Entry(AnnotationIssueStatus status, string note = "已核查图纸") =>
		new(status, "建筑", "责任甲", "", "复审乙", new DateTimeOffset(2026, 4, 2, 7, 22, 0, TimeSpan.FromHours(8)), note);

	internal static List<AnnotSpec> Items(bool mark = true)
	{
		var group = new List<AnnotSpec>
		{
			new() { Id = "a", GroupId = "doors", Pts = [new(30, 40), new(120, 80)], Author = "设计甲", Created = Created,
				IssueDescription = "核对净宽", Note = "内部备注" },
			new() { Id = "b", GroupId = "doors", Pts = [new(50, 52), new(94, 72)], Author = "设计乙", Created = Created },
			new() { Id = "r", Type = "reply", Text = "请标明范围", ParentId = "a", Pts = [new(30,40)], Author = "审核丙", Created = Created.AddMinutes(1) },
			new() { Id = "r2", Type = "reply", Text = "已补充", ParentId = "r", Pts = [new(30,40)], Author = "设计乙", Created = Created.AddMinutes(2) },
			new() { Id = "other", Pts = [new(220, 120), new(310, 200)], Author = "设计甲", Created = Created, IssueDescription = "仅有描述" }
		};
		if (mark) group[0].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Pending));
		return group;
	}

	private static AnnotationIssueRow Resolve(List<AnnotSpec> page, int index = 0) =>
		AnnotationIssueRegister.Resolve(0, page, "A-101", page[index])!;

	[Fact]
	public void OnlyExplicitRootsEnterTheRegisterAndChangesRebindToTheSamePage()
	{
		var page = Items(false);
		var pages = new Dictionary<int,List<AnnotSpec>> { [0] = page, [1] = Items(false) };
		Assert.Empty(AnnotationIssueRegister.Read(pages, _ => ""));
		Assert.DoesNotContain("TrackingIssue", AnnotationClipboard.Encode(page));
		var initial = AnnotationSaveState.Capture(pages);
		var change = new AnnotationIssueChange(Resolve(page, 1), Entry(AnnotationIssueStatus.Pending));
		change.Apply(pages, false);
		Assert.False(initial.Matches(pages));
		var row = Assert.Single(AnnotationIssueRegister.Read(pages, _ => "A-101"));
		Assert.Equal("a", row.Anchor);
		Assert.Equal("核对净宽", row.Description);
		Assert.Equal("内部备注", row.Original.Note);
		Assert.Equal("设计甲", row.Original.Author);
		Assert.Equal(Created, row.Original.Created);
		Assert.Equal(["r", "r2"], row.Replies.Select(r => r.Id));
		Assert.Equal("r", row.Replies[1].ParentId);
		Assert.Equal(row.Issue!.Id, Resolve(page, 3).Issue!.Id);
		Assert.Null(pages[1][0].TrackingIssue);
		var recovered = AnnotationSaveState.Empty.SerializeRecovery(pages);
		var rebound = AnnotationSaveState.DeserializeRecovery(recovered.Json, recovered.Schema, pages);
		change.Apply(rebound, true);
		Assert.True(initial.Matches(rebound));
		change.Apply(rebound, false);
		Assert.Equal(row.Issue.Id, rebound[0][0].TrackingIssue!.Id);
		Assert.Throws<InvalidOperationException>(() => change.Apply(rebound, false));
	}

	[Fact]
	public void EveryStateKeepsOneLogicalIdAndAnImmutableReviewTrail()
	{
		var page = Items(false);
		var pages = new Dictionary<int,List<AnnotSpec>> { [0] = page };
		var edits = new List<AnnotationIssueChange>();
		Guid? id = null;
		foreach (var status in Enum.GetValues<AnnotationIssueStatus>())
		{
			var change = new AnnotationIssueChange(Resolve(page), Entry(status));
			change.Apply(pages, false);
			edits.Add(change);
			var row = Resolve(page);
			id ??= row.Issue!.Id;
			Assert.Equal(id, row.Issue!.Id);
			Assert.Equal(edits.Count, row.Issue.History.Length);
			Assert.Equal(status, row.Issue.Current.Status);
			Assert.Equal(status != AnnotationIssueStatus.Resolved, row.Unresolved);
			Assert.Equal(row.Unresolved, new AnnotationIssueFilter(UnresolvedOnly: true).Matches(row));
		}
		var history = page[0].TrackingIssue!.History;
		foreach (var change in edits.AsEnumerable().Reverse()) change.Apply(pages, true);
		Assert.Empty(AnnotationIssueRegister.Read(pages, _ => ""));
		foreach (var change in edits) change.Apply(pages, false);
		Assert.Equal(history, page[0].TrackingIssue!.History);
		Assert.Equal("已补充", page[3].Text);
		Assert.Equal("核对净宽", page[0].IssueDescription);
	}

	[Fact]
	public void DisciplinePersonDrawingStatusAndPageRemainIndependent()
	{
		var page = Items();
		var row = Resolve(page);
		Assert.True(new AnnotationIssueFilter("建", "责任甲", AnnotationIssueStatus.Pending, "a-1").Matches(row));
		Assert.True(new AnnotationIssueFilter(Person: "审核丙").Matches(row));
		Assert.True(new AnnotationIssueFilter(Person: "复审乙").Matches(row));
		Assert.True(new AnnotationIssueFilter(Person: "设计甲").Matches(row));
		Assert.False(new AnnotationIssueFilter(Person: "设计丁").Matches(row));
		Assert.False(new AnnotationIssueFilter(Discipline: "暖通").Matches(row));
		Assert.False(new AnnotationIssueFilter(Status: AnnotationIssueStatus.Resolved).Matches(row));
		Assert.False(new AnnotationIssueFilter(DrawingNumber: "B-1").Matches(row));
		page[0].TrackingIssue = AnnotationIssue.Record(row.Issue, Entry(AnnotationIssueStatus.Corrected) with { DrawingNumber = "D-88" });
		Assert.Equal("D-88", Resolve(page).DrawingNumber);
		Assert.True(new AnnotationIssueFilter(DrawingNumber: "A-101").Matches(Resolve(page)));
	}

	[Fact]
	public void LockedAmbiguousOrStaleSelectionsCannotChangeOtherOpinions()
	{
		var page = Items();
		var pages = new Dictionary<int,List<AnnotSpec>> { [0] = page };
		var change = new AnnotationIssueChange(Resolve(page), Entry(AnnotationIssueStatus.Corrected));
		page[1].Locked = true;
		Assert.False(Resolve(page).Editable);
		Assert.Throws<InvalidOperationException>(() => change.Apply(pages, false));
		page[1].Locked = false;
		page[0].TrackingIssue = AnnotationIssue.Record(page[0].TrackingIssue, Entry(AnnotationIssueStatus.Resolved));
		Assert.Throws<InvalidOperationException>(() => change.Apply(pages, false));
		Assert.Null(AnnotationIssueRegister.Resolve(0, page, "", Items()[0]));
		page[1].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Pending));
		Assert.Equal(2, AnnotationIssueRegister.Read(pages, _ => "").Length);
		page[1].Id = "a";
		Assert.Null(AnnotationIssueRegister.Resolve(0, page, "", page[0]));
	}

	[Fact]
	public void GroupingExistingIssuesDoesNotMixTheirFilteredDiscussions()
	{
		var page = Items();
		page[1].IssueDescription = "独立意见";
		page[1].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Resolved));
		page.Add(new() { Id = "separate", Type = "reply", ParentId = "b", Text = "另一组回复", Pts = [new(50,52)] });
		var register = AnnotationIssueRegister.Read(new Dictionary<int,List<AnnotSpec>> { [0] = page }, _ => "A-1");
		var open = Assert.Single(register, r => r.Unresolved);
		Assert.Equal("核对净宽", open.Description);
		Assert.Equal(["r","r2"], open.Replies.Select(m => m.Id));
		var solved = Assert.Single(register, r => !r.Unresolved);
		Assert.Equal("独立意见", solved.Description);
		Assert.Equal("另一组回复", Assert.Single(solved.Replies).Text);
		Assert.Equal(solved.Anchor, Resolve(page, 5).Anchor);
	}

	[Fact]
	public void InvalidAndOversizedUpdatesLeaveTheOldHistoryIntact()
	{
		var row = Resolve(Items());
		Assert.Throws<InvalidDataException>(() => AnnotationIssue.Record(row.Issue, Entry((AnnotationIssueStatus)88)));
		Assert.Throws<InvalidDataException>(() => AnnotationIssue.Record(row.Issue, Entry(AnnotationIssueStatus.Resolved, new string('x', 2049))));
		var current = row.Issue!;
		while (current.History.Length < AnnotationIssue.MaximumReviews)
			current = AnnotationIssue.Record(current, Entry(AnnotationIssueStatus.Corrected));
		Assert.Throws<InvalidDataException>(() => AnnotationIssue.Record(current, Entry(AnnotationIssueStatus.Resolved)));
		Assert.Single(row.Issue!.History);
	}

	private static AnnotationBatchPlan Plan(List<AnnotSpec> marks, List<AnnotSpec> existing, bool apply = false)
	{
		var frames = new Dictionary<int,AnnotationPageFrame> { [0] = Sheet, [1] = Sheet };
		AnnotationBatchDocument Doc(int page, List<AnnotSpec> items) => new(2, new Dictionary<int,List<AnnotSpec>> { [page] = items },
			frames, new Dictionary<int,IReadOnlyList<ExternalPdfAnnotation>>());
		return AnnotationBatchPlan.Review([new(0, 1)], Doc(0, marks), Doc(1, existing),
			new(Selection: apply ? new HashSet<string> { "a" } : null, Kind: "group"));
	}

	[Fact]
	public void MigrationPreservesIssueIdentityAndRepliesWhileCopyCreatesAnIndependentIdentity()
	{
		var source = Items();
		var issue = source[0].TrackingIssue!;
		foreach (bool apply in new[] { false, true })
		{
			var pages = new Dictionary<int, List<AnnotSpec>>();
			var insert = new AnnotationPageInsertion(pages, Plan(source, [], apply).Prepare());
			insert.Insert(pages, 2);
			var copied = pages[1];
			Assert.Equal(4, copied.Count);
			Assert.NotEqual("a", copied[0].Id);
			Assert.NotEqual("doors", copied[0].GroupId);
			Assert.Equal(copied[0].Id, copied[2].ParentId);
			Assert.Equal(copied[2].Id, copied[3].ParentId);
			var tracked = copied[0].TrackingIssue!;
			Assert.Equal(!apply, tracked.Id == issue.Id);
			Assert.Equal(apply ? issue.Id : (Guid?)null, tracked.CopyOriginId);
			Assert.Equal(issue.Current, tracked.Current);
			Assert.Equal(1, Plan(source, copied, apply).Rows.Single().SkippedDuplicates);
			insert.Remove(pages);
			Assert.Empty(pages);
			insert.Insert(pages, 2);
			Assert.Equal(tracked.Id, pages[1][0].TrackingIssue!.Id);
		}
		var paste = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(source), 4, 6, Created.AddMinutes(1));
		Assert.NotEqual(issue.Id, paste[0].TrackingIssue!.Id);
		Assert.Equal(issue.Id, paste[0].TrackingIssue!.CopyOriginId);
	}

	[Theory]
	[InlineData("status")]
	[InlineData("geometry")]
	[InlineData("reply")]
	[InlineData("different-issue")]
	public void DifferentOpinionsAreNotSilentlyOverwrittenOrTreatedAsDuplicates(string field)
	{
		var source = Items();
		var target = Plan(source, []).Prepare()[0].CreateItems();
		switch (field)
		{
			case "status": target[0].TrackingIssue = AnnotationIssue.Record(target[0].TrackingIssue, Entry(AnnotationIssueStatus.Resolved)); break;
			case "geometry": target[1].Pts[0] = new(101,90); break;
			case "reply": target[2].Text = "需再调整"; break;
			case "different-issue": target[0].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Pending)); break;
		}
		string before = AnnotationClipboard.Encode(target);
		if (field == "different-issue")
		{
			var plan = Plan(source, target);
			Assert.Equal((1, 0, 1), (plan.Rows[0].Count, plan.Rows[0].SkippedDuplicates, plan.Rows[0].Different));
		}
		else
		{
			var conflict = Assert.Throws<AnnotationIssueConflictException>(() => Plan(source, target));
			Assert.Equal(1, conflict.Page);
			Assert.Equal(source[0].TrackingIssue!.Id, conflict.IssueId);
		}
		Assert.Equal(before, AnnotationClipboard.Encode(target));
	}

	[Fact]
	public void ProjectedCoordinatesDetermineExactMigrationEquality()
	{
		var source = Items();
		var target = Plan(source, []).Prepare()[0].CreateItems();
		foreach (var mark in target) mark.Pts = mark.Pts.Select(p => p.Offset(12, -8)).ToList();
		var projected = AnnotationClipboard.Decode(AnnotationClipboard.Encode(target)).Items;
		var doc = new AnnotationBatchDocument(2, new Dictionary<int, List<AnnotSpec>> { [1] = target },
			new Dictionary<int,AnnotationPageFrame>(), new Dictionary<int,IReadOnlyList<ExternalPdfAnnotation>>());
		var comparison = new AnnotationBatchComparison(doc, 1, false, default);
		Assert.True(comparison.Duplicate(projected.ToArray(), source.Take(4).ToArray(), false));
		Assert.Equal(1, comparison.Duplicates);
	}

#if LYPDF_ISSUE_NATIVE
	[Fact]
	public void FrozenRuntimeRoundTripsTrackedGroupAndDiscussionThroughTwoSavesAndMigration()
	{
		using var gate = PdfiumGate.Enter();
		PdfiumNative.FPDF_InitLibrary();
		try
		{
			var source = Items();
			var issue = source[0].TrackingIssue!;
			using var blank = new PdfDocument(Blank());
			var pages = new Dictionary<int,List<AnnotSpec>> { [0] = source };
			AnnotationSaveState.Empty.Apply(blank, AnnotationSaveState.Capture(pages), pages);
			using var first = new PdfDocument(blank.SerializeSnapshot("save"));
			var reopened = AnnotPdfReader.Read(first);
			var baseline = AnnotationSaveState.Capture(reopened);
			var original = Resolve(reopened[0]);
			Assert.Equal(issue.Id, original.Issue!.Id);
			Assert.Equal("核对净宽", original.Description);
			Assert.Equal("内部备注", original.Original.Note);
			Assert.Equal(2, original.Replies.Length);
			var change = new AnnotationIssueChange(original, Entry(AnnotationIssueStatus.AwaitingReview));
			change.Apply(reopened, false);
			Assert.Equal(1, baseline.Apply(first, AnnotationSaveState.Capture(reopened), reopened).Modified);
			using var second = new PdfDocument(first.SerializeSnapshot("save"));
			var edited = AnnotPdfReader.Read(second)[0];
			var copies = Plan(edited, []).Prepare()[0].CreateItems();
			using var dest = new PdfDocument(Blank());
			var migrated = new Dictionary<int,List<AnnotSpec>> { [1] = copies };
			AnnotationSaveState.Empty.Apply(dest, AnnotationSaveState.Capture(migrated), migrated);
			using var last = new PdfDocument(dest.SerializeSnapshot("save"));
			var received = AnnotPdfReader.Read(last)[1];
			var row = Resolve(received);
			Assert.Equal(issue.Id, row.Issue!.Id);
			Assert.Equal(AnnotationIssueStatus.AwaitingReview, row.Issue.Current.Status);
			Assert.Equal(2, row.Issue.History.Length);
			Assert.Equal("设计甲", row.Original.Author);
			Assert.Equal(Created, row.Original.Created);
			Assert.Equal(row.Original.Id, row.Replies[0].ParentId);
			Assert.Equal(row.Replies[0].Id, row.Replies[1].ParentId);
			Assert.Equal("已补充", row.Replies[1].Text);
			Assert.Equal(1, Plan(edited, received).Rows.Single().SkippedDuplicates);
		}
		finally { PdfiumNative.FPDF_DestroyLibrary(); }

		static byte[] Blank()
		{
			nint document = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int page = 0; page < 2; page++)
					PdfiumNative.FPDF_ClosePage(PdfiumNative.FPDFPage_New(document, page, 600, 800));
				using var bytes = new MemoryStream();
				Assert.True(PdfiumSave.SaveTo(document, bytes).ok);
				return bytes.ToArray();
			}
			finally { PdfiumNative.FPDF_CloseDocument(document); }
		}
	}
#endif
}
