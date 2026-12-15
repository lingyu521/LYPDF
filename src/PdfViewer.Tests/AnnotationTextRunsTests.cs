using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public class AnnotationTextRunsTests
{
    [Fact]
    public void PartialStylesKeepUnformattedGapsAndClipUntrustedOffsets()
    {
        var spec = new AnnotSpec { Text = "楼栋 A12 北", FontFamily = "SimSun", FontSize = 16,
            TextRuns = [new(7, int.MaxValue, "KaiTi", 20), new(3, 3, "Arial", 12),
                new(-8, 5, "Invalid", 99), new(4, 1, "Invalid", 99)] };
        Assert.Equal(new TextFormatRun[] { new(0, 3, "SimSun", 16), new(3, 3, "Arial", 12),
            new(6, 1, "SimSun", 16), new(7, 1, "KaiTi", 20) }, AnnotationTextRuns.Expand(spec));
        Assert.Equal("SimSun", AnnotationTextRuns.Primary(spec).FontFamily);
    }

    [Fact]
    public void WholeRunOverridesStaleDefaultWithoutModifyingIt()
    {
        var spec = new AnnotSpec { Text = "注记", FontFamily = "SimHei", FontSize = 14,
            TextRuns = [new(0, 2, "KaiTi", 22)] };
        Assert.Equal(new TextFormatRun(0, 2, "KaiTi", 22), AnnotationTextRuns.Primary(spec));
        Assert.Equal("SimHei", spec.FontFamily);
        Assert.Equal(14, spec.FontSize);
    }

    [Fact]
    public void MissingIdeographAndSelectorStayTogetherInsideMixedText()
    {
        const string text = "AB楼北\uFE00A📝";
        var original = new TextFormatRun(1, 7, "Example", 17.39532);
        const ushort missing = ushort.MaxValue;
        var result = AnnotationTextRuns.SubstituteMissing(text, original,
            [1, 53, missing, missing, 2, missing, missing], "Fallback");
        Assert.Equal(new TextFormatRun[] { new(1, 2, "Example", 17.39532),
            new(3, 2, "Fallback", 17.39532), new(5, 3, "Example", 17.39532) }, result);
    }

    [Fact]
    public void EmptyCloudKeepsInsertionStyleWithoutSpuriousText()
    {
        var spec = new AnnotSpec { Type = "text", Callout = AnnotationCallout.Cloud,
            Text = "", FontFamily = "KaiTi", FontSize = 18, TextRuns = [new(0, 2, "Arial", 9)] };
        Assert.Empty(AnnotationTextRuns.Expand(spec));
        Assert.Equal(new TextFormatRun(0, 0, "KaiTi", 18), AnnotationTextRuns.Primary(spec));
    }
}
