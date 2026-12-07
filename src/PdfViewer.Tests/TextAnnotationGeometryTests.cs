using System.Text.Json;
using PdfViewer;
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public class TextAnnotationGeometryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AutomaticFrameRetainsItsNaturalSizeAndGlyphAnchor(int alignment)
    {
        AnnotSpec spec = CreateText();
        PdfPoint glyph = spec.Pts[0];
        spec.TextAlignment = spec.TextVerticalAlignment = alignment;
        TextAnnotationGeometry.PlaceFrameAtGlyphOrigin(spec, glyph);

        Assert.Equal(100, TextAnnotationGeometry.FrameWidth(spec));
        Assert.Equal(24, TextAnnotationGeometry.FrameHeight(spec));
        Assert.Equal(0, TextAnnotationGeometry.HorizontalOffset(spec));
        Assert.Equal(0, TextAnnotationGeometry.VerticalOffset(spec));
        Assert.Equal(glyph, spec.Pts[0]);
        Assert.Equal(new PdfPoint(glyph.X + 100, glyph.Y + 24), spec.Pts[1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(270)]
    public void FramePlacementFromAGlyphOriginUsesTheFrameLocalAxes(int rotation)
    {
        AnnotSpec spec = CreateText();
        PdfPoint glyph = spec.Pts[0];
        spec.Rotation = rotation;
        spec.TextBoxMinWidth = 164;
        spec.TextBoxMinHeight = 100;
        foreach (int alignment in new[] { 0, 1, 2, 1, 0 })
        {
            spec.TextAlignment = spec.TextVerticalAlignment = alignment;
            TextAnnotationGeometry.PlaceFrameAtGlyphOrigin(spec, glyph);
            PdfPoint expected = AnnotationPlacement.Rotate(
                new PdfPoint(glyph.X - 32 * alignment, glyph.Y - 38 * alignment), glyph, rotation);
            AssertPoint(expected, spec.Pts[0]);
            AssertPoint(glyph, TextAnnotationGeometry.GlyphOrigin(spec));
            AssertPoint(TextAnnotationGeometry.Frame(spec)[2], spec.Pts[1]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(270)]
    public void AlignmentMovesGlyphsInsideTheSameFrameOnBothAxes(int rotation)
    {
        AnnotSpec spec = CreateText();
        PdfPoint origin = spec.Pts[0];
        spec.Rotation = rotation;
        spec.TextBoxWidth = 164;
        spec.TextBoxHeight = 100;
        TextAnnotationGeometry.PlaceFrameAtOrigin(spec, origin);
        var frame = TextAnnotationGeometry.Frame(spec);

        foreach (int alignment in new[] { 0, 1, 2, 1, 0 })
        {
            spec.TextAlignment = spec.TextVerticalAlignment = alignment;
            Assert.Equal(frame, TextAnnotationGeometry.Frame(spec));
            var glyph = AnnotationPlacement.Rotate(origin.Offset(32 * alignment, 38 * alignment), origin, rotation);
            AssertPoint(glyph, TextAnnotationGeometry.GlyphOrigin(spec));
            AssertPoint(frame[2], spec.Pts[1]);
        }
    }

    [Fact]
    public void MissingNaturalMetricsKeepPriorLineBoxAndHorizontalOrigin()
    {
        const string oldSpec = """
            {"Type":"text","Text":"old","FontSize":20,"TextBoxWidth":100,"TextBoxMinHeight":120,
             "TextBoxHeight":120,"TextAlignment":1,"TextVerticalAlignment":2,"Pts":[{"X":10,"Y":20},{"X":110,"Y":140}]}
            """;
        AnnotSpec spec = JsonSerializer.Deserialize<AnnotSpec>(oldSpec, AnnotPdfReader.JsonOptions)!;
        Assert.Null(spec.TextContentHeight);
        Assert.Equal(32, TextAnnotationGeometry.ContentHeight(spec));
        AssertPoint(new PdfPoint(10, 108), TextAnnotationGeometry.GlyphOrigin(spec));
    }

    [Fact]
    public void NewMetricsSurviveSerializationAndPageUnitChanges()
    {
        AnnotSpec spec = CreateText();
        spec.TextBoxWidth = spec.TextBoxMinWidth = 150;
        spec.TextBoxMinHeight = spec.TextBoxHeight = 120;
        spec.TextVerticalAlignment = spec.TextAlignment = 1;
        TextAnnotationGeometry.PlaceFrameAtGlyphOrigin(spec, spec.Pts[0]);
        string json = JsonSerializer.Serialize(spec, AnnotPdfReader.JsonOptions);
        AnnotSpec copy = JsonSerializer.Deserialize<AnnotSpec>(json, AnnotPdfReader.JsonOptions)!;
        PdfPoint glyph = TextAnnotationGeometry.GlyphOrigin(spec);
        AssertPoint(glyph, TextAnnotationGeometry.GlyphOrigin(copy));

        OcrPageFrame page = new(0, 0, 600, 800, 0, 0, 600, 800, 0);
        AnnotationPageFrame source = new(page, 2.0);
        AnnotationPageFrame target = new(page, 1.0);
        AnnotationPagePlacement.Apply(copy, source, target);
        Assert.Equal(200, TextAnnotationGeometry.ContentWidth(copy));
        Assert.Equal(48, TextAnnotationGeometry.ContentHeight(copy));
        Assert.Equal(300, copy.TextBoxMinWidth);
        Assert.Equal(240, copy.TextBoxMinHeight);
        AssertPoint(AnnotationPagePlacement.Map(glyph, source, target), TextAnnotationGeometry.GlyphOrigin(copy));
    }

    private static void AssertPoint(PdfPoint expected, PdfPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 8);
        Assert.Equal(expected.Y, actual.Y, 8);
    }

    private static AnnotSpec CreateText() => new()
    {
        Type = "text", Text = "A line", FontSize = 16,
        Pts = [new PdfPoint(160, 40)],
        TextContentWidth = 100, TextContentHeight = 24, TextBoxWidth = 100, TextBoxHeight = 24
    };
}
