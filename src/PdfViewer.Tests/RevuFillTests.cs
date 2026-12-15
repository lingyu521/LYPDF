using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class RevuFillTests
{
    [Theory]
    [InlineData("rect")]
    [InlineData("ellipse")]
    [InlineData("polygon")]
    public void FullOpacityMultiplyPreservesBlackAndTintsWhiteAndColouredDrawingPixels(string type)
    {
        var fill = new AnnotSpec
        {
            Type = type, IsFillHighlight = true, FillColor = 0xFFFFFF00,
            FillStyle = FillStyles.Solid, FillOpacity = 1,
            Pts = [new(0, 0), new(3, 0), new(3, 1), new(0, 1)]
        };
        byte[] paper = [0, 0, 0, 255, 255, 255, 255, 255, 80, 110, 133, 255];
        byte[] expected = [0, 0, 0, 255, 0, 255, 255, 255, 0, 110, 133, 255];
        Assert.Equal(expected, MultiplyFillPixels.Compose(fill, paper, 3, 1, 0, 0, 3, 1, new(.5, .5, 1, 0, 0, 1), 1));
    }

    [Fact]
    public void HatchGapsRemainTransparentAndTheOpacitySliderOnlyAppliesOnce()
    {
        var fill = new AnnotSpec { Type = "rect", FillOpacity = .5, Pts = [new(0, 0), new(2, 1)] };
        var hatch = new MultiplyPatternPixels([0, 0, 255, 255, 0, 0, 0, 0], 2, 1, 0, 0, 1);
        byte[] paper = [255, 255, 255, 255, 200, 210, 220, 255];
        byte[] expected = [0, 0, 128, 128, 0, 0, 0, 0];
        var map = new MultiplyPixelMap(.5, .5, 1, 0, 0, 1);
        Assert.Equal(expected, MultiplyFillPixels.Compose(fill, paper, 2, 1, 0, 0, 2, 1, map, 1, hatch));
        fill.FillOpacity = 0;
        Assert.Null(MultiplyFillPixels.Compose(fill, paper, 2, 1, 0, 0, 2, 1, map, 1, hatch));
    }
}
