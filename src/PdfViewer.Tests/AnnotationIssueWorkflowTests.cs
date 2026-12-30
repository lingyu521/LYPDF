// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using Xunit;
using static PdfViewer.Tests.AnnotationIssueTests;

namespace PdfViewer.Tests;

public sealed class AnnotationIssueWorkflowTests
{
	private static Dictionary<int, List<AnnotSpec>> Pages() => new() { [0] = Items(), [1] = Items(), [2] = Items() };
	private static AnnotationIssueRow[] Read(Dictionary<int, List<AnnotSpec>> pages) =>
		AnnotationIssueRegister.Read(pages, p => $"A-{p + 101}");
	private static readonly AnnotationIssueUpdate Resolve = new(AnnotationIssueStatus.Resolved, null, "新负责人",
		"复审工程师", new DateTimeOffset(2026, 6, 17, 12, 40, 0, TimeSpan.Zero), "逐页复核通过");

	[Fact]
	public void FilterAndStepUseCurrentOrderAndSkipResolvedAndSelf()
	{
		var pages = Pages();
		pages[1][0].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Resolved));
		var rows = Read(pages).Reverse().ToArray();
		Assert.Equal(3, rows.Count(new AnnotationIssueFilter(Assignee: "甲", Keyword: "已补充").Matches));
		Assert.DoesNotContain(rows, new AnnotationIssueFilter(Assignee: "审核丙").Matches);
		Assert.Equal(0, Assert.Single(rows, new AnnotationIssueFilter("建", "审核丙", null, "101", true, "责任甲", "净宽").Matches).Page);
		var first = AnnotationIssueKey.Of(rows[0]);
		var last = AnnotationIssueKey.Of(rows[2]);
		Assert.Equal(first, AnnotationIssueKey.Next(rows, null, 1));
		Assert.Equal(last, AnnotationIssueKey.Next(rows, null, -1));
		Assert.Equal(last, AnnotationIssueKey.Next(rows, first, 1));
		Assert.Equal(first, AnnotationIssueKey.Next(rows, last, 1));
		Assert.Null(AnnotationIssueKey.Next(rows[..2], first, -1));
		Assert.Null(AnnotationIssueKey.Next([], null, 1));
	}

	[Fact]
	public void OnlyCheckedRowsChangeAndWholeBatchReplaysAsOneCommand()
	{
		var pages = Pages();
		var before = AnnotationSaveState.Capture(pages);
		var rows = Read(pages);
		var batch = new AnnotationIssueBatch([rows[2], rows[0]], Resolve);
		var undo = new UndoRedoManager();
		batch.Apply(pages, false);
		undo.Push(new LambdaCommand("batch", _ => batch.Apply(pages, false), _ => batch.Apply(pages, true)));
		var changed = Read(pages);
		Assert.Equal(2, batch.Count);
		Assert.Same(rows[1].Issue, changed[1].Issue);
		Assert.Equal([false, true, false], changed.Select(r => r.Unresolved));
		Assert.Equal("新负责人", changed[2].Issue!.Current.Assignee);
		Assert.Equal("建筑", changed[2].Issue!.Current.Discipline);
		Assert.Equal("核对净宽", changed[2].Description);
		Assert.Equal("已补充", changed[2].Replies[1].Text);
		var recovery = AnnotationSaveState.Empty.SerializeRecovery(pages);
		pages = AnnotationSaveState.DeserializeRecovery(recovery.Json, recovery.Schema, pages);
		undo.Undo();
		Assert.True(before.Matches(pages));
		Assert.False(undo.CanUndo);
		undo.Redo();
		Assert.Equal(changed[0].Issue!.History, Read(pages)[0].Issue!.History);
		Assert.False(undo.CanRedo);
	}

	[Theory]
	[InlineData("member")]
	[InlineData("reply")]
	[InlineData("stale")]
	[InlineData("deleted")]
	[InlineData("duplicate")]
	public void LateConflictDoesNotPartiallyApplyOrUndo(string cause)
	{
		foreach (var reversing in new[] { false, true })
		{
			var pages = Pages();
			var batch = new AnnotationIssueBatch(Read(pages), Resolve);
			if (reversing) batch.Apply(pages, false);
			var before = pages[0][0].TrackingIssue;
			switch (cause)
			{
				case "member": pages[2][1].Locked = true; break;
				case "reply": pages[2][3].Locked = true; break;
				case "stale": pages[2][0].TrackingIssue = AnnotationIssue.Record(null, Entry(AnnotationIssueStatus.Pending)); break;
				case "deleted": pages.Remove(2); break;
				case "duplicate": pages[2].Add(Items()[0]); break;
			}
			Assert.Throws<InvalidOperationException>(() => batch.Apply(pages, reversing));
			Assert.Same(before, pages[0][0].TrackingIssue);
		}
	}

	[Fact]
	public void BatchRejectsEmptyResolutionDuplicateAndUneditableSelection()
	{
		var pages = Pages();
		var rows = Read(pages);
		Assert.Throws<InvalidDataException>(() => new AnnotationIssueBatch(rows, Resolve with { Note = " " }));
		Assert.Throws<InvalidOperationException>(() => new AnnotationIssueBatch([rows[0], rows[0]], Resolve));
		pages[2][0].Locked = true;
		Assert.Throws<InvalidOperationException>(() => new AnnotationIssueBatch(Read(pages), Resolve));
		Assert.Equal(0, new AnnotationIssueBatch(rows, Resolve with { Status = null, Note = "", Assignee = null }).Count);
		Assert.Single(rows[0].Issue!.History);
	}

	[Fact]
	public void ReplyIsAChildAndNeverChangesTheReview()
	{
		var pages = Pages();
		var original = Read(pages)[1];
		var reply = new AnnotationIssueReply(original, pages[1][0], "现场回复", "校审甲", DateTime.Now);
		reply.Apply(pages, false);
		var after = Read(pages);
		Assert.Equal([2, 3, 2], after.Select(row => row.Replies.Length));
		Assert.Same(original.Issue, after[1].Issue);
		Assert.Equal(original.Anchor, after[1].Replies[^1].ParentId);
		reply.Apply(pages, true);
		Assert.Equal(2, Read(pages)[1].Replies.Length);
		reply.Apply(pages, false);
		Assert.Equal(after[1].Replies[^1], Read(pages)[1].Replies[^1]);
		Assert.Throws<InvalidOperationException>(() => reply.Apply(pages, false));
	}

