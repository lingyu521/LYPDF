using System;
using System.IO;
using System.Linq;
using PdfViewer;
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public sealed class CurvedAnnotationGeometryTests
{
    [Theory]
    [InlineData(10, 180)]
    [InlineData(-10, -180)]
    public void CircularArcUsesTheSideThroughTheCenterControl(double throughY, double direction)
    {
        var arc = AnnotationArcGeometry.CreateCircular(new(-10, 0), new(0, throughY), new(10, 0));
        Assert.NotNull(arc);
        Assert.True(arc.IsCircular);
        Assert.Equal(-direction, arc.SweepAngle, 6);
        var controls = AnnotationArcGeometry.ControlPoints(arc);
        Near(new(-10, 0), controls[0]);
        Near(new(0, throughY), controls[1]);
        Near(new(10, 0), controls[2]);
        var curves = AnnotationArcGeometry.Cubics(arc);
        Assert.Equal(2, curves.Length);
        Near(controls[0], curves[0].Start);
        Near(controls[2], curves[^1].End);
        Near(curves[0].End, curves[1].Start);
    }

    [Fact]
    public void EllipticalArcAllowsMovingTheMiddleAndRadiusWithoutLosingTheArc()
    {
        var arc = AnnotationArcGeometry.CreateElliptical(new(0, 0), new(40, 20), new(40, 10), new(20, 20));
        Assert.NotNull(arc);
        Assert.False(arc.IsCircular);
        var original = AnnotationArcGeometry.ControlPoints(arc);
        var via = original[1].Offset(2, 4);
        var edited = AnnotationArcGeometry.MoveControl(arc, 1, via);
        var editedControls = AnnotationArcGeometry.ControlPoints(edited);
        Near(original[0], editedControls[0]);
        Near(original[2], editedControls[2]);
        Assert.Contains(AnnotationArcGeometry.Sample(edited), point => MeasurementGeometry.Distance(point, via) < 1);
        var resized = AnnotationArcGeometry.MoveControl(arc, 4, new(20, 25));
        Near(new(20, 25), AnnotationArcGeometry.ControlPoints(resized)[4]);
        Near(original[3], AnnotationArcGeometry.ControlPoints(resized)[3]);
    }

    [Fact]
    public void SectorBoundsIncludeTheCenterAndExcludeUnpaintedPartsOfTheEllipse()
    {
        AnnotationArc arc = new(new(20, 10), new(20, 0), new(0, 10), 0, 45);
        var open = AnnotationArcGeometry.Bounds(arc, false);
        var sector = AnnotationArcGeometry.Bounds(arc, true);
        Assert.True(open.X > 30);
        Assert.Equal(20, sector.X, 6);
        Assert.Equal(20, sector.Width, 6);
        Assert.Equal(10, sector.Y, 6);
        Assert.True(sector.Height < 10);
    }

    [Fact]
    public void CardinalEndpointAndAxisResizeGripCanBePickedIndependently()
    {
        AnnotationArc arc = new(new(100, 100), new(40, 0), new(0, 20), 90, 90);
        var before = AnnotationArcGeometry.ControlPoints(arc);
        Near(new(100, 120), before[0]);
        Assert.True(before[4].Y > before[0].Y);
        var edited = AnnotationArcGeometry.MoveControl(arc, 4, before[4].Offset(0, 11.5));
        var after = AnnotationArcGeometry.ControlPoints(edited);
        Near(new(100, 130), after[0]);
        Near(before[2], after[2]);
        Near(before[4].Offset(0, 11.5), after[4]);
    }

    [Fact]
    public void NonUniformScalePreservesTheActualRotatedArcGeometry()
    {
        AnnotationArc arc = new(new(220, 125), new(30, 30), new(-10, 10), 15, 130);
        PdfPoint Scale(PdfPoint p) => new(p.X * 1.5 + 5, p.Y * .75 + 12);
        var transformed = AnnotationArcGeometry.Transform(arc, Scale);
        Assert.True(AnnotationArcGeometry.IsValid(transformed));
        var actual = AnnotationArcGeometry.Sample(transformed);
        var expected = AnnotationArcGeometry.Sample(arc).Select(Scale).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Near(expected[i], actual[i]);
    }

    [Fact]
    public void SplittingAndDeletingACurvedEdgePreservesItsOriginalCubic()
    {
        var line = new AnnotSpec { Type = "polyline", Pts = [new(10, 10), new(100, 10), new(160, 50)] };
        Assert.True(AnnotationCurveGeometry.SetCurved(line, 0, true));
        Assert.True(AnnotationCurveGeometry.MoveHandle(line, 0, 1, new(30, 70)));
        Assert.True(AnnotationCurveGeometry.MoveHandle(line, 0, 2, new(65, 65)));
        var curve = AnnotationCurveGeometry.Curves(line)[0];
        var expected = AnnotationCurveGeometry.PointAt(curve, .5);
        Assert.True(AnnotationCurveGeometry.InsertVertex(line, 0, expected));
        Near(expected, line.Pts[1], .01);
        Assert.Equal(new[] { 0, 1 }, line.CurveSegments!.Select(segment => segment.Edge));
        Assert.True(AnnotationCurveGeometry.RemoveVertex(line, 1));
        Assert.Equal(3, line.Pts.Count);
        Near(curve.Control1, AnnotationCurveGeometry.Curves(line)[0].Control1);
        Near(curve.Control2, AnnotationCurveGeometry.Curves(line)[0].Control2);
    }

    [Fact]
    public void SmoothHandlesKeepTheirCommonTangentUnlessDraggedIndependently()
    {
        var polyline = new AnnotSpec
        {
            Type = "polyline", Pts = [new(0, 0), new(30, 20), new(60, 0)],
            CurveSegments = [new(0, new(0, 0), new(20, 20)), new(1, new(50, 20), new(60, 0))]
        };
        Assert.True(AnnotationCurveGeometry.MoveHandle(polyline, 1, 1, new(30, 32)));
        Near(new(30, 10), polyline.CurveSegments![0].Control2);
        Near(new(30, 32), polyline.CurveSegments[1].Control1);
        Assert.True(AnnotationCurveGeometry.MoveHandle(polyline, 0, 2, new(21, 20), independent: true));
        Near(new(30, 32), polyline.CurveSegments[1].Control1);
        Assert.True(AnnotationCurveGeometry.MoveHandle(polyline, 0, 2, new(22, 15)));
        Near(new(30, 32), polyline.CurveSegments[1].Control1);
        Near(new(30, 20), polyline.Pts[1]);
    }

    [Fact]
    public void ConvertingASegmentSeedsRevuEllipticalControlsAndRespectsTheAdjacentTangent()
    {
        var polyline = new AnnotSpec
        {
            Type = "polyline",
            Pts = [new(54.12207, 89.16431), new(116.9202, 159.399), new(177.2394, 110.6479), new(237.1455, 169.7277)]
        };
        var points = polyline.Pts.ToArray();
        Assert.True(AnnotationCurveGeometry.SetCurved(polyline, 0, true));
        Near(new(54.12207, 127.9539), polyline.CurveSegments![0].Control1, .0001);
        Near(new(82.23775, 159.399), polyline.CurveSegments[0].Control2, .0001);
        Assert.True(AnnotationCurveGeometry.SetCurved(polyline, 1, true));
        Near(new(150.2336, 159.399), polyline.CurveSegments[1].Control1, .0001);
        Near(new(177.2394, 137.5724), polyline.CurveSegments[1].Control2, .0001);
        Near(new(82.23775, 159.399), polyline.CurveSegments[0].Control2, .0001);
        Assert.Equal(points, polyline.Pts);
    }

    [Fact]
    public void ConvertedHandleUsesTheSignedTangentAndRevuDragCanFlipItsPartner()
    {
        var polyline = new AnnotSpec
        {
            Type = "polyline", Pts = [new(55, 85), new(111, 162), new(151, 118), new(206, 176)],
            CurveSegments = [new(1, new(133, 162), new(151, 142.3))]
        };
        Assert.True(AnnotationCurveGeometry.SetCurved(polyline, 2, true));
        Near(new(151, 150.0325), polyline.CurveSegments![1].Control1, .0001);
        Near(new(151, 142.3), polyline.CurveSegments[0].Control2);
        Assert.True(AnnotationCurveGeometry.MoveHandle(polyline, 2, 1, new(163.1925, 143.2863)));
        Near(new(140.4457, 96.11118), polyline.CurveSegments[0].Control2, .001);
        Near(new(151, 118), polyline.Pts[2]);
        Near(new(163.1925, 143.2863), polyline.CurveSegments[1].Control1);
    }

    [Fact]
    public void ConvertingAnAxisAlignedSegmentShowsDistinctHandlesAndAnEditableCurve()
    {
        var polyline = new AnnotSpec { Type = "polyline", Pts = [new(10, 10), new(100, 10)] };
        Assert.True(AnnotationCurveGeometry.SetCurved(polyline, 0, true));
        var curve = AnnotationCurveGeometry.Curves(polyline)[0];
        Assert.NotEqual(curve.Control1, curve.Start);
        Assert.NotEqual(curve.Control2, curve.End);
        Assert.NotEqual(curve.Start.Y, AnnotationCurveGeometry.PointAt(curve, .5).Y);
    }

    [Fact]
    public void CurvingAndRestoringAClosedPathVertexKeepsTheOtherAnchorsHandles()
    {
        var polygon = new AnnotSpec
        {
            Type = "polygon", Pts = [new(0, 0), new(60, 0), new(60, 60), new(0, 60)],
            CurveSegments = [new(0, new(0, 0), new(35, 15)), new(3, new(-10, 45), new(0, 0))]
        };
        Assert.False(AnnotationCurveGeometry.HasCurvedVertex(polygon, 0));
        Assert.True(AnnotationCurveGeometry.SetVertexCurved(polygon, 0, true));
        Assert.True(AnnotationCurveGeometry.HasCurvedVertex(polygon, 0));
        double component = 30 / Math.Sqrt(2);
        Near(new(component, -component), polygon.CurveSegments![0].Control1);
        Near(new(-component, component), polygon.CurveSegments[1].Control2);
        Assert.True(AnnotationCurveGeometry.SetVertexCurved(polygon, 0, false));
        Assert.False(AnnotationCurveGeometry.HasCurvedVertex(polygon, 0));
        Assert.Equal(new[] { 0, 3 }, polygon.CurveSegments!.Select(segment => segment.Edge));
        Near(new(35, 15), polygon.CurveSegments[0].Control2);
        Near(new(-10, 45), polygon.CurveSegments[1].Control1);
    }

    [Fact]
    public void NewVertexCurvesUseRevuDefaultHandleLengthWithoutChangingTheOtherEndpoints()
    {
        var line = new AnnotSpec { Type = "polyline", Pts = [new(0, 0), new(80, 0), new(80, 110)] };
        Assert.True(AnnotationCurveGeometry.SetVertexCurved(line, 1, true));
        double component = 36 / Math.Sqrt(2);
        Near(new(80 - component, -component), line.CurveSegments![0].Control2);
        Near(new(80 + component, component), line.CurveSegments[1].Control1);
        Near(line.Pts[0], line.CurveSegments[0].Control1);
        Near(line.Pts[2], line.CurveSegments[1].Control2);
    }

    [Fact]
    public void MovingAnAnchorCarriesBothHandlesAndLeavesOtherAnchorsInPlace()
    {
        var line = new AnnotSpec
        {
            Type = "polyline", Pts = [new(0, 0), new(50, 40), new(90, 10)],
            CurveSegments = [new(0, new(8, 0), new(30, 40)), new(1, new(70, 40), new(80, 15))]
        };
        AnnotationCurveGeometry.MoveVertexControls(line, 1, line.Pts[1], new(60, 53));
        line.Pts[1] = new(60, 53);
        Near(new(8, 0), line.CurveSegments![0].Control1);
        Near(new(40, 53), line.CurveSegments[0].Control2);
        Near(new(80, 53), line.CurveSegments[1].Control1);
        Near(new(80, 15), line.CurveSegments[1].Control2);
    }

    [Fact]
    public void CurvingTheClosingEdgeOfACloudPlusUsesItsOwnNodes()
    {
        var cloud = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Cloud,
            Pts = [new(200, 25), new(320, 55), new(190, 40),
                new(15, 80), new(110, 80), new(95, 135), new(15, 140)]
        };
        var legacyPoints = cloud.Pts.ToArray();
        Assert.True(AnnotationCurveGeometry.SetCurved(cloud, 3, true));
        Assert.True(AnnotationCurveGeometry.MoveHandle(cloud, 3, 1, new(-25, 125)));
        Assert.True(AnnotationCurveGeometry.MoveHandle(cloud, 3, 2, new(-28, 92)));
        var outline = RevisionCloudGeometry.Create(AnnotationCalloutGeometry.CloudShape(cloud));
        Assert.NotNull(outline);
        Assert.Contains(outline.Sample(), point => point.X < -12);
        Assert.True(outline.Protrusion >= 43);
        AnnotationCalloutGeometry.MoveTextFrame(cloud, 20, 15);
        Assert.Equal(legacyPoints.Skip(AnnotationCalloutGeometry.CloudVertexStart),
            cloud.Pts.Skip(AnnotationCalloutGeometry.CloudVertexStart));
        Assert.Equal(new PdfPoint(-25, 125), Assert.Single(cloud.CurveSegments!).Control1);
    }

    [Fact]
    public void SplittingACloudPlusClosingCurveDoesNotChangeItsFrameOrCubic()
    {
        var cloud = new AnnotSpec
        {
            Type = "text", Callout = AnnotationCallout.Cloud,
            Pts = [new(200, 25), new(320, 55), new(190, 40),
                new(15, 80), new(110, 80), new(95, 135), new(15, 140)],
            CurveSegments = [new(3, new(-25, 125), new(-28, 92))]
        };
        var frame = cloud.Pts.Take(AnnotationCalloutGeometry.CloudVertexStart).ToArray();
        var curve = AnnotationCurveGeometry.Curves(cloud)[^1];
        var split = AnnotationCurveGeometry.PointAt(curve, .55);
        Assert.True(AnnotationCurveGeometry.InsertVertex(cloud, 3, split));
        Near(split, cloud.Pts[^1], .01);
        Assert.True(AnnotationCurveGeometry.RemoveVertex(cloud, 4));
        Assert.Equal(frame, cloud.Pts.Take(AnnotationCalloutGeometry.CloudVertexStart));
        Assert.Equal(3, Assert.Single(cloud.CurveSegments!).Edge);
        var joined = AnnotationCurveGeometry.Curves(cloud)[^1];
        Near(curve.Start, joined.Start);
        Near(curve.Control1, joined.Control1);
        Near(curve.Control2, joined.Control2);
        Near(curve.End, joined.End);
    }

    [Fact]
    public void GeometryCaptureAndClipboardMoveBothHandlesAndArcParameters()
    {
        var line = new AnnotSpec
        {
            Type = "polyline", Pts = [new(10, 0), new(20, 0)],
            CurveSegments = [new(0, new(12, 42), new(18, 36))]
        };
        var arc = new AnnotSpec { Type = "arc" };
        AnnotationArcGeometry.Apply(arc, new(new(80, 90), new(30, 0), new(0, 10), 40, 120));
        string serialized = AnnotationClipboard.Encode([line, arc]);
        var moved = AnnotationClipboard.CreateCopies(serialized, 13, 26, DateTime.UnixEpoch);
        Near(new(25, 68), Assert.Single(moved[0].CurveSegments!).Control1);
        Assert.Equal(2, moved[0].Pts.Count);
        Near(new(93, 116), moved[1].Arc!.Center);
        Near(AnnotationArcGeometry.ControlPoints(moved[1].Arc!)[0], moved[1].Pts[0]);
        Assert.True(AnnotationClipboard.Bounds([line]).Height >= 42);
        var captured = AnnotationGrouping.Geometry.Capture(line);
        AnnotationCurveGeometry.MoveHandle(line, 0, 1, new(25, 25));
        captured.Apply(line, 13, 26);
        Near(new(25, 68), Assert.Single(line.CurveSegments!).Control1);
    }

    [Fact]
    public void CrossPagePlacementRotatesAndScalesEditableCurveCoordinates()
    {
        OcrPageFrame page = new(0, 0, 600, 800, 0, 0, 600, 800, 0);
        AnnotationPageFrame from = new(page, 2), to = new(page with { Rotation = 1 }, 1);
        var line = new AnnotSpec
        {
            Type = "polyline", Pts = [new(400, 350), new(440, 365)],
            CurveSegments = [new(0, new(420, 360), new(430, 390))]
        };
        var before = AnnotationCurveGeometry.Curves(line)[0];
        AnnotationPagePlacement.Apply(line, from, to);
        var after = AnnotationCurveGeometry.Curves(line)[0];
        Near(AnnotationPagePlacement.Map(before.Start, from, to), after.Start);
        Near(AnnotationPagePlacement.Map(before.Control1, from, to), after.Control1);
        Near(AnnotationPagePlacement.Map(before.Control2, from, to), after.Control2);
        Near(AnnotationPagePlacement.Map(before.End, from, to), after.End);
    }

    [Fact]
    public void ClipboardRejectsCurveHandlesThatDoNotIdentifyAUniqueEdge()
    {
        var line = new AnnotSpec
        {
            Type = "polyline", Pts = [new(10, 0), new(20, 0)],
            CurveSegments = [new(0, new(10, 10), new(20, 10)), new(0, new(0, 6), new(2, 6))]
        };
        Assert.Throws<InvalidDataException>(() => AnnotationClipboard.Encode([line]));
    }

    private static void Near(PdfPoint expected, PdfPoint actual, double tolerance = 1E-5)
    {
        Assert.InRange(MeasurementGeometry.Distance(expected, actual), 0, tolerance);
    }
}
