using System.Linq;
using PdfViewer;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class TextLinePatternTests
{
	private static readonly TextLinePattern Pattern = new("TXT", 24, false, 6,
		new("Test", 2, 1, [[new(0, -.5), new(2, -.5), new(2, .5), new(0, .5)]]));

	[Fact]
	public void SpacingMeasuresClearPaperGapAndDoesNotDependOnConnectorStyle()
	{
		PdfPoint[] path = [new(0, 0), new(220, 0)];
		var solid = TextLineLayout.Create(path, Pattern);
		var dashed = TextLineLayout.Create(path, Pattern with { Dashed = true });
		Assert.True(solid.Labels.Count > 3);
		Assert.Equal(solid.Labels.ToArray(), dashed.Labels.ToArray());
		Assert.True(dashed.Strokes.Count > solid.Strokes.Count);
		for (int i = 1; i < solid.Labels.Count; i++)
			Assert.Equal(Pattern.SpacingPt, solid.Labels[i].Origin.X - solid.Labels[i-1].Map(12, 0).X, 8);
	}

	[Fact]
	public void ReverseDirectionAndACornerKeepWordsWholeAndReadable()
	{
		var layout = TextLineLayout.Create([new(100, 50), new(68, 50), new(68, 140)], Pattern);
		Assert.NotEmpty(layout.Labels);
		Assert.All(layout.Labels, word =>
		{
			var end = word.Map(12, 0);
			Assert.True(word.Ux > 0 || word.Uy < 0);
			Assert.True(word.Origin.Y == 50 && end.Y == 50 && word.Origin.X >= 68 && end.X <= 100 ||
				word.Origin.X == 68 && end.X == 68 && end.Y >= 50 && word.Origin.Y <= 140);
		});
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(7)]
	[InlineData(14)]
	[InlineData(42)]
	[InlineData(84)]
	public void DenseCollinearVerticesKeepTheSameLabelsAndStrokes(int count)
	{
		var points = Enumerable.Range(0, count + 1).Select(i => new PdfPoint(75 + 420d * i / count, 45)).ToArray();
		var original = points.ToArray();
		foreach (var name in new[] { "给水", "GAS", "HW" })
		foreach (bool dashed in new[] { false, true })
		{
			var pattern = Pattern with { Label = name, Dashed = dashed };
			var baseline = TextLineLayout.Create([points[0], points[^1]], pattern);
			var segmented = TextLineLayout.Create(points, pattern);
			Assert.NotEmpty(baseline.Labels);
			Assert.Equal(baseline.Labels.ToArray(), segmented.Labels.ToArray());
			Assert.Equal(baseline.Strokes.ToArray(), segmented.Strokes.ToArray());
			Assert.Equal(original, points);
		}
	}

	[Fact]
	public void ReversalsAndRealBendsRemainSeparate()
	{
		Assert.Empty(TextLineLayout.Create([new(0, 0), new(10, 0), new(0, 0)], Pattern).Labels);
		Assert.Empty(TextLineLayout.Create([new(0, 0), new(10, 0), new(20, 0.01)], Pattern).Labels);
	}

	[Fact]
	public void ShortAndDegenerateSegmentsDoNotEmitPartialWords()
	{
		var tiny = TextLineLayout.Create([new(0, 0), new(0, 0), new(3, 0)], Pattern);
		Assert.Empty(tiny.Labels);
		Assert.Single(tiny.Strokes);
		var shortLine = TextLineLayout.Create([new(10, 0), new(30, 0)], Pattern);
		Assert.Equal(14, Assert.Single(shortLine.Labels).Origin.X);
	}
}
