// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationMigrationTests
{
	private static readonly AnnotationPageFrame Sheet = new(new OcrPageFrame(0, 0, 600, 800, 0, 0, 600, 800, 0));
	private static AnnotSpec Mark(string id = "a") => new() { Id = id, Author = "甲", Note = "独立备注",
		IssueDescription = "净高不足", Pts = [new(300, 400), new(420, 475)] };

	[Fact]
	public void PageNumbersDoNotShiftPastMissingPages()
	{
		var pairs = AnnotationMigration.ByPage([3,1,0,1], 3);
		Assert.Equal([0,1,3], pairs.Select(p => p.Source).ToArray());
		Assert.Equal(1, pairs[1].Target);
		Assert.Null(pairs[2].Target);
		Assert.Equal(MigrationMatch.NoTarget, pairs[2].Match);
	}

	[Fact]
	public void DrawingNumberRequiresUniqueNumbersAcrossEntireDocument()
	{
		string[] source = ["A-01", "D", " A-02 ", "d", "", "X", "A-1"];
		string[] target = ["a-02", "A-01", "D", "X", "x"];
		var pairs = AnnotationMigration.ByNumber([0,1,2,4,5,6], source, target);
		Assert.Equal(1, pairs[0].Target);
		Assert.Equal(MigrationMatch.DuplicateSource, pairs[1].Match);
		Assert.Equal(0, pairs[2].Target);
		Assert.Equal(MigrationMatch.MissingNumber, pairs[3].Match);
		Assert.Equal(MigrationMatch.DuplicateTarget, pairs[4].Match);
		Assert.Equal(MigrationMatch.NoTarget, pairs[5].Match);
		Assert.All(pairs.Where(p => p.Match != MigrationMatch.Ready), p => Assert.Null(p.Target));
	}

	[Fact]
	public void CustomMappingAllowsNonSequentialRangesAndRepeatedSource()
	{
		var pairs = AnnotationMigration.Custom("2-4 = 5-7， 1→4\r\n1:2", 4, 7);
		Assert.Equal([1,2,3,0,0], pairs.Select(p => p.Source).ToArray());
		Assert.Equal([4,5,6,3,1], pairs.Select(p => p.Target!.Value).ToArray());
	}

	[Theory]
	[InlineData("")]
	[InlineData("0=1")]
	[InlineData("1=4")]
	[InlineData("4=1")]
	[InlineData("2-1=2-3")]
	[InlineData("1-2=1")]
	[InlineData("2=1,1-2=1-2")]
	[InlineData("1=1=2")]
	public void RefuseInvalidRangesBeforePreparingAnyCopy(string text) =>
		Assert.Throws<FormatException>(() => AnnotationMigration.Custom(text, 3, 3));

	[Fact]
	public void IndependentCopiesPreserveDiscussionDatesGroupAndLocks()
	{
		var first = Mark();
		first.GroupId = "g";
		first.Locked = true;
		var second = Mark("b");
		second.GroupId = "g";
		second.Author = "乙";
		var r1 = new AnnotSpec { Type = "reply", Id = "r1", ParentId = "a", Author = "丙",
			Created = new DateTime(2024,1,2,3,4,5), Text = "请核对", Pts = [new(300,400)] };
		var r2 = new AnnotSpec { Type = "reply", Id = "r2", ParentId = "r1", Author = "丁",
			Created = new DateTime(2025,2,3,4,5,6), Text = "已核对", Pts = [new(300,400)] };
		var other = Mark("other");
		var original = new Dictionary<int,List<AnnotSpec>> { [0] = [first, second, r1, r2, other] };
		var old = AnnotationSaveState.Capture(original);
		var rows = AnnotationMigration.Prepare(AnnotationMigration.Custom("1=1,1=2",1,2), original, [],
			new Dictionary<int,AnnotationPageFrame> { [0]=Sheet }, new Dictionary<int,AnnotationPageFrame>
			{ [0]=Sheet, [1]=new(new OcrPageFrame(0,0,800,600,0,0,800,600,1)) }, "group", "乙");
		Assert.True(old.Matches(original));
		Assert.False(rows[0].Copy!.Ids.Overlaps(rows[1].Copy!.Ids));
		foreach (var row in rows)
		{
			Assert.Equal((1,2,1), (row.Count,row.Replies,row.Skipped));
			var items = AnnotationClipboard.Decode(row.Copy!.Payload).Items;
			Assert.Equal(4, items.Count);
			Assert.NotEqual(first.GroupId, items[0].GroupId);
			Assert.Equal(items[0].GroupId, items[1].GroupId);
			Assert.True(items[0].Locked);
			Assert.Equal("净高不足", items[0].IssueText);
			Assert.Equal("独立备注", items[0].Note);
			Assert.Equal(items[0].Id, items[2].ParentId);
			Assert.Equal(items[2].Id, items[3].ParentId);
			Assert.Equal(original[0].Take(4).Select(a => (a.Created,a.Text,a.Author)), items.Select(a => (a.Created,a.Text,a.Author)));
		}
		var rotated = new AnnotationPageFrame(new OcrPageFrame(0,0,800,600,0,0,800,600,1));
		var moved = AnnotationClipboard.Decode(rows[1].Copy!.Payload).Items[0];
		var corners = first.Pts.Select(p => AnnotationPagePlacement.Map(p, Sheet, rotated)).ToArray();
		Assert.Equal(new PdfPoint(corners.Min(p => p.X), corners.Min(p => p.Y)), moved.Pts[0]);
		Assert.Equal(new PdfPoint(corners.Max(p => p.X), corners.Max(p => p.Y)), moved.Pts[1]);
		first.IssueDescription = "复核完成";
		Assert.False(old.Matches(original));
	}

	[Fact]
	public void SingleIssueReadsLegacyContentsAndCanBeClearedWithoutLosingNotes()
	{
		var shape = Mark("legacy");
		shape.IssueDescription = null;
		shape.Note = "核对轴线";
		Assert.Equal(shape.Note, shape.IssueText);
		shape.Text = shape.Note;
		Assert.Equal("核对轴线", shape.IssueText);
		shape.Text = "二层";
		Assert.Equal("二层 · 核对轴线", shape.IssueText);
		shape.IssueDescription = "已更改";
		Assert.Equal("已更改", shape.IssueText);
		shape.IssueDescription = "";
		var copy = AnnotationClipboard.Decode(AnnotationClipboard.Encode([shape])).Items.Single();
		Assert.Equal("", copy.IssueText);
		Assert.Equal("核对轴线", copy.Note);
	}

	[Theory]
	[InlineData(AnnotationCallout.None)]
	[InlineData(AnnotationCallout.Arrow)]
	[InlineData(AnnotationCallout.Cloud)]
	public void FreeTextIssueAlwaysFollowsVisibleTextAndKeepsNoteSeparate(AnnotationCallout kind)
	{
		var spec = new AnnotSpec { Type = "text", Callout = kind, Note = "内部备注", Text = "净宽？", Pts = [new(30,50),new(90,70)] };
		Assert.Equal(spec.Text, spec.IssueText);
		spec.Text = "净宽已复核";
		Assert.Equal(spec.Text, AnnotationClipboard.Decode(AnnotationClipboard.Encode([spec])).Items.Single().IssueText);
		spec.Text = "";
		Assert.Equal("",spec.IssueText);
	}

	[Fact]
	public void ExcludesExternalAndIncompleteGroupsAndDetectsOverflow()
	{
		var orphan = Mark("solo");
		orphan.GroupId = "incomplete";
		var output = AnnotationMigration.Prepare([new(0,0)],
			new Dictionary<int,List<AnnotSpec>> { [0]=[orphan, Mark()] },
			[new ExternalPdfAnnotation(0,2,5,new(0,0,20,20),"external","","",0)],
			new Dictionary<int,AnnotationPageFrame> { [0]=Sheet },
			new Dictionary<int,AnnotationPageFrame> { [0]=new(new OcrPageFrame(0,0,100,100,0,0,100,100,0)) });
		Assert.Equal(2,output[0].Skipped);
		Assert.Equal(1,output[0].Count);
		Assert.True(output[0].Outside);
	}

	[Fact]
	public void DefaultHatchIsStandardAndExistingFineWidthSurvives()
	{
		Assert.Equal(.8, HatchPatternOps.StandardWidth);
		foreach (FillStyles style in Enum.GetValues<FillStyles>())
			Assert.Equal(.8, new AnnotSpec { FillStyle = style }.FillLineWidth);
		var existing = Mark();
		existing.FillLineWidth = HatchPatternOps.FineWidth;
		Assert.Equal(.3,AnnotationClipboard.Decode(AnnotationClipboard.Encode([existing])).Items.Single().FillLineWidth);
	}
}
