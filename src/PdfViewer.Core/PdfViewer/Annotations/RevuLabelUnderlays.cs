// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

// Filtered editable marks remain above page content too. Work in the same
// top-left page coordinates and list order as the managed flatten writer.
internal static class RevuLabelUnderlays
{
	internal static IEnumerable<FlattenMember> Members(FlattenItem item) =>
		item.Structure.Any(m => m.Type == "text")
			? item.Structure.Where(m => m.Type is "text" or "ellipse") : [];

	internal static void Protect(IReadOnlyDictionary<int, List<AnnotSpec>> pages,
		List<FlattenItem> items, CancellationToken token)
	{
		var labels = items.Select((item, row) => (item, row))
			.Where(e => e.item.Kind == "revu" && e.item.Protection != FlattenProtection.Incomplete)
			.SelectMany(e => Members(e.item)
				.Select(m => (e.item.Page, m.Id, e.row))).ToLookup(e => e.Page);
		if (labels.Count == 0) return;
		var foreground = items.Select((item, row) => (item, row))
			.Where(e => e.item.Kind is "line" or "polyline" or "image" or "stamp" or "snapshot" &&
				e.item.Protection == FlattenProtection.None)
			.ToDictionary(e => (e.item.Page, e.item.Members[0]), e => e.row);
		foreach (var group in labels)
		{
			// Materialize the lookup before replacing entries in the preflight list.
			var rows = group.ToDictionary(x => x.Id, x => x.row, StringComparer.Ordinal);
			var lower = new List<Outline>();
			var rims = new List<(string Id, Bounds Oval)>();
			foreach (var mark in pages[group.Key])
			{
				token.ThrowIfCancellationRequested();
				bool image = mark.Type is "stamp" or "snapshot";
				if (mark.Pts.Count < 2 && !(image && mark.StampBox.Width > 0 && mark.StampBox.Height > 0)) continue;
				if (!mark.HasCallout && rows.TryGetValue(mark.Id, out int row))
				{
					bool oval = mark.Type == "ellipse";
					var label = oval ? Bounds.Of(mark.Pts) : Bounds.Of(TextAnnotationGeometry.Frame(mark));
					if (oval) rims.Add((mark.Id, label));
					var item = items[row];
					var dependencies = item.Underlays.ToHashSet(StringComparer.Ordinal);
					foreach (var shape in lower)
						if (shape.Touches(label, oval) && !item.Members.Contains(shape.Id)) dependencies.Add(shape.Id);
					if (dependencies.Count != item.Underlays.Length)
						items[row] = item with { Underlays = [.. dependencies.Order(StringComparer.Ordinal)] };
					// Even a locked label can cover a different group higher in the stack.
					AddPaths(mark, lower);
					continue;
				}
				int start = lower.Count;
				AddPaths(mark, lower);
				// A retained number must not swallow the end of a later line.
				// Include only actual crossing segments and tips, not their whole envelope.
				if (rims.Count == 0 || !foreground.TryGetValue((group.Key, mark.Id), out int line)) continue;
				HashSet<string>? covered = null;
				for (int i = start; i < lower.Count; i++)
					foreach (var rim in rims)
						if (lower[i].Touches(rim.Oval, true))
							(covered ??= new(StringComparer.Ordinal)).Add(rim.Id);
				if (covered != null)
					items[line] = items[line] with { Underlays = [.. covered.Order(StringComparer.Ordinal)] };
			}
		}
	}

