using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer.Annotations;

// Glyph contours use em units, measured from the left edge and vertical center.
// All other dimensions are paper points and are independent of stroke weight.
public sealed record TextLineGlyph(string Family, double Width, double Height, List<List<PdfPoint>> Contours);
public sealed record TextLinePattern(string Label, double SpacingPt, bool Dashed, double FontPt, TextLineGlyph Glyph)
{
	// Revu rebuilds its private text component using an installed font after an endpoint edit.
	// The PDF appearance continues to use the original glyph contours.
	internal string EditorFontFamily => Glyph.Family == "Sarasa Fixed SC" && Label.Any(c => c > 127)
		? "Microsoft YaHei" : Glyph.Family;
	public const string DefaultLabel = "TXT";
	public const double DefaultFontPt = 6;
	public const double DefaultSpacingPt = 12 * 72 / 25.4;
	public const double MinSpacingPt = 0.5 * 72 / 25.4;
	public const double MaxSpacingPt = 1000 * 72 / 25.4;
	public static bool Supports(AnnotSpec a) => a.Type is ("line" or "polyline") && a.Measurement == null;
	public static bool ValidLabel(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 128 &&
		!text.Any(char.IsControl) && !text.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar);

	public bool IsValid() => ValidLabel(Label) && SpacingPt is >= MinSpacingPt and <= MaxSpacingPt &&
		FontPt is > 0 and <= 256 && Glyph is { Family.Length: > 0 and <= 80, Width: > 0 and <= 512, Height: > 0 and <= 8, Contours.Count: > 0 and <= 4096 }
		&& !Glyph.Family.Any(char.IsControl)
		&& Glyph.Contours.All(c => c is { Count: >= 3 and <= 32768 })
		&& Glyph.Contours.Sum(c => (long)c.Count) <= 32768
		&& Glyph.Contours.All(c => c.All(p => p.X >= -0.001 && p.X <= Glyph.Width + 0.001 &&
			Math.Abs(p.Y) <= Glyph.Height / 2 + 0.001));
}

public sealed class TextLineLayout
{
	public readonly record struct Stroke(PdfPoint Start, PdfPoint End);
	public readonly record struct LabelPlacement(PdfPoint Origin, double Ux, double Uy)
	{
		public PdfPoint Map(double x, double y) => Origin.Offset(Ux * x - Uy * y, Uy * x + Ux * y);
	}

	private readonly record struct Edge(PdfPoint Start, double From, double To, double Ux, double Uy)
	{
		public PdfPoint At(double s) => Start.Offset((s - From) * Ux, (s - From) * Uy);
	}

	public List<Stroke> Strokes { get; } = [];
	public List<LabelPlacement> Labels { get; } = [];

	public static TextLineLayout Create(IReadOnlyList<PdfPoint> path, TextLinePattern pattern)
	{
		var result = new TextLineLayout();
		if (!pattern.IsValid() || path.Count > 65536)
			throw new InvalidDataException("Invalid text line geometry.");
		var edges = new List<Edge>();
		double total = 0;
		for (int i = 1; i < path.Count; i++)
		{
			double dx = path[i].X - path[i - 1].X, dy = path[i].Y - path[i - 1].Y;
			double length = Math.Sqrt(dx * dx + dy * dy);
			if (!double.IsFinite(length)) throw new InvalidDataException("Invalid text line vertex.");
			if (length < 0.000001) continue;
			// Segment boundaries in a straight run should not split a label. Preserve the
			// editable vertices. Bound drift against the first tangent, even on long curves.
			double ux = dx / length, uy = dy / length;
			if (edges.Count > 0 && edges[^1] is var prior &&
				prior.Ux * ux + prior.Uy * uy > 0 &&
				Math.Abs(prior.Ux * uy - prior.Uy * ux) <= 1e-10 &&
				Math.Abs((path[i].X - prior.Start.X) * prior.Uy - (path[i].Y - prior.Start.Y) * prior.Ux) <= 1e-7)
				edges[^1] = prior with { To = total + length };
			else
				edges.Add(new(path[i - 1], total, total + length, ux, uy));
			total += length;
		}
		if (edges.Count == 0) return result;
		double word = pattern.Glyph.Width * pattern.FontPt;
		double spacing = pattern.SpacingPt;
		double gap = Math.Min(pattern.FontPt / 3, spacing / 6), run = spacing - 2 * gap;
		if (total / (word + spacing) > 32768 || pattern.Dashed && total / run > 65536)
			throw new InvalidDataException("Text line exceeds the repeat budget.");
		int edgeIndex = 0, strokeEdge = 0;
		double last = 0, start = run + gap;
		while (start + word <= total + 1e-7)
		{
			while (edgeIndex < edges.Count - 1 && start >= edges[edgeIndex].To - 1e-7) edgeIndex++;
			var edge = edges[edgeIndex];
			if (start + word > edge.To + 1e-7)
			{
				start = edge.To;
				if (++edgeIndex == edges.Count) break;
				continue;
			}
			Place(edge, start);
			start = last + run + gap;
		}
		// Keep a usable short label centered when one whole word fits.
		if (result.Labels.Count == 0)
		{
			var longest = edges.MaxBy(e => e.To - e.From);
			if (longest.To - longest.From >= word + 2 * gap)
				Place(longest, (longest.To + longest.From - word) / 2);
		}
		Connector(last, total);
		return result;

		void Place(Edge edge, double at)
		{
			Connector(last, Math.Max(last, at - gap));
			bool reverse = edge.Ux < -1e-9 || (Math.Abs(edge.Ux) < 1e-9 && edge.Uy > 0);
			double sign = reverse ? -1 : 1;
			result.Labels.Add(new(edge.At(reverse ? at + word : at), edge.Ux * sign, edge.Uy * sign));
			last = at + word + gap;
		}
		void Connector(double from, double to)
		{
			if (!pattern.Dashed) { Span(from, to); return; }
			// Three dashes and two gaps per full connector, independent of line width.
			double step = 3 * run / 8;
			for (double s = from; s < to - 1e-7; s += step)
				Span(s, Math.Min(s + run / 4, to));
		}
		void Span(double from, double to)
		{
			if (to <= from) return;
			while (strokeEdge < edges.Count - 1 && edges[strokeEdge].To <= from) strokeEdge++;
			for (int i = strokeEdge; i < edges.Count && edges[i].From < to; i++)
			{
				var edge = edges[i];
				result.Strokes.Add(new(edge.At(Math.Max(from, edge.From)), edge.At(Math.Min(to, edge.To))));
			}
		}
	}
}
