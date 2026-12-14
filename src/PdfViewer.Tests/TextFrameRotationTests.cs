// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class TextFrameRotationTests
{
    private static AnnotSpec Text() => new()
    {
        Type = "text", Text = "Sample", Pts = [new(30, 40), new(130, 60)],
        TextOutline = [[new(1, 0), new(0, 1)]]
    };

    [Theory]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    [InlineData(22.75, 22.75)]
    public void LegacyFrameKeepsCenterAndReturnsToOriginalWithoutDrift(double input, double expected)
    {
        var text = Text();
        var initial = new TextFrameRotation(text);
        var outline = text.TextOutline;
        var points = text.Pts.ToArray();
        for (int i = 0; i < 250; i++)
            initial.RotateTo(text, i);
        initial.RotateTo(text, input);
        Assert.Equal(expected, text.Rotation);
        Assert.Equal(100, TextAnnotationGeometry.FrameWidth(text));
        Assert.Equal(20, TextAnnotationGeometry.FrameHeight(text));
        Assert.Equal(80, new TextFrameRotation(text).Center.X, 8);
        Assert.Equal(50, new TextFrameRotation(text).Center.Y, 8);
        Assert.Equal(Math.Cos(input * Math.PI / 180), text.TextOutline![0][0].X, 9);
        Assert.Equal(Math.Sin(input * Math.PI / 180), text.TextOutline[0][0].Y, 9);
        initial.Restore(text);
        Assert.Same(outline, text.TextOutline);
        Assert.Equal(points, text.Pts);
        Assert.Null(text.TextBoxWidth);
        Assert.Equal(0, text.TextBoxHeight);
    }

    [Fact]
    public void DragAcrossZeroSnapsAbsoluteAngleAndIgnoresCenter()
    {
        var text = Text();
        new TextFrameRotation(text).RotateTo(text, 330);
        var pose = new TextFrameRotation(text);
        var start = pose.Center.Offset(-10, 0);
        var end = AnnotationPlacement.Rotate(start, pose.Center, 76);
        pose.Drag(text, start, end, false);
        Assert.Equal(46, text.Rotation);
        pose.Drag(text, start, end, true);
        Assert.Equal(45, text.Rotation);
        pose.Drag(text, start, pose.Center, false);
        Assert.Equal(45, text.Rotation);
        pose.RotateTo(text, double.NaN);
        Assert.Equal(45, text.Rotation);
        pose.RotateTo(text, -30);
        Assert.Equal(330, text.Rotation);
    }
}
