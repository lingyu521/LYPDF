using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ArcFrameEditingTests
{
    private static readonly AnnotationArc Ellipse = new(new(120, 200), new(60, 0), new(0, -30), 90, 110);

    [Fact]
    public void ArcSelectionUsesUnderlyingEllipseRatherThanPaintedQuadrant()
    {
        AssertPoint(new(60, 170), AnnotationArcGeometry.EditHandlePoint(Ellipse, ArcEditHandle.TopLeft));
        AssertPoint(new(180, 170), AnnotationArcGeometry.EditHandlePoint(Ellipse, ArcEditHandle.TopRight));
        AssertPoint(new(180, 230), AnnotationArcGeometry.EditHandlePoint(Ellipse, ArcEditHandle.BottomRight));
        AssertPoint(new(60, 230), AnnotationArcGeometry.EditHandlePoint(Ellipse, ArcEditHandle.BottomLeft));
        AssertPoint(new(120, 170), AnnotationArcGeometry.EditHandlePoint(Ellipse, ArcEditHandle.Rotation));
    }

    [Theory]
    [InlineData(ArcEditHandle.Start, ArcEditHandle.End)]
    [InlineData(ArcEditHandle.End, ArcEditHandle.Start)]
    public void DragProjectsToFixedEllipseAndLeavesOtherEndpointAlone(ArcEditHandle moving, ArcEditHandle other)
    {
        var edited = AnnotationArcGeometry.MoveEditHandle(Ellipse, moving, new(320, 100));

        Assert.Equal(Ellipse.Center, edited.Center);
        Assert.Equal(Ellipse.AxisX, edited.AxisX);
        Assert.Equal(Ellipse.AxisY, edited.AxisY);
        AssertPoint(AnnotationArcGeometry.EditHandlePoint(Ellipse, other), AnnotationArcGeometry.EditHandlePoint(edited, other));
        var endpoint = AnnotationArcGeometry.EditHandlePoint(edited, moving);
        var toEndpoint = endpoint.Offset(-Ellipse.Center.X, -Ellipse.Center.Y);
        Assert.Equal(toEndpoint.X / 2, -toEndpoint.Y, 8);
        Assert.Equal(1, Math.Pow(toEndpoint.X / 60, 2) + Math.Pow(toEndpoint.Y / 30, 2), 8);
    }

    [Fact]
    public void ShiftSnapsPhysicalPolarDirectionOnEllipticalArc()
    {
        double direction = 36.0 * Math.PI / 180;
        var target = Ellipse.Center.Offset(Math.Cos(direction) * 100, -Math.Sin(direction) * 100);
        var edited = AnnotationArcGeometry.MoveEditHandle(Ellipse, ArcEditHandle.End, target, shift: true);

        Assert.Equal(30, PhysicalAngle(edited, ArcEditHandle.End), 8);
        Assert.Equal(90, PhysicalAngle(edited, ArcEditHandle.Start), 8);
        Assert.NotEqual(30, edited.StartAngle + edited.SweepAngle);
    }

    [Fact]
    public void ResizingRotatedEllipsePinsOppositeCornerAndPreservesPhysicalDirections()
    {
        var start = Rotate(Ellipse, 33) with { StartAngle = 205, SweepAngle = -150 };
        var fixedCorner = AnnotationArcGeometry.EditHandlePoint(start, ArcEditHandle.TopRight);
        var desired = start.Center.Offset(-140, 5);
        var edited = AnnotationArcGeometry.MoveEditHandle(start, ArcEditHandle.BottomLeft, desired);

        AssertPoint(desired, AnnotationArcGeometry.EditHandlePoint(edited, ArcEditHandle.BottomLeft));
        AssertPoint(fixedCorner, AnnotationArcGeometry.EditHandlePoint(edited, ArcEditHandle.TopRight));
        Assert.Equal(PhysicalAngle(start, ArcEditHandle.Start), PhysicalAngle(edited, ArcEditHandle.Start), 8);
        Assert.Equal(PhysicalAngle(start, ArcEditHandle.End), PhysicalAngle(edited, ArcEditHandle.End), 8);
        Assert.True(edited.SweepAngle < 0);
        Assert.True(AnnotationArcGeometry.IsValid(edited));
    }

    [Fact]
    public void CircularArcCornerCanProduceEllipse()
    {
        var start = Ellipse with { AxisY = new(0, -60), IsCircular = true };
        var desired = new PdfPoint(160, 157);
        var edited = AnnotationArcGeometry.MoveEditHandle(start, ArcEditHandle.TopRight, desired);

        AssertPoint(desired, AnnotationArcGeometry.EditHandlePoint(edited, ArcEditHandle.TopRight));
        AssertPoint(new(60, 260), AnnotationArcGeometry.EditHandlePoint(edited, ArcEditHandle.BottomLeft));
        AssertPoint(new(50, 0), edited.AxisX);
        AssertPoint(new(0, -51.5), edited.AxisY);
        Assert.False(edited.IsCircular);
        Assert.True(AnnotationArcGeometry.IsValid(edited));
    }

    [Theory]
    [InlineData(false, 30)]
    [InlineData(true, 37)]
    public void RotationKeepsCenterAndSweptAnglesWhileSnappingFrame(bool shift, double expectedAngle)
    {
        var target = AnnotationPlacement.Rotate(new(120, 110), Ellipse.Center, 37.2);
        var edited = AnnotationArcGeometry.MoveEditHandle(Ellipse, ArcEditHandle.Rotation, target, shift);

        Assert.Equal(Ellipse.Center, edited.Center);
        Assert.Equal(Ellipse.StartAngle, edited.StartAngle);
        Assert.Equal(Ellipse.SweepAngle, edited.SweepAngle);
        AssertPoint(AnnotationPlacement.Rotate(Ellipse.AxisX, default, expectedAngle), edited.AxisX);
        AssertPoint(AnnotationPlacement.Rotate(Ellipse.AxisY, default, expectedAngle), edited.AxisY);
    }

    [Fact]
    public void EndpointCannotCloseArcOrJumpWhenPointerReachesCenter()
    {
        var axisArc = Ellipse with { StartAngle = 0, SweepAngle = 90 };
        Assert.Equal(axisArc, AnnotationArcGeometry.MoveEditHandle(axisArc, ArcEditHandle.End, axisArc.Center));
        Assert.Equal(axisArc, AnnotationArcGeometry.MoveEditHandle(axisArc, ArcEditHandle.End, axisArc.Center.Offset(200, 0)));
    }

    private static AnnotationArc Rotate(AnnotationArc arc, double angle) => arc with
    {
        AxisX = AnnotationPlacement.Rotate(arc.AxisX, default, angle),
        AxisY = AnnotationPlacement.Rotate(arc.AxisY, default, angle)
    };

    private static double PhysicalAngle(AnnotationArc arc, ArcEditHandle handle)
    {
        var point = AnnotationArcGeometry.EditHandlePoint(arc, handle).Offset(-arc.Center.X, -arc.Center.Y);
        double x = (point.X * arc.AxisX.X + point.Y * arc.AxisX.Y) / Math.Sqrt(arc.AxisX.X * arc.AxisX.X + arc.AxisX.Y * arc.AxisX.Y);
        double y = (point.X * arc.AxisY.X + point.Y * arc.AxisY.Y) / Math.Sqrt(arc.AxisY.X * arc.AxisY.X + arc.AxisY.Y * arc.AxisY.Y);
        return Math.Atan2(y, x) * 180 / Math.PI;
    }

    private static void AssertPoint(PdfPoint expected, PdfPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 8);
        Assert.Equal(expected.Y, actual.Y, 8);
    }
}
