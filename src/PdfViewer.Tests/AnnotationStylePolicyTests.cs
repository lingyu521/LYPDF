// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationStylePolicyTests
{
	private static AnnotSpec Shape(string id, string type = "rect") =>
		new() { Id = id, Type = type, FillColor = 0, GroupId = "g", Note = "note-" + id };

	private static AnnotationStylePlan Plan(params AnnotSpec[] marks) =>
		AnnotationStylePolicy.PlanFillHighlight(2, marks.Select(a => FillTarget.Capture(2, a)).ToArray(), true);

	[Theory]
	[InlineData("rect", true)]
	[InlineData("polygon", true)]
	[InlineData("ellipse", true)]
	[InlineData("arc", true)]
	[InlineData("line", false)]
	[InlineData("text", false)]
	[InlineData("reply", false)]
	[InlineData("stamp", false)]
	public void EligibilityDoesNotDependOnHavingPaint(string type, bool supported)
	{
		var mark = Shape("a", type);
		Assert.False(mark.HasFillContent);
		var result = Plan(mark);
		Assert.Equal(supported ? FillStatus.Ready : FillStatus.NoChange, result.Status);
		Assert.False(mark.IsFillHighlight);
	}

	[Fact]
	public void CloudAndAlreadyMatchingMembersAreNotMutated()
	{
		var cloud = Shape("cloud", "polygon");
		cloud.LineStyle = LineStyles.RevisionCloud;
		var on = Shape("on");
		on.IsFillHighlight = true;
		var off = Shape("off");
		var plan = Plan(cloud, on, off);
		Assert.Equal(new[] { FillDecision.Unsupported, FillDecision.Unchanged, FillDecision.Change }, plan.Decisions);
		Assert.Equal("off", Assert.Single(plan.Changes).Id);
		Assert.True(AnnotationStylePolicy.TryApply(plan, [cloud, on, off], false));
		Assert.True(off.IsFillHighlight);
		Assert.False(cloud.IsFillHighlight);
		Assert.Equal(FillStatus.NoChange, Plan(cloud, on, off).Status);
	}

	[Fact]
	public void EvenALockedNonShapeRejectsTheWholeGroup()
	{
		var shape = Shape("a");
		var text = Shape("b", "text");
		text.Locked = true;
		var members = AnnotationGrouping.Expand([text, shape], [shape]);
		var plan = Plan(members.ToArray());
		Assert.Equal(FillStatus.Locked, plan.Status);
		Assert.Empty(plan.Changes);
		Assert.False(AnnotationStylePolicy.TryApply(plan, members, false));
		Assert.False(shape.IsFillHighlight);
	}

	[Fact]
	public void RejectsDuplicateUnresolvedOrMixedPageSelection()
	{
		var mark = Shape("same");
		var other = FillTarget.Capture(3, Shape("other"));
		Assert.Equal(FillStatus.InvalidSelection, Plan(mark, Shape(mark.Id)).Status);
		Assert.Equal(FillStatus.InvalidSelection, Plan().Status);
		Assert.Equal(FillStatus.InvalidSelection, Plan(Shape(" ")).Status);
		Assert.Equal(FillStatus.InvalidSelection,
			AnnotationStylePolicy.PlanFillHighlight(2, [FillTarget.Capture(2, mark), other], true).Status);
		Assert.Equal(FillStatus.InvalidSelection,
			AnnotationStylePolicy.PlanFillHighlight(3, [other with { Ambiguous = true }], true).Status);
	}

	[Fact]
	public void ReplayResolvesReplacedObjectsAndValidatesEveryMemberBeforeWriting()
	{
		var a = Shape("a");
		var b = Shape("b");
		var plan = Plan(a, b);
		Assert.False(AnnotationStylePolicy.TryApply(plan, [a], false));
		Assert.False(AnnotationStylePolicy.TryApply(plan, [a,b,Shape("a")], false));
		b.IsFillHighlight = true;
		Assert.False(AnnotationStylePolicy.TryApply(plan, [a,b], false));
		Assert.False(a.IsFillHighlight);
		b.IsFillHighlight = false;
		Assert.True(AnnotationStylePolicy.TryApply(plan, [b,a], false));
		var replacement = Shape("b");
		replacement.IsFillHighlight = true;
		replacement.Note = "edited elsewhere";
		Assert.True(AnnotationStylePolicy.TryApply(plan, [a,replacement], true));
		Assert.True(b.IsFillHighlight);
		Assert.False(replacement.IsFillHighlight);
		Assert.Equal("edited elsewhere", replacement.Note);
	}

	[Fact]
	public void HistoryRestoresByFramePageEvenWhenPagesWereReordered()
	{
		var a = Shape("same");
		var b = Shape("same");
		b.IsFillHighlight = true;
		b.Note = "second";
		var json = JsonSerializer.Serialize(new Dictionary<int,List<AnnotSpec>> { [1]=[a], [0]=[b] }, AnnotPdfReader.JsonOptions);
		a.Note = "later"; b.IsFillHighlight = false;
		var bound = AnnotationHistoryValues.Bind(json,
			new Dictionary<int,(List<AnnotSpec>,List<AnnotSpec>)> { [0]=([a],[b]), [1]=([b],[a]) }, 2);
		Assert.True(bound[b].IsFillHighlight);
		Assert.False(bound[a].IsFillHighlight);
		Assert.Equal("second", bound[b].Note);
		Assert.Equal("note-same", bound[a].Note);
		Assert.Equal("later", a.Note);
	}

	[Fact]
	public void InvalidFrameDoesNotTouchOriginalReferences()
	{
		var a = Shape("a");
		var b = Shape("b");
		string Values(params AnnotSpec[] marks) => JsonSerializer.Serialize(new Dictionary<int,AnnotSpec[]> { [0]=marks });
		var frame = new Dictionary<int,(List<AnnotSpec>,List<AnnotSpec>)> { [0]=([a,b],[a,b]) };
		foreach (string invalid in new[] { Values(a,a), Values(a), Values(a,Shape("c")), "{}" })
			Assert.Throws<IOException>(() => AnnotationHistoryValues.Bind(invalid, frame, 1));
		Assert.Throws<IOException>(() => AnnotationHistoryValues.Bind(Values(a,b), frame, 0));
		Assert.Same(a, frame[0].Item1[0]);
		Assert.Same(b, frame[0].Item1[1]);
	}

	[Fact]
	public void NotificationFailureDoesNotRepeatCommittedChangesOrStarveOtherViews()
	{
		var history = new UndoRedoManager();
		int warnings = 0, refreshed = 0, changes = 1;
		history.StateNotificationFailed += _ => warnings++;
		history.StateChanged += (_, _) => throw new InvalidOperationException();
		history.StateChanged += (_, _) => refreshed++;
		history.Push(new LambdaCommand("fill", _ => changes++, _ => changes--));
		Assert.Equal(1, history.UndoCount);
		history.Undo();
		Assert.Equal(0,changes);
		Assert.Equal(1,history.RedoCount);
		history.Redo();
		Assert.Equal(1, changes);
		Assert.Equal(3, warnings);
		Assert.Equal(3, refreshed);
		Assert.True(history.IsDirty);
	}
}
