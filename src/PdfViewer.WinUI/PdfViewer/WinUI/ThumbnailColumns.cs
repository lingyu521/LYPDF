// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace PdfViewer.WinUI;

internal static class ThumbnailColumns
{
    internal static int Count(double available, double width) =>
        double.IsFinite(available) && width > 0 ? Math.Max(1, (int)Math.Floor(available / width)) : 1;

    // The final offset is the end of the last row. Exclude rows touching
    // only the edge of the viewport. The renderer separately preloads one row.
    internal static (int First, int Last, int Columns) Visible(double[] tops, int columns, int count,
        double offset, double height)
    {
        if (tops.Length < 2 || count == 0) return (0, 0, columns);
        int start = Array.BinarySearch(tops, offset);
        int end = Array.BinarySearch(tops, offset + height);
        int first = Math.Clamp(start >= 0 ? start : ~start - 1, 0, tops.Length - 2);
        int after = Math.Clamp(end >= 0 ? end : ~end, first + 1, tops.Length - 1);
        return (first * columns, Math.Min(count, after * columns) - 1, columns);
    }
}
