using PdfViewer;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public class DrawingFieldTextTests
{
    [Theory]
    [InlineData("", "_")]
    [InlineData("{drawingNumber}", "_")]
    [InlineData("{drawingNumber}_{drawingTitle}", "_")]
    [InlineData("{drawingNumber}-{drawingTitle}", "-")]
    [InlineData("{drawingNumber}{drawingTitle}", "")]
    [InlineData("{drawingNumber} / {drawingTitle}", " / ")]
    public void NameCombination_DefaultUnderscorePreservesExplicitSeparators(string format, string expected)
    {
        Assert.True(DrawingBookmarkFormat.TryDecompose(format, out var fields, out var separator));
        Assert.Equal(expected, separator);
        Assert.Equal(format, DrawingBookmarkFormat.Compose(fields, separator));
    }

    [Theory]
    [InlineData(" A - 001 _ 02 ", "A-001_02")]
    [InlineData("T　J\t-\u00a001\n_ 02", "TJ-01_02")]
    [InlineData("B-02_001", "B-02_001")]
    [InlineData(" A - 01 （2） ", "A-01(2)")]
    [InlineData("　 ", "")]
    public void NormalizeRecognizedValue_DrawingNumber_RemovesWhitespace(string input, string expected)
    {
        Assert.Equal(expected, DrawingFieldText.NormalizeRecognizedValue("drawingNumber", input));
    }

    [Fact]
    public void ExtractDrawingNumber_PlacesDetachedUnderscoreBetweenNeighbors()
    {
        PdfCharInfo[] glyphs =
        [
            new(15, 23, 50, 65, 'A'),
            new(28, 35, 59, 61, '-'),
            new(40, 46, 50, 65, '0'),
            new(50, 56, 50, 65, '1'),
            new(60, 66, 50, 65, '0'),
            new(69, 75, 46, 47, '_'),
            new(79, 87, 50, 65, 'B')
        ];
        string text = RegionBookmarkText.Extract(glyphs, 100, new PdfRect(0, 25, 100, 38),
            alignDrawingNumberUnderscores: true);
        Assert.Equal("A-010_B", DrawingFieldText.NormalizeRecognizedValue("drawingNumber", text));
    }

    [Fact]
    public void HasOverprintedGlyphs_DetectsTwoDistinctOverprintedPositions()
    {
        PdfCharInfo[] glyphs =
        [
            new(10, 16, 50, 60, '楼'),
            new(10.24, 16.24, 49.76, 59.76, '楼'),
            new(20, 26, 50, 60, '层'),
            new(20.24, 26.24, 49.76, 59.76, '层')
        ];
        Assert.True(HasOverprintedGlyphs(glyphs));
        Assert.False(HasOverprintedGlyphs(glyphs, userUnit: 2));
    }

    [Fact]
    public void HasOverprintedGlyphs_TriplicateAtOnePositionIsNotTwoPositions()
    {
        PdfCharInfo[] glyphs =
        [
            new(10, 16, 50, 60, '楼'),
            new(10.15, 16.15, 49.85, 59.85, '楼'),
            new(10.24, 16.24, 49.76, 59.76, '楼'),
            new(20, 26, 50, 60, '层')
        ];
        Assert.False(HasOverprintedGlyphs(glyphs));
    }

    [Fact]
    public void HasOverprintedGlyphs_RepeatedAdjacentLettersStayDistinct()
    {
        PdfCharInfo[] glyphs =
        [
            new(10, 16, 50, 60, 'A'),
            new(16.5, 22.5, 50, 60, 'A'),
            new(23, 29, 50, 60, 'A'),
            new(29.5, 35.5, 50, 60, 'A')
        ];
        Assert.False(HasOverprintedGlyphs(glyphs));
    }

    private static bool HasOverprintedGlyphs(PdfCharInfo[] glyphs, double userUnit = 1) =>
        new PdfTextSnapshot(0, glyphs, 0, 100).HasOverprintedGlyphs(new PdfRect(0, 30, 50, 35),
            new OcrPageFrame(0, 0, 100, 100, 0, 0, 100, 100, 0), userUnit);

    [Theory]
    [InlineData("drawingTitle", "Level - 01 _ Plan", "Level - 01 _ Plan")]
    [InlineData("drawingTitle", "楼梯详图（A 区）【消防】", "楼梯详图(A 区)【消防】")]
    [InlineData("buildingName", "办公楼（一期)", "办公楼(一期)")]
    [InlineData("revision", " I ", "I")]
    [InlineData("revision", " 1 ", "1")]
    [InlineData("revision", " 01 ", "01")]
    [InlineData("revision", "I1", "I1")]
    [InlineData("revision", "i", "i")]
    [InlineData("revision", "  ", "")]
    public void NormalizeRecognizedValue_OtherFields_UseTheirOwnRules(string key, string input, string expected)
    {
        Assert.Equal(expected, DrawingFieldText.NormalizeRecognizedValue(key, input));
    }

    [Theory]
    [InlineData("楼梯详图（\n二期\n）")]
    [InlineData("楼梯详图(\n二期\n)")]
    public void NormalizeRecognizedValue_WrappedParentheses_UsesTheSameSpacing(string input)
    {
        string joined = DrawingFieldText.JoinWrappedLines(input);
        Assert.Equal("楼梯详图(二期)", DrawingFieldText.NormalizeRecognizedValue("drawingTitle", joined));
    }

    [Fact]
    public void SameRecognizedText_IgnoresRoundParenthesisWidth()
    {
        Assert.True(DrawingFieldText.SameRecognizedText("A-01（北区）", "A-01(北区)"));
        Assert.False(DrawingFieldText.SameRecognizedText("A-01（北区）", "A-01(南区)"));
    }
}
