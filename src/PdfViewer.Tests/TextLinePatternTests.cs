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
