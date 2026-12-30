// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfContentInteractionTests
{
	private static readonly PdfContentObject Frame = new(2, PdfContentKind.Path, new PdfRect(0, 0, 500, 300));
	private static readonly PdfContentObject Text = new(1, PdfContentKind.Text, new PdfRect(20, 40, 60, 12), "图 A", 12);
	private static readonly PdfTextPlacement Placement = new(new(0, 12), new(1, 0), new(0, 1), 42, 12);

	[Fact]
	public void SelectsTextInsideLaterFrameWithoutBreakingGraphicFilterOrBorder()
	{
		PdfContentObject[] page = [Text, Frame];
		Assert.Same(Text, PdfContentInteraction.Pick(page, new(26, 48), 2, _ => true));
		Assert.Same(Frame, PdfContentInteraction.Pick(page, new(26, 48), 2, o => o.Kind == PdfContentKind.Path));
		Assert.Same(Frame, PdfContentInteraction.Pick(page, new(0, 45), 2, _ => true));
		Assert.Null(PdfContentInteraction.Pick(page, new(0, 45), 2, o => o.Kind == PdfContentKind.Text));
	}

	[Fact]
	public void ActualLineBeatsNearbyToleranceAndEmptyParagraphTail()
	{
		var second = new PdfContentObject(4, PdfContentKind.Text, new(20, 53, 10, 12), "二");
		var paragraph = Text with { Bounds = new(20, 40, 60, 25), TextLines = [Text, second] };
		Assert.Same(Text, PdfContentInteraction.Pick([Text, second], new(23, 51.8), 2, _ => true));
		Assert.Same(Frame, PdfContentInteraction.Pick([paragraph, Frame], new(70, 60), 2, _ => true));
		Assert.Same(paragraph, PdfContentInteraction.Pick([paragraph, Frame], new(22, 60), 2, _ => true));
	}

	[Fact]
	public void WholeDashedAndSelectedFrameIncludesBlankLineEnds()
	{
		var shortLine = Text with { Bounds = new(20, 58, 10, 12) };
		var paragraph = Text with { Bounds = new(20, 40, 60, 30), TextLines = [Text, shortLine] };
		PdfContentObject[] page = [paragraph, Frame];
		foreach (var selected in new[] { null, paragraph })
		{
			foreach (var point in new PdfPoint[] { new(20, 55), new(50, 40), new(80, 64), new(69, 70), new(81, 64) })
				Assert.Equal((paragraph, true), PdfContentInteraction.PickWithFrame(page, point, .75, selected, _ => true));
			Assert.Equal((Frame, false), PdfContentInteraction.PickWithFrame(page, new(65, 63), .75, selected, _ => true));
			Assert.Equal((paragraph, false), PdfContentInteraction.PickWithFrame(page, new(36, 45), .75, selected, _ => true));
			Assert.Equal((Frame, false), PdfContentInteraction.PickWithFrame(page, new(80, 64), .75, selected,
				o => o.Kind == PdfContentKind.Path));
		}
	}

	[Theory]
	[InlineData(.25)]
	[InlineData(1)]
	[InlineData(4)]
	public void EdgeToleranceIsInScreenUnitsAndLeavesTinyTextEditable(double zoom)
	{
		double unit = .75 / zoom;
		var tiny = Text with { Bounds = new(10, 10, 4, 3) };
		Assert.Equal((tiny, false), PdfContentInteraction.PickWithFrame([tiny], new(12, 11.5), unit, tiny, _ => true));
		Assert.True(PdfContentInteraction.PickWithFrame([Text], new(20 - 3.9 * unit, 46), unit, null, _ => true).OnFrame);
		Assert.True(PdfContentInteraction.PickWithFrame([Text], new(70, 52 + 3.9 * unit), unit, Text, _ => true).OnFrame);
		Assert.Null(PdfContentInteraction.PickWithFrame([Text], new(20 - 4.1 * unit, 46), unit, null, _ => true).Object);
	}

	[Fact]
	public void NearbyFramesUseTheirNearestEdgeAndNeverTakeAnAdjacentBody()
	{
		var next = Text with { Index = 3, Bounds = new(20, 55, 60, 12) };
		PdfContentObject[] page = [next, Text, Frame];
		Assert.Equal((next, true), PdfContentInteraction.PickWithFrame(page, new(58, 54), 1, Text, _ => true));
		Assert.Equal((Text, true), PdfContentInteraction.PickWithFrame(page, new(58, 53), 1, next, _ => true));
		Assert.Equal((next, true), PdfContentInteraction.PickWithFrame(page, new(58, 53.5), 1, next, _ => true));
		Assert.Equal((next, false), PdfContentInteraction.PickWithFrame(page, new(58, 58), 2, Text, _ => true));
		var touching = next with { Bounds = new(20, 52, 60, 12) };
		Assert.Equal((touching, true), PdfContentInteraction.PickWithFrame([Text, touching],
			new(58, 53), 1, Text, _ => true));
	}

	[Fact]
	public void DraftCommitRequiresUniqueTextAndAnchorBeforeDragging()
	{
		var original = Text with { TextPlacement = Placement };
		var changed = original with { Index = 11, Text = "图纸 A", Bounds = new(20, 40, 80, 12) };
		var nearby = changed with { Index = 1, TextPlacement = Placement with { Baseline = new(0, 26) } };
		Assert.Same(changed, PdfContentInteraction.FindEditedText([changed, nearby], original, changed.Text));
		Assert.Null(PdfContentInteraction.FindEditedText([original, nearby], original, changed.Text));
		Assert.Null(PdfContentInteraction.FindEditedText([changed, changed with { Index = 8 }], original, changed.Text));
		Assert.Null(PdfContentInteraction.FindEditedText([changed], original, ""));
	}

	[Fact]
	public void ASecondPressMayStillBecomeADrag()
	{
		Assert.True(PdfContentInteraction.IsRepeatClick(2, 2, 250, 1, 0));
		Assert.False(PdfContentInteraction.IsRepeatClick(2, 3, 280, 0, 0));
		Assert.False(PdfContentInteraction.IsRepeatClick(2, 2, 501, 0, 0));
		Assert.False(PdfContentInteraction.IsRepeatClick(2, 2, 250, -4, 0));
		Assert.False(PdfContentInteraction.IsDrag(-1, 1));
		Assert.True(PdfContentInteraction.IsDrag(0, 3));
	}

	[Fact]
	public void GrabbingResizeHandleWithoutMotionNeverChangesScale()
	{
		Assert.Equal((1d, 1d), PdfContentInteraction.ResizeScale(Text.Bounds, default, true));
		Assert.Equal((.5, .5), PdfContentInteraction.ResizeScale(Text.Bounds, new(-30, 0), true));
		Assert.Equal((.5, 1d), PdfContentInteraction.ResizeScale(Text.Bounds, new(-30, 0), false));
	}

	[Fact]
	public void RepeatedMovesRequireAUniqueMatchAfterReload()
	{
		var moved = Text with { Index = 4, Bounds = new(25, 48, 60, 12) };
		var neighbour = Text with { Text = "另一行" };
		Assert.Same(moved, PdfContentInteraction.FindMovedText([neighbour, moved], Text, new(5, 8)));
		Assert.Null(PdfContentInteraction.FindMovedText([neighbour], Text, default));
		Assert.Null(PdfContentInteraction.FindMovedText([moved, moved with { Index = 8 }], Text, new(5, 8)));
	}

	[Fact]
	public void RotatedAndShearedTextUsesPdfInsertionPoints()
	{
		var placement = Placement with { Baseline = new(10, 20), XAxis = new(0, 1), DownAxis = new(-1, .5) };
		var geometry = new PdfTextEditGeometry("字A", [new(10, 20), new(10, 32), new(10, 39)], [], true);
		Assert.Equal((1, -1), PdfContentInteraction.CaretAt(geometry, placement, new(16, 30), 12));
		Assert.Equal((2, -1), PdfContentInteraction.CaretAt(geometry, placement, new(16, 42), 12));
	}

	[Fact]
	public void UpperHalfOfSecondLineAndItsWrappedEndBelongToThatLine()
	{
		var geometry = new PdfTextEditGeometry("ABC字", [new(0, 12), new(8, 12), new(0, 26), new(8, 26), new(20, 26)], [], true)
		{
			Lines = [new(0, 2, new(0, 12), new(16, 12)), new(2, 2, new(0, 26), new(20, 26))]
		};
		Assert.Equal((3, 1), PdfContentInteraction.CaretAt(geometry, Placement, new(8, 18), 12));
		Assert.Equal((2, 0), PdfContentInteraction.CaretAt(geometry, Placement, new(25, 9), 12));
		Assert.Equal((2, 1), PdfContentInteraction.CaretAt(geometry, Placement, new(-2, 23), 12));
	}

	[Theory]
	[InlineData("A中B", 2, 0, true, 1, 1)]
	[InlineData("A中B", 1, 0, false, 1, 1)]
	[InlineData("A中B", 0, 3, true, 0, 3)]
	[InlineData("A\r\nB", 3, 0, true, 1, 2)]
	[InlineData("Ae\u0301B", 1, 0, false, 1, 2)]
	[InlineData("Ae\u0301B", 2, 1, true, 1, 2)]
	[InlineData("", 0, 0, false, 0, 0)]
	[InlineData("图", 0, 0, true, 0, 0)]
	[InlineData("图", 1, 0, false, 1, 0)]
	public void EraseKeepsGraphemeAndLineBoundaries(string text, int start, int length, bool back, int from, int count)
	{
		Assert.Equal((from, count), PdfContentInteraction.EraseRange(text, start, length, back));
	}

	[Fact]
	public void NormalizedLineBreaksDoNotCreateEditsAndNewTextCanFollowSelectAll()
	{
		Assert.True(PdfContentInteraction.SameText("中\r\n英\r文", "中\n英\n文"));
		Assert.False(PdfContentInteraction.SameText("A B", "AB"));
		Assert.Equal((0, 0), PdfTextSelectionMap.MapRange("原文", "", 0, 2));
		Assert.Equal(3, PdfTextSelectionMap.MapIndex("", "新文字", 0, trailingBias: true));
		Assert.Equal((1, 1), PdfTextSelectionMap.MapRange("AB", "AB", 1, 1));
	}
}