	// A symbol becomes page content as a unit. A lower image, fill or label
	// left in the annotation layer can cover even a member with no text.
	internal static void ProtectSymbols(IReadOnlyDictionary<int, List<AnnotSpec>> pages,
		List<FlattenItem> items, IReadOnlyList<ExternalPdfAnnotation> external, CancellationToken token)
	{
		var symbols = items.Select((item, row) => (item, row))
			.Where(e => e.item.Protection == FlattenProtection.None && e.item.Kind.StartsWith("draft:", StringComparison.Ordinal))
			.SelectMany(e => e.item.Members.Select(id => (e.item.Page, id, e.row))).ToLookup(e => e.Page);
		if (symbols.Count == 0) return;
		var native = external.Where(a => !a.IsReply && !a.IsCadShxText && (a.IsImageMarkup ||
			a.Subtype is PdfiumNative.FPDF_ANNOT_STAMP or PdfiumNative.FPDF_ANNOT_SQUARE or
				PdfiumNative.FPDF_ANNOT_CIRCLE or PdfiumNative.FPDF_ANNOT_FREETEXT))
			.ToLookup(a => a.Page);
		foreach (var sheet in symbols)
		{
			var rows = sheet.ToDictionary(e => e.id, e => e.row, StringComparer.Ordinal);
			var lower = new List<Outline>();
			foreach (var mark in pages[sheet.Key])
			{
				token.ThrowIfCancellationRequested();
				if (mark.Pts.Count >= 2 || mark.Type is "stamp" or "snapshot" &&
					mark.StampBox is { Width: > 0, Height: > 0 })
					AddPaths(mark, lower);
				if (!rows.TryGetValue(mark.Id, out int row) || mark.Pts.Count == 0) continue;
				var area = Bounds.Of(mark.Type == "text" ? TextAnnotationGeometry.Frame(mark) : mark.Pts);
				double r = Math.Max(0, mark.Thickness / 2);
				var box = new Bounds(area.Left - r, area.Top - r, area.Right + r, area.Bottom + r);
				var item = items[row];
				// A new, unsaved symbol has no source slot and is appended above
				// existing native objects. Never silently expand the user's selection.
				foreach (var retained in native[sheet.Key])
				{
					if (mark.SourceSlot >= 0 && retained.Index >= mark.SourceSlot) continue;
					var b = retained.Area;
					if (b.X < box.Right && b.X + b.Width > box.Left && b.Y < box.Bottom && b.Y + b.Height > box.Top)
						item = item with { Protection = FlattenProtection.Stacking };
				}
				var required = item.Underlays.ToHashSet(StringComparer.Ordinal);
				foreach (var shape in lower)
					if (shape.Touches(box, false) && !item.Members.Contains(shape.Id)) required.Add(shape.Id);
				items[row] = required.Count == item.Underlays.Length ? item :
					item with { Underlays = [.. required.Order(StringComparer.Ordinal)] };
			}
		}
	}

	private static void AddPaths(AnnotSpec mark, List<Outline> paths)
	{
		double radius = Math.Max(0, mark.Thickness / 2);
		void Add(IReadOnlyList<PdfPoint> points, bool closed = false, bool filled = false)
		{
			if (points.Count >= 2)
				paths.Add(new(mark.Id, points, Bounds.Of(points), radius, closed, filled));
		}

		switch (mark.Type)
		{
			case "stamp":
			case "snapshot":
				var box = mark.StampBox;
				var image = box.Width > 0 && box.Height > 0
					? new Bounds(box.X, box.Y, box.X + box.Width, box.Y + box.Height)
					: Bounds.Of(mark.Pts);
				Add(image.Corners(), true, true);
				break;
			case "ellipse":
				var bounds = Bounds.Of(mark.Pts);
				double rx = (bounds.Right - bounds.Left) / 2, ry = (bounds.Bottom - bounds.Top) / 2;
				var rim = new PdfPoint[64];
				for (int i = 0; i < rim.Length; ++i)
				{
					var (sin, cos) = Math.SinCos(Math.Tau * i / rim.Length);
					rim[i] = new(bounds.Left + rx * (1 + cos), bounds.Top + ry * (1 + sin));
				}
				Add(rim, true, mark.HasFillContent && mark.FillOpacity > 0);
				break;
			case "rect":
			case "polygon":
			case "line":
			case "polyline":
			case "pen":
				bool closed = mark.Type is "rect" or "polygon";
				IReadOnlyList<PdfPoint> path = mark.Type == "rect" ? Bounds.Of(mark.Pts).Corners() :
					mark.CurveSegments is { Count: > 0 } ? AnnotationCurveGeometry.Sample(mark).ToArray() : mark.Pts;
				Add(path, closed, closed && mark.HasFillContent && mark.FillOpacity > 0);
				if (mark.Type is "line" or "polyline")
				{
					if (mark.Arrow != ArrowStyles.None) Add(AnnotationStrokeGeometry.Arrow(path, mark.Arrow, mark.Thickness), true, true);
					if (mark.ArrowTail != ArrowStyles.None) Add(AnnotationStrokeGeometry.Arrow(path.Reverse().ToArray(), mark.ArrowTail, mark.Thickness), true, true);
				}
				break;
			case "text":
				var frame = TextAnnotationGeometry.Frame(mark);
				Add(frame, true, true);
				if (!mark.HasCallout) break;
				foreach (var leader in AnnotationCalloutGeometry.Leaders(mark, frame: frame))
				{
					Add(leader);
					Add(AnnotationCalloutGeometry.Arrow(mark, leader), true, true);
				}
				break;
		}
	}

