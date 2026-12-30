// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer;
using Xunit;
using static PdfViewer.PdfExtractionSelection;

namespace PdfViewer.Tests;

public class PdfExtractionSelectionTests
{
	private static OutlineItem B(string title, int page, params OutlineItem[] children) =>
		new() { Title = title, Page = page - 1, Children = children.ToList() };

	private static ExtractionBookmark[] Standard() =>
		Bookmarks([B("建筑", 3, B("平面图", 4), B("立面图", 7)), B("结构", 9)], 12);

	[Theory]
	[InlineData("8，4-6,4", "8,4,5,6", 1)]
	[InlineData("8-6", "8,7,6", 0)]
	[InlineData(" 6-4， 4-8, 6,8,1", "6,5,4,7,8,1", 5)]
	[InlineData("1,1,1", "1", 2)]
	[InlineData("奇数", "1,3,5,7,9,11", 0)]
	[InlineData("偶数", "2,4,6,8,10,12", 0)]
	[InlineData("Odd", "1,3,5,7,9,11", 0)]
	[InlineData("全部", "1,2,3,4,5,6,7,8,9,10,11,12", 0)]
	public void RangeKeepsFirstOccurrence(string input, string expected, int duplicates)
	{
		var result = Parse(input, 12);
		Assert.Equal(expected, string.Join(",", result.Pages.Select(p => p + 1)));
		Assert.Equal(duplicates, result.Duplicates);
		Assert.Equal(result.Pages, Parse(ToRange(result.Pages), 12).Pages);
	}

	[Theory]
	[InlineData(" ")]
	[InlineData("0")]
	[InlineData("1-13")]
	[InlineData("12,,1")]
	[InlineData("12,")]
	[InlineData("3--1")]
	[InlineData("4-")]
	[InlineData("A-101")]
	[InlineData("1.2")]
	[InlineData("1,2,2147483648")]
	public void MalformedInputDoesNotFallBackToAllPages(string text)
		=> Assert.Throws<FormatException>(() => Parse(text, 12));

	[Fact]
	public void DoesNotChangeSplitSemantics()
	{
		Assert.Equal(12, PdfAssembly.ParsePages("", 12).Length);
		Assert.Equal(new[] { 4, 4 }, PdfAssembly.ParsePages("5,5", 12));
		Assert.Contains("15", Assert.Throws<FormatException>(() => Parse("8,15", 12)).Message);
		Assert.Contains("15", Assert.Throws<FormatException>(() => Parse("8,15", 12, true)).Message);
		Assert.Throws<FormatException>(() => Parse("even", 1));
		Assert.Throws<FormatException>(() => Parse("1-100001", 100001));
	}

	[Fact]
	public void CompleteTreeDefinesBoundaryEvenWhenASearchHidesTheOtherRows()
	{
		var rows = Standard();
		Assert.Equal("建筑 › 平面图", rows[1].Path);
		Assert.Equal("建筑 › 平面图", BookmarkPath(rows, 4));
		Assert.Equal("建筑 › 立面图", BookmarkPath(rows, 7));
		Assert.Equal("", BookmarkPath(rows, 0));
		Assert.Equal(new[] { 3 }, FromBookmarks([rows[1]], false).Pages);
		Assert.Equal(new[] { 3,4,5 }, FromBookmarks(rows.Where(b => b.Title == "平面图"), true).Pages);
		Assert.Equal(new[] { 6,7 }, FromBookmarks([rows[2]], true).Pages);
		Assert.Equal(new[] { 2,3 }, FromBookmarks([rows[1], rows[0]], false).Pages);
		var merged = FromBookmarks([rows[1], rows[0]], true);
		Assert.Equal(3, merged.Duplicates);
		Assert.Equal(new[] { 2,3,4,5,6,7 }, merged.Pages);
		Assert.True(rows[^1].ToEnd);
		Assert.Equal(new[] { 8,9,10,11 }, FromBookmarks([rows[^1]], true).Pages);
	}

	[Fact]
	public void SameReverseAndMissingBoundariesFailClosed()
	{
		foreach (int following in new[] {4,3,0,13})
		{
			var rows = Bookmarks([B("A", 4), B("B", following), B("C", 9)], 12);
			Assert.NotNull(rows[0].ChapterError);
			Assert.Throws<FormatException>(() => FromBookmarks([rows[0]], true));
			Assert.Equal(new[] {3}, FromBookmarks([rows[0]], false).Pages);
		}
		var clash = Bookmarks([B("A", 4, B("X", 9)), B("B", 8)], 12);
		Assert.All(clash.Take(2), r => Assert.NotNull(r.ChapterError));
		Assert.Throws<FormatException>(() => FromBookmarks([], true));
	}

	[Fact]
	public void NoActionsAreExecutedAndUntargetedParentsStillHaveChildren()
	{
		var link = B("url", 5);
		link.ActionType = "URI";
		var list = Bookmarks([B("目录", 0, B("一", 4), B("二", 6)), link, B("B", 8)], 12);
		Assert.NotNull(list[0].TargetError);
		Assert.Equal(new[] {3,4}, FromBookmarks([list[1]], true).Pages);
		Assert.NotNull(list[2].ChapterError);
		Assert.NotNull(list[3].TargetError);
		Assert.Throws<FormatException>(() => FromBookmarks([list[3]], false));
		var cycle = B("A", 1);
		cycle.Children.Add(cycle);
		Assert.Throws<FormatException>(() => Bookmarks([cycle], 12));
	}

	[Fact]
	public void LiteralLabelsHaveNoFallbackAndNoAutomaticTieBreak()
	{
		string[] labels = ["001","1","A-001","A-101","A-102","A-103","A-201","A-202","S-01","Ⅲ","D-01","D-01"];
		var rows = MatchLabels(labels, "001\r\n1\nⅢ\nD-01\nD-01\nA-101\n5\nA-\n");
		Assert.Equal(7, rows.Length);
		Assert.Equal(new[] {0}, rows[0].Pages);
		Assert.Equal(new[] {1}, rows[1].Pages);
		Assert.Equal(new[] {9}, rows[2].Pages);
		Assert.Equal(new[] {10,11}, rows[3].Pages);
		Assert.Equal(new[] {3}, rows[4].Pages);
		Assert.Empty(rows[5].Pages);
		Assert.Empty(rows[6].Pages);
		Assert.Empty(Assert.Single(MatchLabels(["",""], "1")).Pages);
		Assert.Empty(MatchLabels(labels, " \r\n"));
	}

	[Fact]
	public void SafeNamesForOnePageChapterAndArbitrarySelection()
	{
		Assert.Equal("图册_P004_A-101.pdf", SuggestName("图册.pdf", [3], ["","","","A-101"]));
		Assert.Equal("图册_建筑_P003-008.pdf", SuggestName("图册", [2,3,4,5,6,7], [], "建筑"));
		Assert.Equal("图册_提取4页.pdf", SuggestName("图册.PDF", [7,3,4,5], []));
		Assert.Equal("图册_P001.pdf", SuggestName("图册", [0], []));
		Assert.Equal("图册_P001_A_B_C.pdf", SuggestName("图册", [0], ["A:B/C"]));
	}
}
