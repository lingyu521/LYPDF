// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PdfViewer;

/// <summary>Object and insertion hit testing in unrotated, top-down PDF page coordinates.</summary>
public static class PdfContentInteraction
{
	public static PdfContentObject? Pick(IReadOnlyList<PdfContentObject> objects, PdfPoint point,
		double tolerance, Func<PdfContentObject, bool> matches) =>
		Pick(objects, point, tolerance, 0, null, matches).Object;

	// Both the dashed hints and the selection use the object's whole rectangle,
	// including the blank end of a paragraph's shorter lines.
	public static (PdfContentObject? Object, bool OnFrame) PickWithFrame(
		IReadOnlyList<PdfContentObject> objects, PdfPoint point, double pageUnitsPerDip,
		PdfContentObject? selected, Func<PdfContentObject, bool> matches) =>
		Pick(objects, point, 2 * pageUnitsPerDip, 4 * pageUnitsPerDip, selected, matches);

	private static (PdfContentObject? Object, bool OnFrame) Pick(IReadOnlyList<PdfContentObject> objects,
		PdfPoint point, double tolerance, double frameTolerance, PdfContentObject? selected,
		Func<PdfContentObject, bool> matches)
	{
		// A frame/path painted over a label often spans the whole drawing. Its box
		// is not evidence that the user clicked the path rather than the text.
		PdfContentObject? graphic = null, text = null, frame = null;
		double best = double.PositiveInfinity, nearest = double.PositiveInfinity;
		bool outside = false;
		for (int i = objects.Count - 1; i >= 0; i--)
		{
			var item = objects[i];
			if (item.Kind != PdfContentKind.Text)
			{
				if (graphic == null && item.Contains(point, tolerance) && matches(item)) graphic = item;
				continue;
			}
			bool active = ReferenceEquals(item, selected);
			if (!item.Contains(point, Math.Max(tolerance, frameTolerance) + (active ? .5 : 0)) || !matches(item)) continue;
			if (frameTolerance > 0)
			{
				var b = item.Bounds;
				double w = active ? Math.Max(.5, b.Width) : b.Width;
				double h = active ? Math.Max(.5, b.Height) : b.Height;
				double x = Math.Min(point.X - b.X, b.X + w - point.X);
				double y = Math.Min(point.Y - b.Y, b.Y + h - point.Y);
				bool outer = x < 0 || y < 0;
				// Keep space for the insertion cursor even on a tiny label.
				double distance = outer ? double.Hypot(Math.Min(x, 0), Math.Min(y, 0)) : Math.Min(x, y);
				bool onFrame = outer ? distance <= frameTolerance
					: x <= Math.Min(tolerance, w * .2) || y <= Math.Min(tolerance, h * .2);
				// An inside edge beats an adjacent frame's outside reach.
				if (onFrame && (frame == null || (outside && !outer) ||
					(outside == outer && (distance < nearest || (active && distance == nearest)))))
				{
					(frame, nearest, outside) = (item, distance, outer);
				}
			}
			if (best == 0 || !item.Contains(point, tolerance)) continue;
			// Don't let the empty tail of a short paragraph line mask another object.
			if (item.TextLines.Count == 0) Consider(item);
			else foreach (var line in item.TextLines) Consider(line);

			void Consider(PdfContentObject line)
			{
				var box = line.Bounds;
				double dx = Math.Max(0, Math.Max(box.X - point.X, point.X - box.X - box.Width));
				double dy = Math.Max(0, Math.Max(box.Y - point.Y, point.Y - box.Y - box.Height));
				double distance = dx * dx + dy * dy;
				if (distance > tolerance * tolerance || distance >= best) return;
				if (line.TextPlacement is { } placement && line.EffectiveFontSize > 0 &&
					TryProject(placement, point, out _, out double down) &&
					(down < -1.25 * line.EffectiveFontSize - tolerance || down > 0.45 * line.EffectiveFontSize + tolerance))
					return;
				text = item;
				best = distance;
			}
			if (best == 0 && frameTolerance == 0) break;
		}
		// The outer reach must not steal a click inside a neighbouring line.
		if (frame != null && (!outside || best > 0)) return (frame, true);
		return (text ?? graphic, false);
	}

	// The second press can still start a move. Commit a double click only after
	// release, and only on the object of the preceding stationary click.
	public static bool IsRepeatClick(int previous, int current, long elapsedMs, double dx, double dy) =>
		previous == current && elapsedMs is >= 0 and <= 500 && Math.Abs(dx) < 4 && Math.Abs(dy) < 4;

	public static bool IsDrag(double dx, double dy) => dx * dx + dy * dy >= 9;

	public static (double X, double Y) ResizeScale(PdfRect bounds, PdfPoint delta, bool keepAspect)
	{
		// Preserve the pointer's grab offset. Simply clicking off-centre on the
		// handle must never scale or dirty the selected object.
		double sx = bounds.Width > 0.01 ? Math.Clamp(1 + delta.X / bounds.Width, 0.05, 20) : 1;
		double sy = bounds.Height > 0.01 ? Math.Clamp(1 + delta.Y / bounds.Height, 0.05, 20) : 1;
		if (bounds.Width <= 0.01) sx = sy;
		if (bounds.Height <= 0.01) sy = sx;
		if (keepAspect)
		{
			double factor = Math.Abs(sx - 1) > Math.Abs(sy - 1) ? sx : sy;
			return (factor, factor);
		}
		return (sx, sy);
	}

