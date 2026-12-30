// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Text;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfContentStreamTextTests
{
	[Fact]
	public void DistinctSubsetGlyphsFollowOriginalOccurrences()
	{
		Assert.Equal([12, 11, 13, 14],
			PdfContentEditing.MatchGlyphs("甲乙乙乙", [11, 12, 13, 14], "乙甲乙乙", false));
		Assert.Equal([11, 13, 14],
			PdfContentEditing.MatchGlyphs("甲乙丙丁", [11, 12, 13, 14], "甲丙丁", false));
	}

	[Fact]
	public void AmbiguousNewGlyphCannotBeGuessed()
	{
		var error = Assert.Throws<IOException>(() =>
			PdfContentEditing.MatchGlyphs("甲甲", [11, 12], "甲甲甲", false));
		Assert.Equal("LYPDF_EDIT_UNSAFE_REWRITE", error.Message);
		Assert.Throws<IOException>(() => PdfContentEditing.MatchGlyphs("甲乙", [11, 12], "甲丙", false));
	}

	[Theory]
	[InlineData("[(A) 11.354 (B)]", "AB", "BA", "[<42> 11.354 <41>]")]
	[InlineData("[<0011>4.489<00120013>4.508<0014>]", "甲乙乙乙", "乙甲乙乙", "[<0012>4.489<00110013>4.508<0014>]")]
	[InlineData("[(A) 11.354 (B)]", "AB", "AAB", "[<41> 11.354 <41> 11.354 <42>]")]
	[InlineData("[(A) 11.354 (B)]", "AB", "A", "[<41>]")]
	[InlineData("(A\\050B\\051)", "A(B)", "(AB)", "<28414229>")]
	[InlineData("(ABC)", "ABC", "A C", "<412043>")]
	public void RewritePreservesKerningAndStringBoundaries(string operand, string before, string after, string expected)
	{
		var bytes = Encoding.ASCII.GetBytes(operand);
		var parts = PdfContentEditing.TextOperators.Operands(bytes).ToArray();
		int width = before[0] > 127 ? 2 : 1;
		Assert.Equal(expected, Encoding.ASCII.GetString(
			PdfContentEditing.EncodeOperand(bytes, parts, width, before, after)));
	}

	[Fact]
	public void ImagePayloadAndStringsCannotIntroduceOperators()
	{
		ReadOnlySpan<byte> data =
			"% BT (fake) Tj ET\nBI /W 12 /H 1 /BPC 8 /CS /G ID \0 EI BT Tj \0\nEI\n/Tag << /A (Tj) >> BDC BT (x) Tj [(x)] TJ ET EMC"u8;
		var parser = new PdfContentEditing.TextOperators(data);
		int ordinal = 1;
		var result = parser.Find(ref ordinal);
		Assert.True(parser.InlineImage);
		Assert.NotNull(result);
		Assert.Equal("[(x)]", Encoding.ASCII.GetString(data[result.Value.Start..result.Value.End]));
	}

	[Theory]
	[InlineData("BI /W 1 /H 1 /BPC 8 /CS /G /F /AHx ID 00> EI BT (X) Tj ET")]
	[InlineData("BI /W 9 /H 1 /BPC 8 /CS /G ID a EI BT (X) Tj ET")]
	[InlineData("BT (X) Tj")]
	[InlineData("BT (X) ' ET")]
	[InlineData("BT [(X) 42 TJ ET")]
	public void UnsupportedOrIncompleteOperatorsAreRejected(string stream)
	{
		Assert.ThrowsAny<IOException>(() =>
		{
			var parser = new PdfContentEditing.TextOperators(Encoding.ASCII.GetBytes(stream));
			int ordinal = 0;
			parser.Find(ref ordinal);
		});
	}
}
