using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PdfViewer.Annotations;

/// <summary>A monochrome vector tile. Files with other graphics stay in the native annotation pass.</summary>
internal sealed class PdfHatchCell
{
	internal const int MaxBytes = 128 * 1024;
	private const int MaxSegments = 4096;
	private const NumberStyles CoordinateStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
	private static readonly char[] Whitespace = [' ', '\t', '\r', '\n', '\f'];

	private sealed record Segment(PdfPoint End, PdfPoint? Control1 = null, PdfPoint? Control2 = null);

	private sealed class Subpath(PdfPoint start)
	{
		internal PdfPoint Start { get; } = start;
		internal List<Segment> Segments { get; } = [];
		internal bool Closed { get; set; }
	}

	internal string Operators { get; }
	internal string Identity { get; }
	internal uint Color { get; }
	internal float LineWidth { get; }
	internal List<HatchElement> Elements { get; }

	private PdfHatchCell(string operators, float width, float height, uint color, float lineWidth, List<HatchElement> elements)
	{
		Operators = operators;
		Color = color;
		LineWidth = lineWidth;
		Elements = elements;
		Identity = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"{Number(width)} {Number(height)} {operators}")));
	}

	internal static PdfHatchCell? Read(nint annotation, float width, float height, uint background)
	{
		uint size = PdfiumNative.FPDFAnnot_GetLypdfHatchData(annotation, null, 0, out _);
		if (size is 0 or > MaxBytes)
			return null;
		byte[] raw = new byte[size];
		if (PdfiumNative.FPDFAnnot_GetLypdfHatchData(annotation, raw, size, out int flate) != size)
			return null;
		if (flate == 0)
			return Parse(Encoding.ASCII.GetString(raw), width, height, background);
		try
		{
			using var source = new MemoryStream(raw, writable: false);
			using var inflater = new ZLibStream(source, CompressionMode.Decompress);
			byte[] decoded = new byte[MaxBytes + 1];
			int written = inflater.ReadAtLeast(decoded, decoded.Length, false);
			return written > MaxBytes ? null : Parse(Encoding.ASCII.GetString(decoded, 0, written), width, height, background);
		}
		catch (InvalidDataException) { return null; }
	}

	internal static string Paint(string operators, uint color, double scale = 1)
	{
		string rgb = string.Join(' ', Number(PdfContentOps.R(color) / 255.0),
			Number(PdfContentOps.G(color) / 255.0), Number(PdfContentOps.B(color) / 255.0));
		string transform = scale == 1 ? "" : $"{Number(scale)} 0 0 {Number(scale)} 0 0 cm ";
		return $"{transform}{rgb} RG {rgb} rg {operators}";
	}

	internal static string WithBackground(string operators, uint color, double width, double height) =>
		$"{PdfContentOps.Rgb(color)} rg 0 0 {Number(width)} {Number(height)} re f {operators}";

	internal static PdfHatchCell? Parse(string text, float width, float height, uint background = 0)
	{
		if (text.Length is 0 or > MaxBytes || !float.IsFinite(width) || !float.IsFinite(height) ||
			width is < 0.05f or > 4096f || height is < 0.05f or > 4096f)
			return null;
		var operands = new double[6];
		int used = 0;
		int segments = 0;
		double maxCoordinate = Math.Max(width, height) * 8 + 12;
		var canonical = new StringBuilder(text.Length);
		var paths = new List<Subpath>();
		var elements = new List<HatchElement>();
		Subpath? current = null;
		double lineWidth = 1;
		float? appliedWidth = null;
		uint strokeColor = 0xff000000;
		uint fillColor = 0xff000000;
		uint? paintedColor = null;
		int backgroundPathEnd = -1;

		foreach (string op in text.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries))
		{
			if (double.TryParse(op, CoordinateStyle, CultureInfo.InvariantCulture, out double value))
			{
				if (used == operands.Length || !double.IsFinite(value) || Math.Abs(value) > maxCoordinate)
					return null;
				operands[used++] = value;
				continue;
			}
			bool fullBackgroundRectangle = false;
			switch (op)
			{
				case "RG" or "rg" or "G" or "g":
					int components = op.Length == 2 ? 3 : 1;
					if (used != components || operands.Take(components).Any(n => n is < 0 or > 1))
						return null;
					uint color = 0xff000000u | (Byte(operands[0]) << 16) |
						(Byte(operands[components == 3 ? 1 : 0]) << 8) | Byte(operands[components == 3 ? 2 : 0]);
					if (op is "RG" or "G") strokeColor = color;
					else fillColor = color;
					used = 0;
					continue;
				case "w":
					if (used != 1 || operands[0] is < 0 or > 32)
						return null;
					lineWidth = operands[0];
					break;
				case "m":
					if (used != 2 || ++segments > MaxSegments) return null;
					current = new Subpath(Point(0));
					paths.Add(current);
					break;
				case "l":
					if (used != 2 || current is not { Closed: false } || ++segments > MaxSegments) return null;
					current.Segments.Add(new Segment(Point(0)));
					break;
				case "c":
					if (used != 6 || current is not { Closed: false } || ++segments > MaxSegments) return null;
					current.Segments.Add(new Segment(Point(4), Point(0), Point(2)));
					break;
				case "h":
					if (used != 0 || current == null) return null;
					current.Closed = true;
					break;
				case "re":
					if (used != 4 || (segments += 4) > MaxSegments) return null;
					fullBackgroundRectangle = paths.Count == 0 && canonical.Length == 0 && background != 0 &&
						fillColor == background && Math.Abs(operands[0]) < 0.0001 && Math.Abs(operands[1]) < 0.0001 &&
						Math.Abs(operands[2] - width) < 0.0001 && Math.Abs(operands[3] - height) < 0.0001;
					var p = Point(0);
					double x = p.X + operands[2], y = p.Y + operands[3];
					if (Math.Abs(x) > maxCoordinate || Math.Abs(y) > maxCoordinate)
						return null;
					current = new Subpath(p) { Closed = true };
					current.Segments.AddRange([new Segment(new PdfPoint(x, p.Y)), new Segment(new PdfPoint(x, y)),
						new Segment(new PdfPoint(p.X, y))]);
					paths.Add(current);
					break;
				case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
					if (used != 0 || current == null) return null;
					if (op == "f" && canonical.Length == backgroundPathEnd && fillColor == background)
					{
						// Revu writes an optional full-cell background before the hatch.
						// Only remove a background that agrees with the annotation's /IC.
						canonical.Clear();
						paths.Clear();
						current = null;
						backgroundPathEnd = -1;
						background = 0;
						continue;
					}
					bool stroke = op is "S" or "s" or "B" or "B*" or "b" or "b*";
					bool fill = op is not ("S" or "s");
					if (paths.Count > 1 && op.EndsWith('*'))
						return null;
					if ((stroke && !UseColor(strokeColor)) || (fill && !UseColor(fillColor)))
						return null;
					if (stroke)
					{
						if (appliedWidth is { } previous && Math.Abs(previous - lineWidth) > 0.00001)
							return null;
						appliedWidth = (float)lineWidth;
					}
					if (op is "s" or "b" or "b*")
						current.Closed = true;
					foreach (var path in paths)
					{
						if (fill && !AddFill(path)) return null;
						if (stroke) AddStroke(path);
					}
					paths.Clear();
					current = null;
					break;
				default:
					return null;
			}
			for (int i = 0; i < used; i++)
				canonical.Append(Number(operands[i])).Append(' ');
			canonical.Append(op).Append(' ');
			if (fullBackgroundRectangle)
				backgroundPathEnd = canonical.Length;
			used = 0;
		}
		return used != 0 || paths.Count != 0 || elements.Count == 0 || paintedColor == null
			? null : new PdfHatchCell(canonical.ToString(), width, height, paintedColor.Value, appliedWidth ?? 0.8f, elements);

		bool UseColor(uint color)
		{
			paintedColor ??= color;
			return paintedColor == color;
		}

		PdfPoint Point(int i) => new(operands[i], operands[i + 1]);
		float ScreenY(double y) => (float)(height - y);

		void AddStroke(Subpath path)
		{
			var at = path.Start;
			foreach (var segment in path.Segments)
			{
				if (segment.Control1 is { } a && segment.Control2 is { } b)
					elements.Add(new HatchBezier
					{
						X0 = (float)at.X, Y0 = ScreenY(at.Y), C1x = (float)a.X, C1y = ScreenY(a.Y),
						C2x = (float)b.X, C2y = ScreenY(b.Y), X3 = (float)segment.End.X, Y3 = ScreenY(segment.End.Y)
					});
				else if (!at.Equals(segment.End))
					AddLine(at, segment.End);
				at = segment.End;
			}
			if (path.Closed && !at.Equals(path.Start))
				AddLine(at, path.Start);
		}

		void AddLine(PdfPoint a, PdfPoint b) => elements.Add(new HatchLine
		{
			X1 = (float)a.X, Y1 = ScreenY(a.Y), X2 = (float)b.X, Y2 = ScreenY(b.Y)
		});

		bool AddFill(Subpath path)
		{
			if (path.Segments.All(segment => segment.Control1 == null))
			{
				if (path.Segments.Count < 2)
					return true;
				if (paths.Count > 1)
					return false;
				var polygon = new List<float> { (float)path.Start.X, ScreenY(path.Start.Y) };
				foreach (var segment in path.Segments)
				{
					polygon.Add((float)segment.End.X);
					polygon.Add(ScreenY(segment.End.Y));
				}
				elements.Add(new HatchPolygon { Pts = polygon.ToArray() });
				return true;
			}
			if (!TryEllipse(path, out var center, out float rx, out float ry))
				return false;
			if (Math.Abs(rx - ry) < 0.001)
				elements.Add(new HatchCircle { Cx = (float)center.X, Cy = ScreenY(center.Y), R = rx });
			else
				elements.Add(new HatchEllipse { Cx = (float)center.X, Cy = ScreenY(center.Y), Rx = rx, Ry = ry, Fill = true });
			return true;
		}
	}

	private static bool TryEllipse(Subpath path, out PdfPoint center, out float rx, out float ry)
	{
		center = default;
		rx = ry = 0;
		if (path.Segments.Count != 4 || path.Segments.Any(segment => segment.Control1 == null) ||
			!path.Segments[^1].End.Equals(path.Start))
			return false;
		var ends = path.Segments.Select(segment => segment.End).ToArray();
		double left = ends.Min(p => p.X), right = ends.Max(p => p.X);
		double bottom = ends.Min(p => p.Y), top = ends.Max(p => p.Y);
		rx = (float)((right - left) / 2);
		ry = (float)((top - bottom) / 2);
		double cx = (right + left) / 2, cy = (top + bottom) / 2;
		center = new PdfPoint(cx, cy);
		if (rx <= 0 || ry <= 0 || ends.Count(p => Math.Abs(p.X - cx) <= 0.01) != 2 ||
			ends.Count(p => Math.Abs(p.Y - cy) <= 0.01) != 2)
			return false;

		// A four-segment path with the same extrema can still contain arbitrary
		// curves. Only show it as an ellipse if its controls follow the four arcs.
		const double tangent = 0.55228475;
		double tolerance = 0.02 + Math.Max(rx, ry) * 0.02;
		var start = path.Start;
		double winding = 0;
		foreach (var segment in path.Segments)
		{
			var end = segment.End;
			double cross = (start.X - cx) * (end.Y - cy) - (start.Y - cy) * (end.X - cx);
			if (Math.Abs(cross) < rx * ry * 0.9 || winding * cross < 0)
				return false;
			winding = cross;
			var c1 = segment.Control1!.Value;
			var c2 = segment.Control2!.Value;
			if (Math.Abs(c1.X - start.X - tangent * (end.X - cx)) > tolerance ||
				Math.Abs(c1.Y - start.Y - tangent * (end.Y - cy)) > tolerance ||
				Math.Abs(c2.X - end.X - tangent * (start.X - cx)) > tolerance ||
				Math.Abs(c2.Y - end.Y - tangent * (start.Y - cy)) > tolerance)
				return false;
			start = end;
		}
		return true;
	}

	private static uint Byte(double value) => (uint)Math.Round(value * 255);
	internal static string Number(double value) => (value == 0 ? 0 : value).ToString("0.#####", CultureInfo.InvariantCulture);
}
