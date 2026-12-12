using System.Xml.Linq;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfHatchCellTests
{
	[Fact]
	public void GeometryIdentitySurvivesRecolorAndChangesWhenTheMotifChanges()
	{
		var first = PdfHatchCell.Parse("1 0 0 RG 1 w 0 3 m 8 7 l S", 8, 8)!;
		var recolored = PdfHatchCell.Parse(PdfHatchCell.Paint(first.Operators, 0xff0000ff), 8, 8)!;
		var different = PdfHatchCell.Parse("1 0 0 RG 1 w 0 3 m 8 6 l S", 8, 8)!;
		Assert.Equal(first.Identity, recolored.Identity);
		Assert.Equal(0xff0000ffu, recolored.Color);
		Assert.NotEqual(first.Identity, different.Identity);
		Assert.IsType<HatchLine>(Assert.Single(first.Elements));
	}

	[Fact]
	public void OnlyMatchingFullTileBackgroundIsSeparatedFromTheEditableHatch()
	{
		const uint yellow = 0xffffff00u;
		const string redHatch = "1 0 0 RG 1 w 0 3 m 8 7 l S";
		string combined = PdfHatchCell.WithBackground(redHatch, yellow, 8, 8);
		var foreground = PdfHatchCell.Parse(combined, 8, 8, yellow);
		Assert.NotNull(foreground);
		Assert.Equal(PdfHatchCell.Parse(redHatch, 8, 8)!.Identity, foreground.Identity);
		Assert.Equal(0xffff0000u, foreground.Color);
		Assert.Null(PdfHatchCell.Parse(combined, 8, 8, 0xff0000ffu));
		Assert.Null(PdfHatchCell.Parse(PdfHatchCell.WithBackground(redHatch, yellow, 7, 8), 8, 8, yellow));
	}

	[Theory]
	[InlineData("/Other Do 1 w 0 3 m 8 7 l S")]
	[InlineData("0 0 m 8 8 l S 0 0 1 RG 1 0 m 8 7 l S")]
	[InlineData("0 0 m 4000 8 l S")]
	[InlineData("1 0 0 rg 0 0 m 1 1 2 2 8 7 c 8 0 l f")]
	[InlineData("1 0 0 rg 0 0 8 8 re 2 2 4 4 re f*")]
	public void AppearanceOnlyTilesCannotBecomeEditable(string operators) =>
		Assert.Null(PdfHatchCell.Parse(operators, 8, 8));

	[Fact]
	public void RevuExportIncludesEveryLocalPresetAndLeavesAmbiguousNamesInThePdf()
	{
		var a = Imported("Common Name", "1 w 0 2 m 8 6 l S");
		var b = Imported("Common Name", "1 w 0 5 m 8 6 l S");
		var c = Imported("Other Name", "1 w 0 2 m 8 6 l S");
		var (data, omitted) = RevuHatchSet.Create([a, b, c]);
		var hatches = XDocument.Load(new MemoryStream(data)).Root!.Elements("Hatch").ToArray();
		Assert.Equal(1, omitted);
		Assert.Equal(6, hatches.Length);
		foreach (var style in BluebeamHatchInterop.LypdfStyles)
			Assert.Single(hatches, hatch => ((string?)hatch.Attribute("Name"))!.StartsWith($"LYPDF {style} "));
		Assert.Single(hatches, hatch => (string?)hatch.Attribute("Name") == "Other Name");
		Assert.DoesNotContain(hatches, hatch => (string?)hatch.Attribute("Name") == "Common Name");
	}

	private static AnnotSpec Imported(string name, string operators) => new()
	{
		Pts = [new(1, 1), new(40, 40)],
		ExternalPattern = new HatchPattern { Name = name, TileW = 8, TileH = 8, PdfCell = operators }
	};
}
