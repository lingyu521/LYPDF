// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class DrawingRevisionTests
{
	private static readonly AnnotationPageFrame Sheet = new(new OcrPageFrame(0, 0, 600, 800, 0, 0, 600, 800, 0));

	private static AnnotationBatchDocument Doc(Dictionary<int, List<AnnotSpec>> pages, params AnnotationPageFrame[] sheets) =>
		new(sheets.Length, pages, sheets.Select((frame, i) => (i, frame)).ToDictionary(p => p.i, p => p.frame),
			new Dictionary<int, IReadOnlyList<ExternalPdfAnnotation>>());

	[Fact]
	public void BothSidesRetainAmbiguousBlankAndOneSidedPages()
	{
		var book = new DrawingRevisionBook(["B", " A-101 ", "", "old", "D", "d", "E"], ["b", "new", "a-101", "D", "e", "E", " "]);
		var rows = book.Rows.ToArray();
		Assert.Equal(2, book[1].New);
		Assert.Equal("A-101", book[1].Number);
		Assert.Equal(2, rows.Count(r => r.Match == RevisionMatch.Paired));
		Assert.Equal(6, rows.Count(r => r.Match == RevisionMatch.Duplicate));
		Assert.Equal(2, rows.Count(r => r.Match == RevisionMatch.Blank));
		Assert.Equal(3, Assert.Single(rows, r => r.Match == RevisionMatch.Unmatched).Old);
		Assert.Equal(1, Assert.Single(rows, r => r.Match == RevisionMatch.Added).New);
		Assert.All(rows, r => Assert.Equal(RevisionDifference.Unchecked, r.Difference));
		Assert.Empty(book.Confirmed);
		Assert.Equal(Enumerable.Range(0, 7), rows.Where(r => r.New != null).Select(r => r.New!.Value).Order());
		Assert.Equal(Enumerable.Range(0, 7), rows.Where(r => r.Old != null).Select(r => r.Old!.Value).Order());
	}

	[Fact]
	public void RemapCannotStealATargetOrReuseAnEarlierConfirmation()
	{
		var book = new DrawingRevisionBook(["A", "B", ""], ["B", "A", "X"]);
		book.SetDifference(book[0], RevisionDifference.Suspected);
		book.Confirm(book[0], true, new(12, -8));
		var original = book[0];
		Assert.Throws<InvalidOperationException>(() => book.Remap(book[2], 1));
		Assert.Equal(new PdfPoint(12, -8), Assert.Single(book.Confirmed).Offset);
		book.Remap(book[0], 2);
		Assert.Equal(RevisionDifference.Unchecked, book[0].Difference);
		Assert.True(book[0].Manual);
		Assert.Empty(book.Confirmed);
		Assert.Equal(default, book[0].Offset);
		Assert.Throws<InvalidOperationException>(() => book.Confirm(original, true));
		Assert.Throws<InvalidOperationException>(() => book.SetDifference(original, RevisionDifference.SampleMatches));
		book.Remap(book[2], 1);
		book.Confirm(book[2], true);
		Assert.Equal(1, Assert.Single(book.Confirmed).Target);
		book.Skip(book[2]);
		Assert.Empty(book.Confirmed);
		Assert.Null(book.AssignedTo(1));
		Assert.Equal(RevisionMatch.Skipped, book[2].Match);
		var available = Assert.Single(book.Rows, r => r.Old == null);
		book.Skip(available);
		Assert.Equal(RevisionMatch.Skipped, Assert.Single(book.Rows, r => r.Old == null).Match);
		book.Skip(book[2]);
		Assert.Equal(RevisionMatch.Blank, book[2].Match);
	}

	[Fact]
	public void SkippedPagesCanBeRestoredButNeverStealLaterAssignments()
	{
		var book = new DrawingRevisionBook(["A", "B"], ["A", "X"]);
		book.Confirm(book[0], true);
		book.Skip(book[0]);
		var released = Assert.Single(book.Rows, r => r.Match == RevisionMatch.Released);
		Assert.Empty(book.Confirmed);
		book.Skip(book[0]);
		Assert.Equal(0, book[0].New);
		Assert.False(book[0].Confirmed);
		book.Skip(book[0]);
		Assert.Throws<InvalidOperationException>(() => book.Skip(released));
		book.Remap(book[1], 0);
		book.Skip(book[0]);
		Assert.Null(book[0].New);
		Assert.Equal(1, book.AssignedTo(0));
		book.Skip(Assert.Single(book.Rows, r => r.Match == RevisionMatch.Added));
		Assert.Throws<InvalidOperationException>(() => book.Remap(book[0], 1));
	}

	[Fact]
	public void PartialCheckOnlyUpdatesCompletedRowsAndKeepsFailuresSeparate()
	{
		var numbers = Enumerable.Range(1, 1000).Select(i => $"N-{i:D4}").ToArray();
		var book = new DrawingRevisionBook(numbers, numbers.Reverse().ToArray());
		var range = PdfExtractionSelection.Parse("1,3-5,3", book.OldCount);
		using var cancel = new CancellationTokenSource();
		var sample = new DrawingRevisionSample(Sheet, new RenderedBitmap(1, 1, 72, 72, [0, 0, 0, 255]));
		Assert.Throws<OperationCanceledException>(() =>
		{
			foreach (var page in range.Pages)
			{
				if (page == 3) cancel.Cancel();
				var other = page == 2 ? sample with { Image = default } : sample;
				book.SetDifference(book[page], sample.Compare(other, cancel.Token));
			}
		});
		Assert.Equal(RevisionDifference.SampleMatches, book[0].Difference);
		Assert.Equal(RevisionDifference.Failed, book[2].Difference);
		Assert.Equal(998, book.Rows.Count(r => r.Difference == RevisionDifference.Unchecked));
		Assert.Equal(RevisionDifference.Suspected, sample.Compare(sample with { Frame = Sheet with { UserUnit = 2 } }, default));
		Assert.Equal(RevisionDifference.Suspected, sample.Compare(sample with { Image = new(1, 1, 72, 72, [1, 0, 0, 255]) }, default));
	}

	[Theory]
	[InlineData(600, 800, 768)]
	[InlineData(800, 600, 1024)]
	[InlineData(10, 10240, 1)]
	[InlineData(40240, 90, 1024)]
	public void SampleNeverAllocatesAnUnboundedTallBitmap(double w, double h, int expected)
	{
		int width = DrawingRevisionSample.WidthFor(w, h, DrawingRevisionSample.CheckEdge);
		Assert.Equal(expected, width);
		Assert.InRange(Math.Round(width * h / w), 1, 1024);
		Assert.Throws<InvalidDataException>(() => DrawingRevisionSample.WidthFor(1, 1e10, 1024));
		Assert.Throws<InvalidDataException>(() => DrawingRevisionSample.WidthFor(1e10, 1, 1024));
		Assert.Throws<InvalidDataException>(() => DrawingRevisionSample.WidthFor(double.NaN, 5, 1024));
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(1, 3)]
	[InlineData(2, 1)]
	[InlineData(3, 2)]
	public void AxesMatchInVisibleCoordinatesAcrossCropRotationAndPaperUnits(int oldTurn, int newTurn)
	{
		var from = new AnnotationPageFrame(new(10, -4, 800, 980, 20, 7, 530, 715, oldTurn), 1.25);
		var to = new AnnotationPageFrame(new(-50, 0, 600, 900, 15, 80, 410, 330, newTurn), 2.5);
		PdfPoint old = new(110, 120), newer = new(210, 170);
		var shift = AnnotationPagePlacement.AxisOffset(from, old, to, newer);
		var start = from.Frame.FromDisplay(old.X, old.Y);
		var end = from.Frame.FromDisplay(old.X + 40, old.Y + 10);
		var item = new AnnotSpec { Type = "line", Pts = [start, end], Rotation = 15, Thickness = 4 };
		AnnotationPagePlacement.Apply(item, from, to, shift);
		Assert.Equal(to.Frame.FromDisplay(newer.X, newer.Y), item.Pts[0]);
		Assert.Equal(to.Frame.FromDisplay(newer.X + 20, newer.Y + 5), item.Pts[1]);
		Assert.Equal(2, item.Thickness);
		Assert.Equal((15 + (oldTurn - newTurn) * 90 + 360) % 360, item.Rotation);
		Assert.Throws<InvalidDataException>(() => AnnotationPagePlacement.AxisOffset(from, old, to, new(-1, 22)));
		Assert.Throws<InvalidDataException>(() => AnnotationPagePlacement.AxisOffset(from, new(double.NaN, 0), to, newer));
	}

	[Fact]
	public void TranslationOnARotatedCropKeepsTheOriginalTextBoxAndPhysicalShift()
	{
		var frame = new AnnotationPageFrame(new(-10, -30, 800, 950, 15, 80, 430, 650, 1), 2);
		var initial = frame.Frame.FromDisplay(110, 180);
		var end = frame.Frame.FromDisplay(161, 208);
		var text = new AnnotSpec { Type = "text", Pts = [initial, end], Rotation = 27, FontSize = 15 };
		AnnotationPagePlacement.Apply(text, frame, frame, new(6, -4));
		Assert.Equal(frame.Frame.FromDisplay(116, 176), text.Pts[0]);
		Assert.Equal(frame.Frame.FromDisplay(167, 204), text.Pts[1]);
		Assert.Equal(27, text.Rotation);
		Assert.Equal(15, text.FontSize);
	}

	[Fact]
	public void CorrectedGroupIsComparedAsPlacedAndUndoRestoresTheWholeBatch()
	{
		var old = new Dictionary<int, List<AnnotSpec>> { [0] = [
			new() { Id = "first", Pts = [new(58,101),new(128,151)], GroupId = "group", Rotation = 12, Locked = true },
			new() { Id = "second", Pts = [new(60,110),new(80,120)], GroupId = "group" },
			new() { Id = "reply", Type = "reply", Pts = [new(60,111)], ParentId = "first", Text = "check" },
			new() { Id = "nested", Type = "reply", Pts = [new(60,112)], ParentId = "reply", Text = "done" }] };
		var before = AnnotationSaveState.Capture(old);
		var current = new Dictionary<int, List<AnnotSpec>> { [2] = [new() { Id = "prior", Pts = [new(5,5), new(15,15)] }] };
		var retained = current[2][0];
		var source = Doc(old, Sheet);
		var target = Doc(current, Sheet, Sheet, Sheet);
		var offset = AnnotationPagePlacement.AxisOffset(Sheet, new(58, 101), Sheet, new(70, 93));
		Assert.Equal(new(12, -8), offset);
		MigrationPair[] pairs = [new(0, 2) { Offset = offset }, new(0, 1) { Offset = new(3, 4) }, new(0, 0)];
		var plan = AnnotationBatchPlan.Review(pairs, source, target, new());
		Assert.True(plan.CanCommit);
		Assert.All(plan.Rows, r => Assert.Equal((1, 2, 2), (r.Count, r.Replies, r.Placements.Count)));
		Assert.Equal(12, plan.Rows[0].DisplayBounds!.Value.X - plan.Rows[2].DisplayBounds!.Value.X, 7);
		var insertion = new AnnotationPageInsertion(current, plan.Prepare());
		insertion.Insert(current, 3);
		Assert.Equal(new(70, 93), current[2][1].Pts[0]);
		Assert.Equal(new(61, 105), current[1][0].Pts[0]);
		Assert.Equal(new(58, 101), current[0][0].Pts[0]);
		Assert.Equal(12, current[2][1].Rotation);
		Assert.True(current[2][1].Locked);
		Assert.Equal(current[2][1].GroupId, current[2][2].GroupId);
		Assert.NotEqual(current[1][0].GroupId, current[2][1].GroupId);
		Assert.Equal(current[2][1].Id, current[2][3].ParentId);
		Assert.Equal(current[2][3].Id, current[2][4].ParentId);
		Assert.Equal(old[0][3].Created, current[2][4].Created);
		var again = AnnotationBatchPlan.Review(pairs, source, target, new());
		Assert.False(again.CanCommit);
		Assert.All(again.Rows, row => Assert.Equal(1, row.SkippedDuplicates));
		Assert.True(AnnotationBatchPlan.Review([new(0, 2)], source, target, new()).CanCommit);
		current[2][4].Text = "changed";
		var changed = AnnotationBatchPlan.Review(pairs, source, target, new());
		Assert.Equal(1, changed.PageCount);
		Assert.Equal(1, changed.Rows[0].Different);
		insertion.Remove(current);
		Assert.Same(retained, Assert.Single(Assert.Single(current).Value));
		insertion.Insert(current, 3);
		Assert.Equal("done", current[2][4].Text);
		Assert.Equal(new(70, 93), current[2][1].Pts[0]);
		Assert.True(before.Matches(old));
	}

	[Fact]
	public void OneShiftedOverflowBlocksAllAndInvalidOffsetsNeverEnterUnrelatedActions()
	{
		var source = Doc(new() { [0] = [new() { Id = "mark", Pts = [new(10, 20), new(32, 44)] }] }, Sheet);
		var target = Doc(new(), Sheet, Sheet);
		var invalid = new MigrationPair(0, 1) { Offset = new(0, -25) };
		var plan = AnnotationBatchPlan.Review([new(0, 0), invalid], source, target, new());
		Assert.False(plan.Rows[0].Outside);
		Assert.True(plan.Rows[1].Outside);
		Assert.False(plan.CanCommit);
		Assert.Throws<InvalidOperationException>(() => plan.Prepare());
		Assert.Throws<InvalidDataException>(() => AnnotationBatchPlan.Review(
			[invalid with { Offset = new(double.PositiveInfinity, 0) }], source, target, new()));
		Assert.Throws<InvalidDataException>(() => AnnotationBatchPlan.Review(
			[invalid], source, target, new(true, new HashSet<string> { "mark" })));
		Assert.Empty(target.Pages);
	}
}
