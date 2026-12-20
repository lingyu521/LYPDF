// SPDX-License-Identifier: GPL-3.0-only
using System;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class RevuCalloutBaselineTests
{
    private static AnnotSpec Box(int rotation = 0) => new()
    {
        Type = "text", Text = "A\n中文", FontSize = 24, TextFrame = true, Thickness = 2,
        TextBoxMinWidth = 164, TextBoxMinHeight = 72, TextWrapLineScale = 1.15,
        Pts = [new PdfPoint(100, 100), new PdfPoint(264, 172)], Rotation = rotation
    };

    private static string Appearance(string cm = "1 0 0 1", int left = 100, int top = 700) =>
        FormattableString.Invariant($@"q {cm} 0 0 cm 1 1 1 rg 1 0 0 RG 2 w 40 50 m 80 70 l S 2 w {left+1} {top-71} 162 70 re B BT 1 0 0 rg /Test 24 Tf 1 0 0 1 {left+4} {top-23.25} Tm (A) Tj 1 0 0 1 {left+4} {top-50.85} Tm (\116\055\145\207) Tj ET Q ");

    [Theory]
    [InlineData(0, "1 0 0 1", 100, 700)]
    [InlineData(-90, "0 1 -1 0", 700, -100)]
    [InlineData(-180, "-1 0 0 -1", -100, -700)]
    [InlineData(-270, "0 -1 1 0", -700, 100)]
    public void BaselineIsRelativeToTheOuterFrame(int rotation, string cm, int left, int top)
    {
        var ap = Appearance(cm, left, top);
        var box = Box(rotation);
        Assert.Equal(23.25, RevuCalloutBaseline.Parse(box, 800, [0, 2], ap));
        box.Text = "A中文";
        Assert.Equal(23.25, RevuCalloutBaseline.Parse(box, 800, [0, 1], ap));
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, 2], ap));
    }

    [Theory]
    [InlineData("24 Tf", "19 Tf")]
    [InlineData("649.15 Tm", "647 Tm")]
    [InlineData("162 70 re", "163 70 re")]
    [InlineData("1 0 0 1 0 0 cm", "0 1 -1 0 0 0 cm")]
    [InlineData("1 0 0 1 104", "2 0 0 2 104")]
    [InlineData("(A)", "(B)")]
    [InlineData("ET Q", "2 Ts ET Q")]
    [InlineData("ET Q", "ET Q 0 0 m")]
    [InlineData("676.75 Tm", "NaN Tm")]
    public void StaleOrIncompatibleAppearanceFallsBack(string before, string after)
    {
        var ap = Appearance();
        Assert.Contains(before, ap);
        Assert.Null(RevuCalloutBaseline.Parse(Box(), 800, [0, 2], ap.Replace(before, after)));
    }

    [Fact]
    public void SingleLineDoesNotRequireSoftBreaksOrSubpixelRoundingChanges()
    {
        var box = Box();
        box.Text = "A";
        var ap = Appearance();
        ap = ap[..ap.IndexOf("1 0 0 1 104 649", StringComparison.Ordinal)] + "ET Q";
        Assert.Equal(23.25, RevuCalloutBaseline.Parse(box, 800, [0], ap));
        Assert.Equal(0, RevuCalloutBaseline.Fit(box, .009, [[new(3, 6)]]));
    }

    [Fact]
    public void TrailingParagraphKeepsItsBreakWithoutRequiringAnEmptyPaintOperation()
    {
        var box = Box();
        box.Text = "A\n中文\n";
        var ap = Appearance().Replace("ET Q", "/Other 24 Tf ET Q");
        Assert.Equal(23.25, RevuCalloutBaseline.Parse(box, 800, [0, 2, 5], ap));
        Assert.Equal("A\n中文\n", box.Text);
        box.Text += "B";
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, 2, 5], ap));
    }

    [Fact]
    public void SubstitutedGlyphsMustFitInsideBothRulesAndWithinTheCorrectionLimit()
    {
        var box = Box();
        Assert.Equal(-4, RevuCalloutBaseline.Fit(box, -4, [[new(3, 6), new(10, 70)]]));
        Assert.Equal(0, RevuCalloutBaseline.Fit(box, -4, [[new(3, 4), new(10, 70)]]));
        Assert.Equal(0, RevuCalloutBaseline.Fit(box, 2, [[new(3, 7), new(10, 70)]]));
        Assert.Equal(0, RevuCalloutBaseline.Fit(box, 9, [[new(3, 9), new(10, 25)]]));
        Assert.Equal(0, RevuCalloutBaseline.Fit(box, double.NaN, [[new(3, 5)]]));
    }

    [Fact]
    public void UnrelatedLayoutAndInvalidOffsetsDoNotOverrideTheGeneratedText()
    {
        var box = Box();
        string ap = Appearance();
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [], ap));
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, int.MaxValue], ap));
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0], ap));
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, 2], ap + new string(' ', 16384)));
        box.TextVerticalAlignment = 1;
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, 2], ap));
        box.TextVerticalAlignment = 0;
        box.Text = "A\n文字";
        Assert.Null(RevuCalloutBaseline.Parse(box, 800, [0, 2], ap));
    }
}