#if LYPDF_ISSUE_NATIVE
	[Fact]
	public void BatchAndReplySurvivePdfSaveReopenUndoAndSecondSave()
	{
		using var gate = PdfiumGate.Enter();
		PdfiumNative.FPDF_InitLibrary();
		try
		{
			var pages = Pages();
			var source = Read(pages);
			var batch = new AnnotationIssueBatch(source, Resolve);
			batch.Apply(pages, false);
			new AnnotationIssueReply(Read(pages)[1], pages[1][0], "已核实", "工程师", DateTime.Now).Apply(pages, false);
			using var blank = new PdfDocument(Blank());
			AnnotationSaveState.Empty.Apply(blank, AnnotationSaveState.Capture(pages), pages);
			using var first = new PdfDocument(blank.SerializeSnapshot("save"));
			var reopened = AnnotPdfReader.Read(first);
			var after = Read(reopened);
			Assert.Equal(source.Select(r => r.Issue!.Id), after.Select(r => r.Issue!.Id));
			Assert.All(after, r => Assert.False(r.Unresolved));
			Assert.Equal("已核实", after[1].Replies[^1].Text);
			var baseline = AnnotationSaveState.Capture(reopened);
			batch.Apply(reopened, true);
			baseline.Apply(first, AnnotationSaveState.Capture(reopened), reopened);
			using var second = new PdfDocument(first.SerializeSnapshot("save"));
			var reverted = Read(AnnotPdfReader.Read(second));
			Assert.All(reverted, r => Assert.True(r.Unresolved));
			Assert.Equal(expected: source[0].Original.Author, actual: reverted[0].Original.Author);
			Assert.Equal([2, 3, 2], reverted.Select(r => r.Replies.Length));
		}
		finally { PdfiumNative.FPDF_DestroyLibrary(); }

		static byte[] Blank()
		{
			nint document = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int page = 0; page < 3; page++)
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
