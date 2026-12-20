using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class RevuFillTests
{
    [Fact]
    public void ExternalEllipseEditsRequireTheOriginalRevuGroupAndMemberIdentity()
    {
        const string id = "ABCDEFGHIJKLMNOP";
        const string group = "Revu:" + id;
        var oval = new AnnotSpec { Id = id, Type = "ellipse", GroupId = group, FillStyle = FillStyles.Solid };
        Assert.True(RevuMarkupInterop.MatchesRevisedOval(oval, id, group));
        Assert.False(RevuMarkupInterop.MatchesRevisedOval(oval, id, null));
        Assert.False(RevuMarkupInterop.MatchesRevisedOval(oval, "PONMLKJIHGFEDCBA", group));
        oval.Locked = true;
        Assert.False(RevuMarkupInterop.MatchesRevisedOval(oval, id, group));
        oval.Locked = false;
        oval.Rotation = 90;
        Assert.False(RevuMarkupInterop.MatchesRevisedOval(oval, id, group));
        oval.Rotation = 0;
        oval.Type = "rect";
        Assert.False(RevuMarkupInterop.MatchesRevisedOval(oval, id, group));
    }

    [Theory]
    [InlineData("Multiply", false, true)]
    [InlineData("Normal", true, false)]
    [InlineData("", true, true)]
    [InlineData("", false, false)]
    [InlineData("Screen", false, false)]
    public void ExplicitRevuBlendOverridesStaleLocalFillState(string blend, bool saved, bool expected)
    {
        Assert.Equal(expected, SharedMarkupFields.FillHighlight(blend, saved));
    }

    [Theory]
    [InlineData("Multiply", "/R0 gs /MWFOForm Do ", true)]
    [InlineData("Normal", "0 0 0 RG 2 w 1 .8 0 rg 4 5 21 10 re B", true)]
    [InlineData("", "/BBGS gs 0 0 1 RG 1 w 1 1 0 rg 0 0 m 1 2 l 2 1 l b ", true)]
    [InlineData("Multiply", "/R0 gs /MWFOForm Do /Other Do", false)]
    [InlineData("", "/R0 gs /MWFOForm Do", false)]
    [InlineData("Screen", "/R0 gs /MWFOForm Do", false)]
    [InlineData("Normal", "0 0 0 RG 1 w 0 0 10 20 re S", false)]
    public void RevuRedrawOnlyAcceptsTheKnownHighlightOrOneFilledPath(string mode, string appearance, bool expected)
    {
        Assert.Equal(expected, BluebeamShapeInterop.IsRevuFillAppearance(mode, appearance));
    }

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
