// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfContentTextTests
{
	private static readonly PdfRect Page = new(0, 0, 100, 100);
	private static readonly PdfContentObject Label = new(4, PdfContentKind.Text, new(10, 10, 20, 10), "AB", 12);
	private static readonly PdfTextEditGeometry Wider = new("AC", [new(10, 20), new(24, 20), new(38, 20)],
		[new(10, 10, 12, 10), new(24, 10, 14, 10)], true);

	[Theory]
	[InlineData(0x20, false, PdfTextEditRestriction.None)]
	[InlineData(0x8bbe, false, PdfTextEditRestriction.None)]
	[InlineData(0x41, true, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0, false, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0x80, false, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0xd800, false, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0xe001, false, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0xfffd, false, PdfTextEditRestriction.UnicodeMapping)]
	[InlineData(0x20000, false, PdfTextEditRestriction.UnsupportedLayout)]
	public void RealGlyphAndMappingAreBothRequired(int value, bool error, PdfTextEditRestriction restriction)
	{
		Assert.Equal(restriction, PdfContentEditing.ClassifyCharacter((uint)value, error));
		Assert.Equal(restriction == PdfTextEditRestriction.None, (Label with { TextRestriction = restriction }).CanEditText);
		Assert.False((Label with { Kind = PdfContentKind.Path }).CanEditText);
		Assert.False((Label with { TextRestriction = PdfTextEditRestriction.Empty }).CanEditText);
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(2, false)]
	[InlineData(4, false)]
	[InlineData(8, true)]
	[InlineData(0x100, true)]
	[InlineData(0x200, false)]
	public void FullFontEmbeddingRequiresEditableOutlinesAndIntactPermissions(int flags, bool allowed)
	{
		byte[] data = new byte[38];
		data[1] = data[5] = 1;
		"OS/2"u8.CopyTo(data.AsSpan(12));
		data[23] = 28;
		data[27] = 10;
		BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(36), (ushort)flags);
		Assert.Equal(allowed, PdfContentEditing.AllowsEditableEmbedding(data));
		Assert.False(PdfContentEditing.AllowsEditableEmbedding(data.AsSpan(0, 37)));
		data[20] = 255;
		Assert.False(PdfContentEditing.AllowsEditableEmbedding(data));
	}

	[Theory]
	[InlineData("ROOM", "RO设计OM", 2, 2, 4)]
	[InlineData("RO设计OM", "ROOM", 2, 4, 2)]
	[InlineData("ABC ABC", "ABC XBC", 4, 5, 5)]
	[InlineData("中文", "中文", 2, 2, 2)]
	public void MapsUnchangedEndsAroundTheEditedRange(string oldText, string newText, int left, int oldEnd, int newEnd) =>
		Assert.Equal((left, oldEnd, newEnd), PdfContentEditing.EditMapping(oldText, newText));

	[Fact]
	public void NearbyCheckSkipsOriginalPartsOldInkAndDrawingFrame()
	{
		var other = Label with { Index = 7, Bounds = new(34, 14, 8, 12) };
		var part = other with { Index = 5 };
		var oldInk = other with { Index = 6, Bounds = new(11, 11, 5, 5) };
		var frame = new PdfContentObject(8, PdfContentKind.Path, Page);
		var source = Label with { TextParts = [Label, part] };
		Assert.Equal(PdfTextLayoutWarning.None,
			PdfContentEditing.CheckTextLayout(source, Wider, 12, Page, [Label, part, oldInk, frame]));
		Assert.Equal(PdfTextLayoutWarning.NearbyContent,
			PdfContentEditing.CheckTextLayout(source, Wider, 12, Page, [other]));
	}

	[Fact]
	public void FixedChecksTheRotatedLineAdvanceWhileExtendStillChecksPageBounds()
	{
		var source = Label with
		{
			TextPlacement = new(new(10, 10), new(0, 1), new(-1, 0), 20, 10),
			TextBlockWidth = 20, WidthMode = PdfTextWidthMode.Fixed
		};
		var geometry = Wider with { Lines = [new(0, 2, new(10, 10), new(10, 38))] };
		var crop = new PdfRect(0, 0, 32, 40);
		Assert.Equal(PdfTextLayoutWarning.ExceedsWidth | PdfTextLayoutWarning.OutsidePage,
			PdfContentEditing.CheckTextLayout(source, geometry, 12, crop, []));
		Assert.Equal(PdfTextLayoutWarning.OutsidePage,
			PdfContentEditing.CheckTextLayout(source with { WidthMode = PdfTextWidthMode.Extend }, geometry, 12, crop, []));
	}
}
