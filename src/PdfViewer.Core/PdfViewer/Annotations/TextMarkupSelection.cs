using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class TextMarkupSelection
{
	private static readonly int[] NeighborSteps = [1, -1, 2, -2];

	public static List<TextMarkupBand> Bands(ReadOnlySpan<PdfCharInfo> characters, double mediaHeight)
	{
		var directions = new Dictionary<int, (ReadingFrame Frame, List<PdfRect> Glyphs)>();
		for (int index = 0; index < characters.Length; index++)
		{
			var character = characters[index];
			if (character.Degenerate || character.Unicode <= 32)
				continue;

			double rotation = double.IsFinite(character.Rotation) ? character.Rotation : InferRotation(characters, index);
			int direction = ((int)Math.Round(rotation * 4) % 1440 + 1440) % 1440;
			if (!directions.TryGetValue(direction, out var group))
			{
				group = (new ReadingFrame(direction / 4.0), []);
				directions.Add(direction, group);
			}
			group.Glyphs.Add(group.Frame.GlyphBounds(character, mediaHeight));
		}

		var bands = new List<TextMarkupBand>();
		foreach (var (frame, glyphs) in directions.Values)
		{
			double[] heights = glyphs.Select(glyph => glyph.Height).Order().ToArray();
			double rowTolerance = Math.Max(0.5, heights[heights.Length / 2] * 0.5);
			var lines = new List<List<PdfRect>>();
			foreach (var glyph in glyphs.OrderBy(CenterY).ThenBy(glyph => glyph.X))
			{
				if (lines.Count == 0 || Math.Abs(CenterY(glyph) - CenterY(lines[^1][0])) > rowTolerance)
					lines.Add([glyph]);
				else
					lines[^1].Add(glyph);
			}
			foreach (var line in lines)
			{
				line.Sort((left, right) => left.X.CompareTo(right.X));
				var band = line[0];
				double maximumGap = Math.Max(1, line.Max(glyph => glyph.Height) * 0.8);
				for (int i = 1; i < line.Count; i++)
				{
					var glyph = line[i];
					if (glyph.X > band.X + band.Width + maximumGap)
					{
						bands.Add(frame.Band(band));
						band = glyph;
						continue;
					}
					band = Union(band, glyph);
				}
				bands.Add(frame.Band(band));
			}
		}
		return bands;

		static double CenterY(PdfRect glyph) => glyph.Y + glyph.Height / 2;
	}

	private static double InferRotation(ReadOnlySpan<PdfCharInfo> glyphs, int index)
	{
		var glyph = glyphs[index];
		foreach (int step in NeighborSteps)
		{
			int neighborIndex = index + step;
			if ((uint)neighborIndex >= (uint)glyphs.Length)
				continue;
			var neighbor = glyphs[neighborIndex];
			if (neighbor.Degenerate || neighbor.Unicode <= 32)
				continue;

			double dx = Math.Sign(step) * (neighbor.Cx - glyph.Cx);
			double dy = Math.Sign(step) * (glyph.Cy - neighbor.Cy);
			double distance = Math.Sqrt(dx * dx + dy * dy);
			double maximum = 3 * Math.Max(Math.Max(glyph.Width, glyph.Height), Math.Max(neighbor.Width, neighbor.Height));
			if (distance > 0.1 && distance <= maximum)
				return Math.Atan2(dy, dx) * 180 / Math.PI;
		}
		return 0;
	}

	private static PdfRect Union(PdfRect left, PdfRect right)
	{
		double x = Math.Min(left.X, right.X);
		double y = Math.Min(left.Y, right.Y);
		return new(x, y, Math.Max(left.X + left.Width, right.X + right.Width) - x,
			Math.Max(left.Y + left.Height, right.Y + right.Height) - y);
	}

	private readonly struct ReadingFrame(double rotation)
	{
		private readonly double _cos = Math.Cos(rotation * Math.PI / 180);
		private readonly double _sin = Math.Sin(rotation * Math.PI / 180);

		public PdfRect GlyphBounds(PdfCharInfo glyph, double mediaHeight)
		{
			double x = glyph.Cx;
			double y = mediaHeight - glyph.Cy;
			double along = x * _cos + y * _sin;
			double across = -x * _sin + y * _cos;
			double c = Math.Abs(_cos);
			double s = Math.Abs(_sin);
			double determinant = c * c - s * s;
			double width = (c * glyph.Width - s * glyph.Height) / determinant;
			double height = (c * glyph.Height - s * glyph.Width) / determinant;
			if (Math.Abs(determinant) < 0.1 || width <= 0.05 || height <= 0.05)
			{
				// Near 45° the page-aligned box only determines the sum of both local dimensions.
				double size = (glyph.Width + glyph.Height) / (c + s);
				width = size * 0.42;
				height = size - width;
			}
			return new(along - width / 2, across - height / 2, width, height);
		}

		public TextMarkupBand Band(PdfRect glyphs)
		{
			var quad = new TextMarkupQuad(Map(glyphs.X, glyphs.Y), Map(glyphs.X + glyphs.Width, glyphs.Y),
				Map(glyphs.X, glyphs.Y + glyphs.Height));
			var band = TextMarkupBand.FromQuad(quad, rotation);
			return rotation % 90 == 0 ? band with { Shape = null } : band;
		}

		private PdfPoint Map(double along, double across) =>
			new(along * _cos - across * _sin, along * _sin + across * _cos);
	}
}
