using System.Text.Json;
using System.Linq;
using PdfViewer;
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public class TextAnnotationGeometryTests
{
    [Theory]
    [InlineData(10, 15)]
    [InlineData(14, 21)]
    [InlineData(15, 23)]
    [InlineData(13.5, 20)]
    [InlineData(24, 36)]
    public void NewMinimumHeightFollowsFontAndRoundsToWholePoints(double size, double expected)
    {
        var text = new AnnotSpec { Type = "text", FontSize = size };
        TextAnnotationGeometry.InitializeMinimumHeight(text, null);
        Assert.True(text.TextBoxMinHeightFollowsFont);
        Assert.Equal(expected, text.TextBoxMinHeight);
        var loaded = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(text))!;
        Assert.True(loaded.TextBoxMinHeightFollowsFont);
        Assert.Equal(expected, loaded.TextBoxMinHeight);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(37.5)]
    public void ExplicitMinimumHeightDoesNotEnableFontTracking(double height)
    {
        var text = new AnnotSpec { Type = "text", FontSize = 14 };
        TextAnnotationGeometry.InitializeMinimumHeight(text, height);
        Assert.False(text.TextBoxMinHeightFollowsFont);
        Assert.Equal(height, text.TextBoxMinHeight);
        Assert.DoesNotContain(nameof(text.TextBoxMinHeightFollowsFont), JsonSerializer.Serialize(text));
        var legacy = JsonSerializer.Deserialize<AnnotSpec>("""{"Type":"text","FontSize":14,"TextBoxMinHeight":21}""")!;
        Assert.False(legacy.TextBoxMinHeightFollowsFont);
    }

    [Fact]
    public void MinimumUsesLargestActualRunEvenWhenBaseSizeIsStale()
    {
        TextFormatRun[] runs = [new(0, 1, "Arial", 9), new(1, 2, "SimHei", 15)];
        Assert.Equal(23, TextAnnotationGeometry.DefaultMinHeight(24, runs));
        Assert.Equal(23, TextAnnotationGeometry.DefaultMinHeight(10, runs));
    }

    [Theory]
    [InlineData("1 0 0 1 0 0", "A42", "A42", "B")]
    [InlineData("0 1 -1 0 0 0", @"\0003\0001\0004\0000", "3140", "f")]
    [InlineData("-1 0 0 -1 0 0", @"A\(2\)", "A(2)", "B")]
    public void GroupLabelRequiresOneMatchingLiteralAndNoOtherPainting(string matrix, string literal, string text, string op)
    {
        var ap = $@"q {matrix} cm 1 1 1 rg 0 0 0 RG 1 w 10 10 40 18 re {op}
            BT 0 0 0 rg /Label-1 12 Tf 1 0 0 1 12 14 Tm ({literal}) Tj ET Q ";
        Assert.True(RevuGroupFlattening.Matches(ap, text));
        Assert.False(RevuGroupFlattening.Matches(ap, text + "x"));
        Assert.False(RevuGroupFlattening.Matches(ap, text + "\n"));
        Assert.False(RevuGroupFlattening.Matches(ap + " /Other Do", text));
        Assert.False(RevuGroupFlattening.Matches(ap.Replace("BT", "/GS gs BT"), text));
        Assert.False(RevuGroupFlattening.Matches(ap.Replace("ET", "(X) Tj ET"), text));
        Assert.False(RevuGroupFlattening.Matches(ap, null));
    }

    [Fact]
    public void GroupOvalRequiresOneClosedFourCurvePath()
    {
        const string ap = @"0 0 0 RG 2.9 w 1 1 1 rg 10 0 m 16 0 20 4 20 10 c 20 16 16 20 10 20 c
            4 20 0 16 0 10 c 0 4 4 0 10 0 c h B";
        Assert.True(RevuGroupFlattening.Matches(ap, null));
        Assert.False(RevuGroupFlattening.Matches(ap.Replace("h B", "S"), null));
        Assert.False(RevuGroupFlattening.Matches("0 0 30 30 re W n " + ap, null));
        Assert.False(RevuGroupFlattening.Matches(ap, "42"));
    }

    [Fact]
    public void ImportedSoftBreaksPreserveParagraphsAndInvalidateOnReflow()
    {
        var box = new AnnotSpec { Type = "text", Text = "A(B)\n\nCDEF", TextBoxMinWidth = 78,
            TextWrapLineScale = 1.15, FontSize = 18, FontFamily = "Arial" };
        const string ap = @"BT 1 0 0 1 0 90 Tm (A\() Tj 1 0 0 1 24 90 Tm (B\)) Tj
            1 0 0 1 0 40 Tm (C\104) Tj 1 0 0 1 0 20 Tm (EF) Tj ET";
        box.ImportedLayout = RevuTextLayout.Parse(box, ap);
        Assert.Equal(new[] { 8 }, box.ImportedLayout!.Starts);
        var read = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(box))!;
        Assert.Equal(box.Text, read.Text);
        var hint = read.ImportedLayout!;
        Assert.True(hint.Matches(read));
        read.TextRuns = [new TextFormatRun(0, 2, "Arial", 18)];
        Assert.True(hint.Matches(read));
        read.TextRuns = [new TextFormatRun(0, 2, "Arial", 21)];
        Assert.False(hint.Matches(read));
        read.TextRuns = null;
        read.TextBoxMinWidth++;
        Assert.False(hint.Matches(read));
        read.TextBoxMinWidth--;
        read.FontFamily = "KaiTi";
        Assert.False(hint.Matches(read));
        read.FontFamily = "Arial";
        read.FontSize++;
        Assert.False(hint.Matches(read));
        read.FontSize--;
        read.Text += "!";
        Assert.False(hint.Matches(read));
        Assert.Null(RevuTextLayout.Parse(read, ap));
        Assert.Null(RevuTextLayout.Parse(box, ap.Replace("EF", "EFX")));
        Assert.Null(RevuTextLayout.Parse(box, ap.Replace("20 Tm", "40 Tm")));
    }

    [Fact]
    public void ImportedLayoutRequiresMatchingUnicodeAndWholeGraphemes()
    {
        var box = new AnnotSpec { Text = "中文e\u0301", TextBoxMinWidth = 64, TextWrapLineScale = 1.15 };
        const string ap = @"1 0 0 1 1 18 Tm (\116\055\145\207) Tj 1 0 0 1 1 -2 Tm (\000e\003\001) Tj";
        var layout = RevuTextLayout.Parse(box, ap)!;
        Assert.Equal(new[] { 2 }, layout.Starts);
        foreach (int[] invalid in new int[][] { [], [0], [-1], [1, 1], [2, 1], [3], [4], [int.MaxValue] })
            Assert.False((layout with { Starts = invalid }).Matches(box));
        Assert.Null(RevuTextLayout.Parse(box, ap.Replace(@"\207)", @"\207\000e)").Replace(@"(\000e", "(")));
        Assert.Null(RevuTextLayout.Parse(box, ap.Replace(@"\207", @"\206")));
        Assert.Null(RevuTextLayout.Parse(box, ap.Replace(@"\207", @"\777")));
        Assert.Null(RevuTextLayout.Parse(box, new string(' ', 131072) + ap));
    }

    [Fact]
    public void RevuVisibleRunsOverrideAnOlderBodyColorWithoutAcceptingMixedColors()
    {
        const string uniform = """<body style="color:#0000ff"><p style="color:#8000ff"><span style="color:#8000ff; font-family:KaiTi; font-size:22pt">First</span><span> second</span></p><p /></body>""";
        Assert.True(BluebeamCalloutInterop.TryReadUniformStyle(uniform, ("KaiTi", 22), out var face, 0xff0000ff, out var ink, 0xff8000ff));
        Assert.Equal(("KaiTi", 22d), face);
        Assert.Equal(0xff8000ffu, ink);
        Assert.False(BluebeamCalloutInterop.TryReadUniformStyle(uniform.Replace("<span>", "<span style='color:#ff0000'>"),
            ("KaiTi", 22), out _, 0xff0000ff, out _, 0xff8000ff));
    }

    [Fact]
    public void FixedWidthLayoutPersistsWithoutAddingLineBreaksToTheSource()
    {
        var box = new AnnotSpec { Type = "text", Text = "中文 ABCD 标点，第二行", TextBoxMinWidth = 52 };
        Assert.False(box.WrapText);
        Assert.DoesNotContain("TextWrapLineScale", JsonSerializer.Serialize(box));
        box.TextWrapLineScale = 1.15;
        var roundTrip = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(box))!;
        Assert.True(roundTrip.WrapText);
        Assert.Equal(box.Text, roundTrip.Text);
        roundTrip.TextWrapLineScale = double.PositiveInfinity;
        Assert.False(roundTrip.WrapText);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-90)]
    [InlineData(-180)]
    [InlineData(-270)]
    public void RevuLabelsUseTheirRotatedFrameAndRespectTheActiveGroup(double rotation)
    {
        AnnotSpec Label(string id, double dx)
        {
            var label = new AnnotSpec
            {
                Type = "text", Text = "A", GroupId = id, Rotation = rotation, TextBoxWidth = 40, TextBoxHeight = 12
            };
            TextAnnotationGeometry.PlaceFrameAtOrigin(label, new(60 + dx, 80));
            return label;
        }

        var a = Label("Revu:A", 0);
        var b = Label("Revu:B", 3);
        var center = AnnotationPlacement.Rotate(new(80, 86), a.Pts[0], rotation);
        Assert.Same(a, TextAnnotationGeometry.RevuLabelAt([a, b], center, null));
        Assert.Same(b, TextAnnotationGeometry.RevuLabelAt([a, b], center, b.GroupId));
        Assert.Null(TextAnnotationGeometry.RevuLabelAt([a], center, b.GroupId));
        Assert.Null(TextAnnotationGeometry.RevuLabelAt([a], center.Offset(100, 100), null));
        Assert.Null(TextAnnotationGeometry.RevuLabelAt([Label("local", 0)], center, null));
        a.Locked = true;
        Assert.Null(TextAnnotationGeometry.RevuLabelAt([a], center, null));
    }

    [Theory]
    [InlineData("<span style=\"font-family:Helvetica; font-size:12pt\">Note</span>", "Helvetica", 12)]
    [InlineData("<span>Note</span>", "Helvetica", 12)]
    [InlineData("<span style=\"font-family:Segoe UI Variable; font-size:10.5pt\">Polygon Cloud+</span>", "Segoe UI Variable", 10.5)]
    [InlineData("<span style=\"font-family:Arial\"><span style=\"font-size:14pt\">Note</span></span>", "Arial", 14)]
    [InlineData("Mixed <span style=\"font-size:14pt\">size</span>", null, 0)]
    [InlineData("<span style=\"font-family:Arial\">A</span><span style=\"font-family:Helvetica\">B</span>", null, 0)]
    [InlineData("<span style=\"color:#123456\">Note</span>", null, 0)]
    [InlineData("<strong>Note</strong>", null, 0)]
    public void RevuCalloutUsesTheUniformSourceTypeface(string run, string? family, double size)
    {
        string richText = $"""<body xmlns="http://www.w3.org/1999/xhtml"><p>{run}</p></body>""";
        var recognized = BluebeamCalloutInterop.TryReadUniformTypeface(richText, ("Helvetica", 12), out var typeface);
        Assert.Equal(family != null, recognized);
        if (recognized)
            Assert.Equal((family, size), typeface);
    }

    [Fact]
    public void CloudCalloutMaintainsAnIndependentOutlineStroke()
    {
        var spec = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Cloud, Color = 0xff303030,
            CalloutStrokeColor = 0xff000000, Thickness = 1.4, CalloutCloudStrokeColor = 0xff202020,
            CalloutCloudStrokeWidth = 2.8, Pts = [new(70, 20), new(180, 50), new(60, 37), new(20, 20), new(40, 50)]
        };
        var outline = AnnotationCalloutGeometry.CloudShape(spec);
        Assert.Equal(0xff000000u, spec.EffectiveCalloutStrokeColor);
        Assert.Equal(0xff202020u, outline.Color);
        Assert.Equal(2.8, outline.Thickness);
    }

    [Theory]
    [InlineData(CalloutAttachment.Left, -1, 0)]
    [InlineData(CalloutAttachment.Right, 1, 0)]
    [InlineData(CalloutAttachment.Top, 0, -1)]
    [InlineData(CalloutAttachment.Bottom, 0, 1)]
    public void EveryCalloutLandingUsesOneAlignedBend(CalloutAttachment side, int x, int y)
    {
        foreach (var callout in new[] { AnnotationCallout.Arrow, AnnotationCallout.Cloud })
        {
            var spec = new AnnotSpec
            {
                Type = "text", Callout = callout, TextBoxWidth = 120, TextBoxHeight = 60,
                Pts = [new(210, 210), new(330, 270), new(180, 240), new(85, 85)]
            };
            if (callout == AnnotationCallout.Cloud)
                spec.Pts.Add(new(135, 135));

            AnnotationCalloutGeometry.SetAttachment(spec, side, 28);
            var points = AnnotationCalloutGeometry.Leader(spec);
            Assert.Equal(3, points.Length);
            AssertPoint(points[0].Offset(28 * x, 28 * y), points[1]);

            AnnotationCalloutGeometry.MoveControl(spec, 0, points[0].Offset(46 * x + 17 * y, 46 * y + 17 * x));
            var adjusted = AnnotationCalloutGeometry.Leader(spec);
            AssertPoint(points[0], adjusted[0]);
            AssertPoint(points[0].Offset(46 * x, 46 * y), adjusted[1]);
        }
    }

    [Fact]
    public void ImportedShortTopLandingKeepsItsLengthAndPort()
    {
        var spec = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Arrow, TextBoxWidth = 100, TextBoxHeight = 30,
            CalloutPortPosition = new(.25, 0),
            Pts = [new(200, 210), new(300, 240), new(228, 203), new(90, 120)]
        };
        var leader = AnnotationCalloutGeometry.Leader(spec);
        AssertPoint(new(225, 210), leader[0]);
        AssertPoint(new(225, 203), leader[1]);
        AnnotationCalloutGeometry.MoveTextFrame(spec, 20, 10);
        var moved = AnnotationCalloutGeometry.Leader(spec);
        AssertPoint(leader[0].Offset(20, 10), moved[0]);
        AssertPoint(leader[1].Offset(20, 10), moved[1]);
        AssertPoint(leader[2], moved[2]);
    }

    private static AnnotSpec SharedCallout() => new()
    {
        Type = "text", Callout = AnnotationCallout.Arrow, TextBoxWidth = 100, TextBoxHeight = 30,
        Pts = [new(200, 210), new(300, 240), new(222, 225), new(322, 225), new(280, 480)],
        CalloutPortPosition = new(0, .5), ExtraLeaderCount = 1, Arrow = ArrowStyles.Hollow,
        Thickness = 2, CalloutArrowScale = 2, ImportedCallout = new(7.8, 4.5, 0, 0)
    };

    [Fact]
    public void ImportedInwardBendAndFarBranchKeepOneLandingAfterRoundTrip()
    {
        var spec = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(SharedCallout()))!;
        var lines = AnnotationCalloutGeometry.Leaders(spec).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line =>
        {
            AssertPoint(new(200, 225), line[0]);
            AssertPoint(new(222, 225), line[1]);
        });
        AssertPoint(new(322, 225), lines[0][2]);
        AssertPoint(new(280, 480), lines[1][2]);
        AssertPoint(lines[0][1], AnnotationCalloutGeometry.Controls(spec)[0]);
        AnnotationCalloutGeometry.MoveTextFrame(spec, 10, -12);
        var moved = AnnotationCalloutGeometry.Leaders(spec).ToArray();
        for (int i = 0; i < 2; i++)
        {
            AssertPoint(new(210, 213), moved[i][0]);
            AssertPoint(new(232, 213), moved[i][1]);
            AssertPoint(lines[i][2], moved[i][2]);
        }
    }

    [Fact]
    public void ImportedOpenArrowUsesMeasuredWingsAlongCurrentDirection()
    {
        var spec = SharedCallout();
        var wing = AnnotationCalloutGeometry.Arrow(spec, AnnotationCalloutGeometry.Leader(spec));
        AssertPoint(new(306.4, 234), wing[0]);
        AssertPoint(new(322, 225), wing[1]);
        AssertPoint(new(306.4, 216), wing[2]);
        spec.CalloutArrowScale = 1;
        spec.Pts[3] = new(222, 325);
        var turned = AnnotationCalloutGeometry.Arrow(spec, AnnotationCalloutGeometry.Leader(spec));
        AssertPoint(new(217.5, 317.2), turned[0]);
        AssertPoint(new(222, 325), turned[1]);
        AssertPoint(new(226.5, 317.2), turned[2]);
    }

    [Fact]
    public void ImportedZeroLengthLandingDoesNotGrowAndExplicitAttachmentWins()
    {
        var spec = SharedCallout();
        spec.Pts[2] = new(200, 225);
        AssertPoint(spec.Pts[2], AnnotationCalloutGeometry.Leader(spec)[1]);
        Assert.True(AnnotationCalloutGeometry.RemoveLeader(spec, 0));
        var branch = Assert.Single(AnnotationCalloutGeometry.Leaders(spec));
        AssertPoint(spec.Pts[2], branch[1]);
        AssertPoint(new(280, 480), branch[2]);
        Assert.True(AnnotationCalloutGeometry.RemoveLeader(spec, 0));
        Assert.True(AnnotationCalloutGeometry.AddLeader(spec, new(400, 225)));
        AnnotationCalloutGeometry.SetAttachment(spec, CalloutAttachment.Right, 30);
        Assert.False(AnnotationCalloutGeometry.UsesSharedLanding(spec));
        AssertPoint(new(330, 225), AnnotationCalloutGeometry.Leader(spec)[1]);
    }

    [Fact]
    public void UnverifiedAndInvalidLeaderHintsKeepAutomaticRouting()
    {
        var spec = SharedCallout();
        spec.ImportedCallout = null;
        var ordinary = AnnotationCalloutGeometry.Leaders(spec).ToArray();
        Assert.NotEqual(ordinary[0][0], ordinary[1][0]);
        Assert.DoesNotContain("ImportedCallout", JsonSerializer.Serialize(spec));
        spec.ImportedCallout = new(0, 4, -1, 1);
        Assert.False(AnnotationCalloutGeometry.UsesSharedLanding(spec));
        Assert.Equal(ordinary[0], AnnotationCalloutGeometry.Leader(spec));
        Assert.Equal(ordinary[1], AnnotationCalloutGeometry.Leaders(spec).Last());
    }

    [Fact]
    public void ImportedCornerPortKeepsTheSideIndicatedByItsBend()
    {
        var spec = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Arrow, TextBoxWidth = 100, TextBoxHeight = 30,
            CalloutPortPosition = new(0, 0),
            Pts = [new(200, 210), new(300, 240), new(200, 175), new(90, 120)]
        };

        AssertPoint(new(200, 175), AnnotationCalloutGeometry.Leader(spec)[1]);
        spec.Pts[AnnotationCalloutGeometry.KneeIndex] = new(170, 210);
        AssertPoint(new(170, 210), AnnotationCalloutGeometry.Leader(spec)[1]);
    }

    [Fact]
    public void PolygonCloudKeepsAllItsIndependentVertexHandles()
    {
        var spec = CreatePolygonCloud();
        var fixedBoundary = AnnotationCalloutGeometry.CloudCorners(spec);
        Assert.True(spec.HasCallout && spec.HasPolygonCloud);
        Assert.Equal(6, AnnotationCalloutGeometry.AttachmentControlIndex(spec));
        Assert.Equal("polygon", AnnotationCalloutGeometry.CloudShape(spec).Type);
        Assert.True(AnnotationCalloutGeometry.IsValidCloudPolygon(fixedBoundary));
        Assert.NotNull(RevisionCloudGeometry.Create(AnnotationCalloutGeometry.CloudShape(spec)));

        AnnotationCalloutGeometry.MoveTextFrame(spec, 20, 5);
        Assert.Equal(fixedBoundary, AnnotationCalloutGeometry.CloudCorners(spec));
        var movedFrame = TextAnnotationGeometry.Frame(spec);
        AnnotationCalloutGeometry.MoveControl(spec, 2, new PdfPoint(185, 48));
        var editedBoundary = AnnotationCalloutGeometry.CloudCorners(spec);
        AssertPoint(new(185, 48), editedBoundary[1]);
        Assert.Equal(fixedBoundary.Skip(2), editedBoundary.Skip(2));
        Assert.Equal(movedFrame, TextAnnotationGeometry.Frame(spec));

        AnnotationCalloutGeometry.MoveControl(spec, 2, editedBoundary[2]);
        Assert.Equal(editedBoundary, AnnotationCalloutGeometry.CloudCorners(spec));
    }

    [Fact]
    public void RotatingPolygonCloudToAnotherPageMapsCurvesAndLanding()
    {
        var spec = CreatePolygonCloud();
        var shape = AnnotationCalloutGeometry.CloudShape(spec);
        var outline = RevisionCloudGeometry.Create(shape)!;
        spec.ImportedCloudOutline = new(shape.Pts.ToArray(), outline.Curves.ToArray(),
            RevisionCloudGeometry.Intensity(spec.CloudIntensity), spec.Thickness, outline.Protrusion);
        spec.CalloutPortPosition = new(0, .5);
        var before = AnnotationCalloutGeometry.Leader(spec, outline);
        var oldVertices = AnnotationCalloutGeometry.CloudCorners(spec);
        OcrPageFrame page = new(0, 0, 600, 800, 0, 0, 600, 800, 0);
        AnnotationPageFrame from = new(page, 2);
        AnnotationPageFrame to = new(page with { Rotation = 1 }, 1);

        AnnotationPagePlacement.Apply(spec, from, to);

        var placed = AnnotationCalloutGeometry.CloudCorners(spec);
        var rotated = RevisionCloudGeometry.Create(AnnotationCalloutGeometry.CloudShape(spec))!;
        var after = AnnotationCalloutGeometry.Leader(spec, rotated);
        Assert.Equal(outline.Curves.Count, rotated.Curves.Count);
        for (int index = 0; index < oldVertices.Length; index++)
            AssertPoint(AnnotationPagePlacement.Map(oldVertices[index], from, to), placed[index]);
        AssertPoint(AnnotationPagePlacement.Map(outline.Curves[0].Control1, from, to), rotated.Curves[0].Control1);
        for (int index = 0; index < 2; index++)
            AssertPoint(AnnotationPagePlacement.Map(before[index], from, to), after[index]);
        Assert.Equal(after[0].X, after[1].X, 8);
    }

    private static AnnotSpec CreatePolygonCloud() => new()
    {
        Type = "text", Callout = AnnotationCallout.Cloud, Thickness = 1,
        TextBoxWidth = 100, TextBoxHeight = 44,
        Pts = [new(240, 120), new(340, 164), new(216, 142),
            new(30, 45), new(180, 45), new(116, 95), new(178, 146), new(32, 146)]
    };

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

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PdfCalloutContactsFollowThePagePlacement(int turns)
    {
        AnnotSpec cloud = new()
        {
            Type = "text", Callout = AnnotationCallout.Cloud,
            Pts = [new(200, 220), new(300, 260), new(173, 230), new(50, 180), new(130, 235)],
            TextBoxWidth = 100, TextBoxHeight = 40,
            CalloutPortPosition = new(0, .25), CalloutCloudContact = new(1.04, .7)
        };
        PdfPoint[] before = AnnotationCalloutGeometry.Leader(cloud);
        OcrPageFrame page = new(0, 0, 600, 800, 0, 0, 600, 800, 0);
        AnnotationPageFrame source = new(page, 2);
        AnnotationPageFrame target = new(page with { Rotation = turns }, 1);

        AnnotationPagePlacement.Apply(cloud, source, target);

        PdfPoint[] after = AnnotationCalloutGeometry.Leader(cloud);
        for (int index = 0; index < before.Length; index++)
            AssertPoint(AnnotationPagePlacement.Map(before[index], source, target), after[index]);
    }

    [Fact]
    public void PdfCalloutArrowFollowsTheDestinationPageUnit()
    {
        AnnotSpec arrow = new()
        {
            Type = "text", Callout = AnnotationCallout.Arrow, Arrow = ArrowStyles.Hollow, Thickness = 1,
            Pts = [new(200, 220), new(300, 260), new(173, 230), new(50, 180)],
            TextBoxWidth = 100, TextBoxHeight = 40,
            CalloutPortPosition = new(0, .25), CalloutArrowScale = 1.2
        };
        var before = AnnotationCalloutGeometry.Arrow(arrow, AnnotationCalloutGeometry.Leader(arrow));
        OcrPageFrame page = new(0, 0, 600, 800, 0, 0, 600, 800, 0);
        AnnotationPageFrame source = new(page, 2);
        AnnotationPageFrame target = new(page with { Rotation = 1 }, 1);

        AnnotationPagePlacement.Apply(arrow, source, target);

        var after = AnnotationCalloutGeometry.Arrow(arrow, AnnotationCalloutGeometry.Leader(arrow));
        Assert.Equal(2.4, arrow.CalloutArrowScale);
        for (int index = 0; index < before.Count; index++)
            AssertPoint(AnnotationPagePlacement.Map(before[index], source, target), after[index]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MultipleLeadersSurviveEditsAndKeepTheShapeIndependent(int kind)
    {
        var spec = new AnnotSpec
        {
            Type = "text", Callout = kind == 0 ? AnnotationCallout.Arrow : AnnotationCallout.Cloud,
            Pts = [new(300, 220), new(400, 260), new(260, 240), new(100, 160)],
            TextBoxWidth = 100, TextBoxHeight = 40, CalloutAttachment = CalloutAttachment.Left
        };
        if (kind > 0) spec.Pts.Add(new(200, 260));
        if (kind == 2) spec.Pts.Add(new(90, 260));
        var shape = spec.Pts.ToArray();
        Assert.True(AnnotationCalloutGeometry.AddLeader(spec, new(80, 300)));
        Assert.True(AnnotationCalloutGeometry.AddLeader(spec, new(520, 220)));
        var leaders = AnnotationCalloutGeometry.Leaders(spec).ToArray();
        Assert.Equal(3, leaders.Length);
        Assert.Equal(leaders[0][1], leaders[1][1]);
        Assert.NotEqual(leaders[0][0], leaders[2][0]);
        Assert.Equal(shape.Length, spec.ShapePointCount);
        Assert.Equal(kind == 2, spec.HasPolygonCloud);
        int handle = AnnotationCalloutGeometry.AttachmentControlIndex(spec) + 1;
        Assert.Equal(1, AnnotationCalloutGeometry.LeaderAtControl(spec, handle));
        AnnotationCalloutGeometry.MoveControl(spec, handle, new(105, 305));
        Assert.Equal(new PdfPoint(105, 305), AnnotationCalloutGeometry.Leaders(spec).ElementAt(1)[2]);
        Assert.True(AnnotationCalloutGeometry.RemoveLeader(spec, 0));
        Assert.Equal(0, AnnotationCalloutGeometry.LeaderAtControl(spec, handle));
        Assert.False(AnnotationCalloutGeometry.VisibleControl(spec, 0));
        var copy = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(spec))!;
        Assert.Equal(2, AnnotationCalloutGeometry.Leaders(copy).Count());
        Assert.True(AnnotationCalloutGeometry.RemoveLeader(copy, 1));
        Assert.True(AnnotationCalloutGeometry.RemoveLeader(copy, 0));
        Assert.Empty(AnnotationCalloutGeometry.Leaders(copy));
        Assert.Equal(shape, copy.Pts.ToArray());
        Assert.True(AnnotationCalloutGeometry.AddLeader(copy, new(600, 180)));
        Assert.Single(AnnotationCalloutGeometry.Leaders(copy));
        Assert.Equal(kind == 2, copy.HasPolygonCloud);
        copy.Locked = true;
        Assert.False(AnnotationCalloutGeometry.AddLeader(copy, new(70, 40)));
        Assert.False(AnnotationCalloutGeometry.RemoveLeader(copy, 0));
    }

    [Fact]
    public void CloudVertexEditingNeverTreatsArrowTipsAsVertices()
    {
        var spec = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Cloud,
            Pts = [new(300, 220), new(400, 260), new(260, 240), new(100, 160), new(200, 260), new(90, 260)],
            TextBoxWidth = 100, TextBoxHeight = 40
        };
        var tip = new PdfPoint(600, 550);
        Assert.True(AnnotationCalloutGeometry.AddLeader(spec, tip));
        Assert.Equal(3, AnnotationCurveGeometry.Vertices(spec).Count);
        Assert.False(AnnotationCurveGeometry.RemoveVertex(spec, 2));
        Assert.True(AnnotationCurveGeometry.InsertVertex(spec, 0, new(150, 210)));
        Assert.True(AnnotationCurveGeometry.RemoveVertex(spec, 1));
        Assert.Equal(tip, spec.Pts[^1]);
        Assert.Equal(3, AnnotationCalloutGeometry.CloudCorners(spec).Length);
    }

    [Fact]
    public void RevuCanRepeatDefaultColorAndLineHeightOnTextRuns()
    {
        const string rich = "<body><p><span style='color:#FF0000; line-height:25.3pt; font-size:22pt'>Test</span></p></body>";
        Assert.True(BluebeamCalloutInterop.TryReadUniformTypeface(rich, ("KaiTi", 22), out _, 0xffff0000));
        Assert.False(BluebeamCalloutInterop.TryReadUniformTypeface(rich, ("KaiTi", 22), out _, 0xff00ff00));
    }

    [Theory]
    [InlineData(.1)]
    [InlineData(.5)]
    [InlineData(1)]
    public void HatchPresetsRemainDistinctAtSmallScales(double scale)
    {
        Assert.Equal(0.3, new AnnotSpec().Thickness * 25.4 / 72, 6);
        double[] widths = [HatchPatternOps.FineWidth, .8, 1.6, 2.6];
        var pattern = HatchLibrary.Find("Hatch")!;
        var cells = widths.Select(w => HatchPatternOps.RenderCellOps(pattern, 0xffff0000, 0, scale, w, 1));
        Assert.Equal(widths.Length, cells.Distinct().Count());
        foreach (double width in widths)
            Assert.Equal(width * scale, HatchPatternOps.StrokeWidth(width, scale), 6);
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