	// PDF glyph positions are independent of the system font that the hidden
	// input control uses. Resolve both axes, including rotated and sheared text.
	private static bool TryProject(PdfTextPlacement placement, PdfPoint point, out double x, out double y)
	{
		var u = placement.XAxis;
		var v = placement.DownAxis;
		double det = u.X * v.Y - u.Y * v.X;
		double dx = point.X - placement.Baseline.X;
		double dy = point.Y - placement.Baseline.Y;
		x = (dx * v.Y - dy * v.X) / det;
		y = (u.X * dy - u.Y * dx) / det * Math.Sqrt(v.X * v.X + v.Y * v.Y);
		return double.IsFinite(x) && double.IsFinite(y);
	}

	public static (int Index, int Line) CaretAt(PdfTextEditGeometry geometry, PdfTextPlacement placement,
		PdfPoint point, double pointSize)
	{
		if (geometry.Carets.Count == 0 || !TryProject(placement, point, out double x, out double y))
			return (0, -1);
		int lineIndex = -1;
		double nearest = double.PositiveInfinity;
		for (int i = 0; i < geometry.Lines.Count; i++)
		{
			if (!TryProject(placement, geometry.Lines[i].Baseline, out _, out double baseline)) continue;
			// Compare to the middle of the printed line, not the bottom of a glyph.
			double distance = Math.Abs(y - (baseline - pointSize * 0.35));
			if (distance < nearest) (nearest, lineIndex) = (distance, i);
		}
		var line = lineIndex < 0 ? null : geometry.Lines[lineIndex];
		int start = line?.Start ?? 0;
		int end = start + (line?.Length ?? geometry.Text.Length);
		int closest = start;
		nearest = double.PositiveInfinity;
		foreach (int index in StringInfo.ParseCombiningCharacters(geometry.Text))
			if (index >= start && index < end && index < geometry.Carets.Count)
				Test(index, geometry.Carets[index]);
		Test(end, line?.End ?? geometry.Carets[^1]);
		return (closest, lineIndex);

		void Test(int index, PdfPoint caret)
		{
			if (!TryProject(placement, caret, out double at, out _)) return;
			double distance = Math.Abs(at - x);
			bool ink = index < geometry.Text.Length && !char.IsWhiteSpace(geometry.Text[index]);
			if (distance < nearest - 1e-6 || (Math.Abs(distance - nearest) <= 1e-6 && ink))
				(nearest, closest) = (distance, index);
		}
	}

	public static bool SameText(string a, string b) =>
		a == b || a.ReplaceLineEndings("\n") == b.ReplaceLineEndings("\n");

	public static (int Start, int Length) EraseRange(string text, int start, int length, bool backspace)
	{
		start = Math.Clamp(start, 0, text.Length);
		int end = start + Math.Clamp(length, 0, text.Length - start);
		if (end == start)
		{
			if (backspace) start = Math.Max(0, start - 1);
			else end = Math.Min(text.Length, end + 1);
		}
		start = PdfTextSelectionMap.SnapIndex(text, start);
		end = PdfTextSelectionMap.SnapIndex(text, end, trailingBias: true);
		return (start, end - start);
	}

	// After editing, text width and PDF object indices can both change. Never
	// move a replacement unless its new text and original anchor uniquely match.
	public static PdfContentObject? FindEditedText(IReadOnlyList<PdfContentObject> objects,
		PdfContentObject original, string draft)
	{
		if (original.TextPlacement is not { } origin || string.IsNullOrWhiteSpace(draft)) return null;
		PdfContentObject? found = null;
		foreach (var item in objects)
		{
			if (item.Kind != PdfContentKind.Text || item.TextPlacement is not { } current ||
				!(Math.Abs(origin.Baseline.X - current.Baseline.X) <= .05) ||
				!(Math.Abs(origin.Baseline.Y - current.Baseline.Y) <= .05) || !SameText(item.Text, draft)) continue;
			if (found != null) return null;
			found = item;
		}
		return found;
	}

	// Re-reading a saved PDF can split or merge runs. Never select the neighbour
	// just because it now occupies the previous object index.
	public static PdfContentObject? FindMovedText(IReadOnlyList<PdfContentObject> objects,
		PdfContentObject original, PdfPoint delta)
	{
		PdfContentObject? found = null;
		foreach (var item in objects)
		{
			if (item.Kind != PdfContentKind.Text || !SameText(item.Text, original.Text) ||
				Math.Abs(original.Bounds.X + delta.X - item.Bounds.X) > 0.05 ||
				Math.Abs(original.Bounds.Y + delta.Y - item.Bounds.Y) > 0.05 ||
				Math.Abs(original.Bounds.Width - item.Bounds.Width) > 0.05 ||
				Math.Abs(original.Bounds.Height - item.Bounds.Height) > 0.05) continue;
			if (found != null) return null;
			found = item;
		}
		return found;
	}
}
