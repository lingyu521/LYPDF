// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace PdfViewer.WinUI;

// One integer link per object. Each object is stored once at the smallest
// scale covering its extent. Queries include the preceding cell at each scale.
internal sealed class ContentPageIndex
{
    private readonly IReadOnlyList<PdfContentObject> _items;
    private readonly int[] _next;
    private readonly int[][] _heads = new int[7][];
    private readonly double _unit;

    internal ContentPageIndex(IReadOnlyList<PdfContentObject> items, double width, double height)
    {
        _items = items;
        _next = new int[items.Count];
        _unit = Math.Max(1, Math.Max(width, height) / 64);
        for (int l = 0; l < 7; l++) _heads[l] = new int[2 * (64 >> l) * (64 >> l)];
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var b = items[i].Bounds;
            int level = 0;
            while (level < 6 && Math.Max(b.Width, b.Height) > _unit * (1 << level)) level++;
            int cell = Cell(b.X, level) + Cell(b.Y, level) * (64 >> level);
            if (items[i].Kind != PdfContentKind.Text) cell += _heads[level].Length / 2;
            _next[i] = _heads[level][cell];
            _heads[level][cell] = i + 1;
        }
    }

    private int Cell(double value, int level) =>
        (int)Math.Clamp(Math.Floor(value / (_unit * (1 << level))), 0, (64 >> level) - 1);

    internal IEnumerable<int> Query(PdfRect region, bool textOnly = false)
    {
        double right = region.X + region.Width, bottom = region.Y + region.Height;
        for (int group = 0; group < (textOnly ? 1 : 2); group++)
        for (int l = 0; l < 7; l++)
        {
            int lastX = Cell(right, l), lastY = Cell(bottom, l);
            for (int y = Math.Max(0, Cell(region.Y, l) - 1); y <= lastY; y++)
            for (int x = Math.Max(0, Cell(region.X, l) - 1); x <= lastX; x++)
            for (int i = _heads[l][group * (_heads[l].Length / 2) + y * (64 >> l) + x] - 1; i >= 0; i = _next[i] - 1)
            {
                var b = _items[i].Bounds;
                if (b.X <= right && b.Y <= bottom && b.X + b.Width >= region.X && b.Y + b.Height >= region.Y)
                    yield return i;
            }
        }
    }

    // Cycle in source order without allocating an array of visible objects.
    internal PdfContentObject? NextText(PdfRect view, PdfContentObject? current)
    {
        if (!(view.Width > 0 && view.Height > 0)) return null;
        int first = int.MaxValue, next = int.MaxValue, last = current?.Index ?? -1;
        foreach (int i in Query(view, textOnly: true))
        {
            var item = _items[i];
            var b = item.Bounds;
            if (item.TextRestriction == PdfTextEditRestriction.Empty || !(b.Width > 0 && b.Height > 0) ||
                b.X >= view.X + view.Width || b.Y >= view.Y + view.Height ||
                b.X + b.Width <= view.X || b.Y + b.Height <= view.Y ||
                (item.Text.Length != 0 && string.IsNullOrWhiteSpace(item.Text))) continue;
            if (first == int.MaxValue || item.Index < _items[first].Index) first = i;
            if (item.Index > last && (next == int.MaxValue || item.Index < _items[next].Index)) next = i;
        }
        if (next == int.MaxValue) next = first;
        if (next == int.MaxValue) return null;
        return current?.Index == _items[next].Index ? current : _items[next];
    }

    internal IReadOnlyList<PdfContentObject> Nearby(PdfTextEditGeometry geometry, out bool limited)
    {
        limited = false;
        double x = double.PositiveInfinity, y = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (var b in geometry.CharacterBounds)
        {
            x = Math.Min(x, b.X);
            y = Math.Min(y, b.Y);
            right = Math.Max(right, b.X + b.Width);
            bottom = Math.Max(bottom, b.Y + b.Height);
        }
        if (!double.IsFinite(x + y + right + bottom)) return [];
        var result = new List<PdfContentObject>();
        foreach (int i in Query(new PdfRect(x - 1, y - 1, right - x + 2, bottom - y + 2)))
        {
            if (result.Count == 8192) { limited = true; break; }
            result.Add(_items[i]);
        }
        return result;
    }

    internal IReadOnlyList<PdfContentObject> Hit(PdfPoint point, double units, bool textOnly = false)
    {
        double r = 4 * units + .5;
        var hits = new List<int>();
        foreach (int i in Query(new PdfRect(point.X - r, point.Y - r, 2 * r, 2 * r), textOnly))
        {
            // Preserve z order even on pathological stacks, without a second page-sized list.
            if (hits.Count == 4096) return _items;
            hits.Add(i);
        }
        hits.Sort();
        return hits.ConvertAll(i => _items[i]);
    }
}
