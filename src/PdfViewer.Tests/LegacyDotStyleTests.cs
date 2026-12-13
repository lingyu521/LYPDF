using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class LegacyDotStyleTests
{
	[Theory]
	[InlineData(16, "Dots20", 20)]
	[InlineData(17, "Dots30", 30)]
	public void OldDotIdentifiersReadByNameAndNumberNormalizeToMedium(int id, string name, int percent)
	{
		var style = Enum.Parse<FillStyles>(name);
		Assert.Equal(id, (int)style);
		Assert.Equal(percent, HatchLibrary.LegacyDotPercent(style));
		Assert.Equal((FillStyles.Dots, (double?)0.5333), HatchLibrary.NormalizeLegacyFillStyle(style, 9.0));
		Assert.IsType<ObsoleteAttribute>(Attribute.GetCustomAttribute(typeof(FillStyles).GetField(name)!, typeof(ObsoleteAttribute)));
	}

	[Theory]
	[InlineData(10, FillStyles.Dots)]
	[InlineData(18, FillStyles.StandardDots10)]
	[InlineData(19, FillStyles.StandardDots20)]
	[InlineData(20, FillStyles.StandardDots30)]
	[InlineData(21, FillStyles.StandardBrick)]
	public void CurrentStyleAndScaleAreKept(int id, FillStyles style)
	{
		Assert.Equal(id, (int)style);
		Assert.Equal(0, HatchLibrary.LegacyDotPercent(style));
		Assert.Equal((style, (double?)1.25), HatchLibrary.NormalizeLegacyFillStyle(style, 1.25));
		Assert.Null(HatchLibrary.NormalizeLegacyFillStyle(style, null).Scale);
	}

	[Fact]
	public void RetiredDenseScaleCanBeReadButIsNotOffered()
	{
		var dense = Enum.Parse<DotDensity>("Dense");
		Assert.Equal(2, (int)dense);
		Assert.Equal(0.3333, HatchLibrary.DotDensityScale(dense));
		Assert.Equal(1.0, HatchLibrary.DotDensityScale(DotDensity.Sparse));
		Assert.Equal(0.5333, HatchLibrary.DotDensityScale(DotDensity.Medium));
		Assert.Equal(DotDensity.Medium, HatchLibrary.NearestDotDensity(HatchLibrary.LegacyDenseScale));
		Assert.False(HatchLibrary.IsDotDensityScale(HatchLibrary.LegacyDenseScale));
		Assert.Equal(1.0, HatchLibrary.DotDensityScale((DotDensity)99));
	}
}