	private readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
	{
		internal static Bounds Of(IReadOnlyList<PdfPoint> p) =>
			new(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y));

		internal PdfPoint[] Corners() => [new(Left, Top), new(Right, Top), new(Right, Bottom), new(Left, Bottom)];

		// Scale the oval to the unit circle and test the nearest point on
		// the finite segment. A line hitting only a box corner stays eligible.
		internal bool CrossesOval(PdfPoint a, PdfPoint b)
		{
			double rx = (Right - Left) / 2, ry = (Bottom - Top) / 2;
			if (rx <= 0 || ry <= 0) return Crosses(a, b);
			double x = (a.X - Left) / rx - 1, y = (a.Y - Top) / ry - 1;
			double dx = (b.X - a.X) / rx, dy = (b.Y - a.Y) / ry;
			double length2 = dx * dx + dy * dy;
			double t = length2 == 0 ? 0 : Math.Clamp(-(x * dx + y * dy) / length2, 0, 1);
			x += t * dx;
			y += t * dy;
			return x * x + y * y <= 1;
		}

		internal bool Crosses(PdfPoint a, PdfPoint b)
		{
			double entry = 0, exit = 1;
			return Clip(a.X, b.X - a.X, Left, Right) && Clip(a.Y, b.Y - a.Y, Top, Bottom);

			bool Clip(double start, double delta, double min, double max)
			{
				if (delta == 0) return start >= min && start <= max;
				double x = (min - start) / delta, y = (max - start) / delta;
				entry = Math.Max(entry, Math.Min(x, y));
				exit = Math.Min(exit, Math.Max(x, y));
				return entry <= exit;
			}
		}
	}

	private readonly record struct Outline(string Id, IReadOnlyList<PdfPoint> Points, Bounds Box,
		double Radius, bool Closed, bool Filled)
	{
		internal bool Touches(Bounds text, bool oval)
		{
			var b = new Bounds(text.Left - Radius, text.Top - Radius, text.Right + Radius, text.Bottom + Radius);
			if (Box.Right < b.Left || Box.Left > b.Right || Box.Bottom < b.Top || Box.Top > b.Bottom) return false;
			// A diagonal leader's empty bounding rectangle must not block an entire
			// cluster. For fills, also test containment when no edge enters the box.
			double x = (b.Left + b.Right) / 2, y = (b.Top + b.Bottom) / 2;
			bool inside = false;
			for (int i = Closed ? 0 : 1; i < Points.Count; i++)
			{
				var a = Points[i == 0 ? Points.Count - 1 : i - 1];
				var c = Points[i];
				if (oval ? b.CrossesOval(a, c) : b.Crosses(a, c)) return true;
				if (Filled && (a.Y > y) != (c.Y > y) &&
					x < (c.X - a.X) * (y - a.Y) / (c.Y - a.Y) + a.X)
					inside = !inside;
			}
			return inside;
		}
	}
}
