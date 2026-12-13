using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class FreehandGeometryTests
{
    private const double Step = 0.35;

    [Fact]
    public void PixelStaircaseLosesOscillationWithoutMovingEitherEnd()
    {
        var raw = Enumerable.Range(0, 121).Select(i => new PdfPoint(i, Math.Round(i / 3d))).ToArray();
        var ink = FreehandGeometry.Smooth(raw, Step);
        Assert.Equal(raw[0], ink[0]);
        Assert.Equal(raw[^1], ink[^1]);
        Assert.True(ink.Count < raw.Length);
        Assert.All(ink, p => Assert.InRange(Math.Abs(p.Y - p.X / 3), 0, 0.35));
        Assert.InRange(TotalTurn(ink), 0, 0.25);
    }

    [Fact]
    public void QuantizedLoopKeepsItsRadiusAndWinding()
    {
        var samples = Enumerable.Range(0, 241)
            .Select(i => new PdfPoint(Math.Round(42 * Math.Cos(i * Math.PI / 120)),
                                      Math.Round(42 * Math.Sin(i * Math.PI / 120)))).ToArray();
        var ink = FreehandGeometry.Smooth(samples, Step);
        Assert.Equal(samples[0], ink[0]);
        Assert.Equal(ink[0], ink[^1]);
        Assert.All(ink, p => Assert.InRange(Math.Sqrt(p.X * p.X + p.Y * p.Y), 41, 43));
        Assert.InRange(TotalTurn(ink), 5.8, 7.2);
        Assert.True(ink.Zip(ink.Skip(1), (a, b) => a.X * b.Y - a.Y * b.X).Sum() > 0);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public void SmallHandwrittenLoopsKeepAnOpenCenter(int radius)
    {
        var raw = Enumerable.Range(0, 6 * radius + 1)
            .Select(i => new PdfPoint(radius * Math.Cos(i * Math.PI / (3 * radius)),
                                      radius * Math.Sin(i * Math.PI / (3 * radius)))).ToArray();
        var ink = FreehandGeometry.Smooth(raw, Step);
        Assert.True(ink.Count >= 6);
        Assert.All(ink, p => Assert.True(Math.Sqrt(p.X * p.X + p.Y * p.Y) > radius * 0.55));
        Assert.True(ink.Min(p => p.Y) < -radius * 0.6 && ink.Max(p => p.Y) > radius * 0.6);
    }

    [Fact]
    public void ADeliberateCornerAndReversalAreNotRoundedAway()
    {
        var points = Enumerable.Range(0, 31).Select(i => new PdfPoint(i, 0))
            .Concat(Enumerable.Range(1, 30).Select(i => new PdfPoint(30, i)))
            .Append(new PdfPoint(30, 0)).ToArray();
        Assert.Equal(new PdfPoint[] { new(0, 0), new(30, 0), new(30, 30), new(30, 0) },
            FreehandGeometry.Smooth(points, Step));
    }

    [Fact]
    public void StrokeShapeTracksPhysicalScaleAndUnevenSampling()
    {
        var raw = Enumerable.Range(0, 121).Where(i => i < 72 || i % 7 == 1)
            .Select(i => new PdfPoint(i, 20 * Math.Sin(.06 * i))).ToArray();
        var ink = FreehandGeometry.Smooth(raw, Step);
        var zoomed = FreehandGeometry.Smooth(raw.Select(p => new PdfPoint(p.X * 4, p.Y * 4)).ToArray(), Step * 4);
        Assert.Equal(ink.Select(p => new PdfPoint(p.X * 4, p.Y * 4)), zoomed);
        Assert.All(ink, p => Assert.InRange(Math.Abs(p.Y - 20 * Math.Sin(.06 * p.X)), 0, 1.5));
        Assert.All(ink.Zip(ink.Skip(1)), pair => Assert.True(pair.Second.X > pair.First.X));
    }

    [Fact]
    public void HandlesTapInvalidSamplesAndSubThresholdRelease()
    {
        PdfPoint a = new(5, 3), b = new(25, 6), up = new(25.01, 6), invalid = new(double.NaN, 1);
        Assert.Empty(FreehandGeometry.Smooth([invalid], Step));
        Assert.Equal(new[] { a }, FreehandGeometry.Smooth([a, a, invalid], Step));
        Assert.Equal(new[] { a, b }, FreehandGeometry.Smooth([invalid, a, a, b, invalid], Step));
        var stroke = FreehandGeometry.Smooth([a, invalid, new(11, 2), b, up], Step);
        Assert.Equal(up, stroke[^1]);
        Assert.All(stroke, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Fact]
    public void SparseAndLongStrokesDoNotExpandWithDistance()
    {
        var straight = Enumerable.Range(0, 10000).Select(i => new PdfPoint(i * 3, i)).ToArray();
        Assert.Equal(new[] { straight[0], straight[^1] }, FreehandGeometry.Smooth(straight, Step));
        var sparse = FreehandGeometry.Smooth([new(0, 0), new(10, 1), new(20, -1), new(30, 0)], Step);
        Assert.InRange(sparse.Max(p => Math.Abs(p.Y)), 0.1, 0.99);
        var large = FreehandGeometry.Smooth([new(0, 0), new(1e6, 1e5), new(2e6, 0)], Step);
        Assert.InRange(large.Count, 3, 10);
    }

    private static double TotalTurn(IReadOnlyList<PdfPoint> points)
    {
        double total = 0;
        for (int i = 1; i + 1 < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            var c = points[i + 1];
            double x = b.X - a.X, y = b.Y - a.Y, u = c.X - b.X, v = c.Y - b.Y;
            total += Math.Abs(Math.Atan2(x * v - y * u, x * u + y * v));
        }
        return total;
    }
}
