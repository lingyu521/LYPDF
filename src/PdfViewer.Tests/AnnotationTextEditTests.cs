// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationTextEditTests
{
	private static AnnotSpec Box(string id = "primary") => new()
	{
		Id = id, GroupId = "group", Type = "text", Text = "甲乙 step", FontFamily = "SimHei", FontSize = 14,
		Pts = [new(50, 36), new(185, 78)], TextBoxWidth = 135, TextBoxHeight = 42,
		TextBoxMinHeight = 21, TextBoxMinHeightFollowsFont = true, TextFrame = true, Color = 0xff102030,
		TextRuns = [new(0, 2, "SimHei", 14), new(3, 4, "Arial", 18)]
	};

	[Fact]
	public void PrimaryValueCanBeAppliedToOtherRunsWithoutCopyingThePrimarySpec()
	{
		var first = Box();
		var second = Box("second");
		second.Text = "乙方 next";
		second.Pts[0] = new(12, 8);
		second.TextBoxMinHeightFollowsFont = false;
		second.Color = 0xff556677;
		second.Rotation = 90;
		var same = new AnnotationTextEdit(Size: first.FontSize);
		Assert.True(AnnotationTextSelection.Mixed(first, [first, second]).HasFlag(MixedTextProperties.Size));
		Assert.True(same.Changes(second));
		same.Apply(second);
		Assert.False(same.Changes(second));
		Assert.Equal([new TextFormatRun(0, 2, "SimHei", 14), new TextFormatRun(3, 4, "Arial", 14)], second.TextRuns);
		Assert.Equal("乙方 next", second.Text);
		Assert.Equal(new PdfPoint(12, 8), second.Pts[0]);
		Assert.Equal(0xff556677, second.Color);
		Assert.False(second.TextBoxMinHeightFollowsFont);
		Assert.Equal(90, second.Rotation);
		Assert.Equal("group", second.GroupId);
		Assert.Equal(18, first.TextRuns![1].FontSize);
	}

	[Fact]
	public void OneFieldAtATimePreservesMixedFieldsAndSkipsNonTextAndLockedMembers()
	{
		var first = Box();
		var second = Box("second");
		second.FontFamily = "Arial";
		second.FontSize = 20;
		second.TextAlignment = 2;
		second.TextVerticalAlignment = 1;
		second.TextBoxMinHeight = 31;
		second.TextFrame = false;
		second.TextFrameColor = 0xff010203;
		second.Color = 0xff445566;
		second.FillColor = 0xffabcdef;
		second.Thickness = 2;
		var rect = new AnnotSpec { Type = "rect" };
		var locked = Box("locked");
		locked.Locked = true;
		string untouched = JsonSerializer.Serialize(new[] { locked, rect });
		AnnotSpec[] items = [first, second];
		MixedTextProperties[] all = Enum.GetValues<MixedTextProperties>();
		Assert.Equal(all.Aggregate((left, right) => left | right), AnnotationTextSelection.Mixed(first, items));
		(MixedTextProperties Field, AnnotationTextEdit Edit)[] changes =
		[
			(MixedTextProperties.Font, new(Font: "SimHei")),
			(MixedTextProperties.Size, new(Size: 14)),
			(MixedTextProperties.Horizontal, new(Horizontal: 0)),
			(MixedTextProperties.Vertical, new(Vertical: 0)),
			(MixedTextProperties.MinHeight, new(MinHeight: 21)),
			(MixedTextProperties.Frame, new(Frame: true)),
			(MixedTextProperties.Background, new(Background: 0)),
			(MixedTextProperties.FrameColor, new(FrameColor: first.Color)),
			(MixedTextProperties.Color, new(Color: first.Color)),
			(MixedTextProperties.Thickness, new(Thickness: first.Thickness))
		];
		foreach (var (field, edit) in changes)
		{
			var before = AnnotationTextSelection.Mixed(first, items);
			foreach (var item in new[] { first, second, rect, locked }) edit.Apply(item);
			Assert.Equal(before & ~field, AnnotationTextSelection.Mixed(first, items));
		}
		Assert.False(first.TextBoxMinHeightFollowsFont);
		Assert.Equal(untouched, JsonSerializer.Serialize(new[] { locked, rect }));
	}

	[Fact]
	public void ChangingInkDoesNotRecolorAnInheritedFrame()
	{
		var label = Box();
		uint previous = label.EffectiveTextFrameColor;
		new AnnotationTextEdit(Color: 0xff00cc33).Apply(label);
		Assert.Equal(previous, label.EffectiveTextFrameColor);
		Assert.Equal(0xff00cc33, label.Color);
		Assert.Equal(0u, label.FillColor);
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(1, 1)]
	[InlineData(2, 2)]
	[InlineData(3, 0)]
	public void ClipboardAndLegacyFieldsUseLegalAlignment(int alignment, int pdf)
	{
		var text = Box();
		text.TextAlignment = alignment;
		string json = AnnotationClipboard.Encode([text]);
		using var fields = JsonDocument.Parse(json);
		var item = fields.RootElement.GetProperty("Items")[0];
		Assert.Equal(pdf, item.GetProperty("TextAlignment").GetInt32());
		Assert.Equal(alignment == 3, item.TryGetProperty("TextJustified", out _));
		Assert.False(item.TryGetProperty("PdfTextAlignment", out _));
		var loaded = AnnotationClipboard.Decode(json).Items.Single();
		Assert.Equal(alignment, loaded.TextAlignment);
		Assert.Equal(pdf, loaded.PdfTextAlignment);
		Assert.Equal(alignment == 3, loaded.WrapText);
		loaded.TextAlignment = 1;
		Assert.False(loaded.TextJustified);
		Assert.False(loaded.WrapText);
		Assert.Equal(0, loaded.TextBoxMinWidth);
	}

	[Fact]
	public void JustifyRespectsExplicitWidthAndLineSpacingAndStartsAtLeft()
	{
		var label = Box();
		label.TextContentWidth = 66;
		label.TextAlignment = 3;
		Assert.Equal(135, label.WrapWidth);
		Assert.Equal(1.4, label.WrapLineScale);
		Assert.Equal(0, TextAnnotationGeometry.HorizontalOffset(label));
		label.TextBoxMinWidth = 80;
		label.TextWrapLineScale = 1.15;
		Assert.Equal(135, label.WrapWidth);
		label.TextBoxWidth = 80;
		Assert.Equal(80, label.WrapWidth);
		Assert.Equal(1.15, label.WrapLineScale);
		Assert.Equal(3, AnnotationClipboard.Decode(AnnotationClipboard.Encode([label])).Items.Single().TextAlignment);
	}

	[Fact]
	public void WordWrapNeverInsertsBreaksInTheSourceOrExpandsWrappedParagraphEnds()
	{
		const string input = "alpha beta gamma\n短句\n甲乙丙丁戊己庚辛壬癸子丑\r\nok\n";
		var lines = TextJustification.Wrap(input, 10, (_, _) => 1);
		Assert.Equal(["alpha beta ", "gamma", "短句", "甲乙丙丁戊己庚辛壬癸", "子丑", "ok", ""], lines.Select(a => a.Text));
		Assert.Equal([0, 3], Enumerable.Range(0, lines.Count - 1)
			.Where(i => lines[i + 1].Start == lines[i].Start + lines[i].Text.Length));
		Assert.Equal([true, false, true, true, false, true, true],
			Enumerable.Range(0, lines.Count).Select(i => TextJustification.ExpandLine(lines, i)));
		Assert.Equal([6], TextJustification.Gaps(lines[0].Text.TrimEnd()));
		Assert.Equal(9, TextJustification.Gaps(lines[3].Text).Length);
		foreach (var line in lines)
			Assert.Equal(input.Substring(line.Start, line.Text.Length), line.Text);
	}

	[Fact]
	public void EachStandaloneLabelExpandsInsideItsOwnFrame()
	{
		const string input = "建筑图\n设计说明\r\n平面索引\nWest Hall\n南\n \t ";
		var lines = TextJustification.Wrap(input, 240, (_, _) => 17);
		Assert.Equal(6, lines.Count);
		for (int i = 0; i < lines.Count; i++)
		{
			Assert.True(TextJustification.ExpandLine(lines, i));
			Assert.Equal(lines[i].Text, input.Substring(lines[i].Start, lines[i].Text.Length));
		}
		Assert.Equal([1, 2], TextJustification.Gaps(lines[0].Text));
		Assert.Equal([1, 2, 3], TextJustification.Gaps(lines[1].Text));
		Assert.Equal([1, 2, 3], TextJustification.Gaps(lines[2].Text));
		Assert.Equal([5], TextJustification.Gaps(lines[3].Text));
		Assert.Empty(TextJustification.Gaps(lines[4].Text));
		Assert.Empty(TextJustification.Gaps(lines[5].Text));
		Assert.Empty(TextJustification.Gaps(" \t 南　"));
		Assert.Empty(TextJustification.Gaps(" e\u0301 "));
	}

	[Fact]
	public void AllSoftLinesExceptTheLastExpandEvenBesideHardBreaks()
	{
		var lines = TextJustification.Wrap("首标题\n一二三四五六七八九十\n末标题", 4, (_, _) => 1);
		Assert.Equal(["首标题", "一二三四", "五六七八", "九十", "末标题"], lines.Select(l => l.Text));
		Assert.Equal([true, true, true, false, true],
			Enumerable.Range(0, lines.Count).Select(i => TextJustification.ExpandLine(lines, i)));
	}

	[Fact]
	public void WidthTracksTheFrameAfterResizeWithoutChangingTheAuthoredMinimum()
	{
		var left = Box();
		var right = Box("second");
		left.TextBoxMinWidth = 70;
		right.TextBoxWidth = 244;
		var edit = new AnnotationTextEdit(Horizontal: 3);
		foreach (var item in new[] { left, right }) edit.Apply(item);
		Assert.Equal(135, left.WrapWidth);
		Assert.Equal(244, right.WrapWidth);
		left.TextBoxWidth = 194;
		Assert.Equal(194, left.WrapWidth);
		left.TextBoxWidth = 93;
		Assert.Equal(93, left.WrapWidth);
		left.TextBoxWidth = null;
		Assert.Equal(135, left.WrapWidth);
		left.TextAlignment = 0;
		Assert.Equal(70, left.TextBoxMinWidth);
		Assert.False(left.WrapText);
	}

	[Fact]
	public void CjkBreaksRespectPunctuationAndGapsKeepGraphemesTogether()
	{
		var lines = TextJustification.Wrap("一二三四，五六", 4, (_, _) => 1);
		Assert.Equal(["一二三", "四，五六"], lines.Select(a => a.Text));
		Assert.Equal([2, 4], TextJustification.Gaps("e\u0301😀X"));
		Assert.Empty(TextJustification.Gaps("👩‍💻"));
		var words = TextJustification.Wrap("a\u0301😀B", 1, (_, _) => 1);
		Assert.Equal(["a\u0301", "😀", "B"], words.Select(a => a.Text));
	}

	[Fact]
	public void OnlyEditableSelectionsContainingTextMayNudge()
	{
		var label = Box();
		var shape = new AnnotSpec { Type = "rect" };
		var image = new AnnotSpec { Type = "snapshot" };
		Assert.False(AnnotationTextSelection.TryNudge([], 1, 0, out _));
		Assert.False(AnnotationTextSelection.TryNudge([shape, image], 1, 0, out _));
		Assert.False(AnnotationTextSelection.TryNudge([label], 0, 0, out _));
		Assert.False(AnnotationTextSelection.TryNudge([label], double.NaN, 1, out _));
		shape.Locked = true;
		Assert.False(AnnotationTextSelection.TryNudge([shape, label], 1, 0, out _));
		label.Locked = true;
		Assert.False(AnnotationTextSelection.TryNudge([label], 1, 0, out _));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(90)]
	[InlineData(180)]
	[InlineData(270)]
	[InlineData(27)]
	public void InverseScreenDirectionMovesOnePointAtAnyZoom(int rotation)
	{
		foreach (var direction in new PdfPoint[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) })
		{
			var local = AnnotationPlacement.Rotate(direction, default, -rotation);
			Assert.True(AnnotationTextSelection.TryNudge([Box()], local.X * .25, local.Y * .25, out var step));
			var screen = AnnotationPlacement.Rotate(step, default, rotation);
			Assert.Equal(direction.X, screen.X, 8);
			Assert.Equal(direction.Y, screen.Y, 8);
		}
	}

	[Fact]
	public void DirectionNudgeKeepsCalloutAndGroupOffsetsAndUndoIsExact()
	{
		var label = Box();
		label.Callout = AnnotationCallout.Arrow;
		label.Pts.AddRange([new(30, 50), new(20, 61)]);
		var peer = new AnnotSpec { GroupId = label.GroupId, Type = "rect", Pts = [new(0, 0), new(8, 8)] };
		var targets = AnnotationGrouping.Expand([label, peer], [label]);
		Assert.Equal(2, targets.Count);
		Assert.True(AnnotationTextSelection.TryNudge(targets, 0, -64, out var delta));
		foreach (var item in targets)
		{
			var before = AnnotationGrouping.Geometry.Capture(item);
			before.Apply(item, delta.X, delta.Y);
			Assert.Equal(before.Points.Select(pt => pt.Offset(0, -1)), item.Pts);
			before.Apply(item);
			Assert.Equal(before.Points, item.Pts);
		}
	}
}
