// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace PdfViewer.WinUI;

internal static class SearchResultLayout
{
    internal static int Delay(double intervalMs) => intervalMs < 30 ? 24 : intervalMs < 80 ? 10 : 0;

    internal static (double Name, double Size, double Date) Widths(double width, double ratio, double sizeWidth, double dateWidth)
    {
        double w = Math.Max(1, width);
        bool compact = w < 700;
        double size = Math.Min(compact ? 76 : sizeWidth, w * .20);
        double date = Math.Min(dateWidth > 0 ? Math.Clamp(dateWidth, 130, 260) : compact ? 136 : 160, w * .32);
        double room = w - date - size;
        double max = room - Math.Min(compact ? 130 : 170, room * .48);
        double min = Math.Min(compact ? 136 : 160, max);
        double name = Math.Clamp(w * (compact ? Math.Min(.30, ratio) : ratio), min, max);
        return (name, size, date);
    }

    internal readonly record struct FolderSlice(string Prefix, int Start, int End, string Suffix);

    internal static int CommonTail(string a, string b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && a[^(n + 1)] == b[^(n + 1)]) n++;
        return n;
    }

    // Validate as text only. Do not probe the filesystem from the filter panel.
    internal static string? ProjectPath(string value)
    {
        string path = value.Trim().Replace('/', '\\');
        if (path.Length is < 3 or > 32767 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(3).ContainsAny(":*?\"<>|".AsSpan())) return null;
        foreach (char c in path) if (char.IsControl(c)) return null;
        foreach (string part in path.Split('\\')) if (part is "." or "..") return null;
        try { return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or System.IO.IOException or NotSupportedException) { return null; }
    }

    // Keep source offsets for highlighting. If identical leaves would hide the
    // distinction, center the visible slice on the first difference from the end.
    internal static FolderSlice Slice(string folder, int budget, int common)
    {
        static int Cells(char c) => c > 255 ? 2 : 1;
        int start = folder.Length;
        int available = budget;
        while (start > 0 && (available -= Cells(folder[start - 1])) >= 0) start--;
        if (start == 0) return new("", 0, folder.Length, "");
        string prefix = folder.Length > 2 && folder[1] == ':' && budget >= 14 ? folder[..3] + "…" : "…";
        int end = folder.Length;
        int difference = folder.Length - common - 1;
        if (difference >= 3 && difference < start + prefix.Length)
        {
            int right = Math.Max(0, (budget - prefix.Length - 4) / 2);
            end = difference + 1;
            while (end < folder.Length && (right -= Cells(folder[end])) >= 0) end++;
            if (end < folder.Length && char.IsLowSurrogate(folder[end])) end++;
        }
        string suffix = end < folder.Length ? "…" : "";
        available = budget - prefix.Length - suffix.Length;
        start = end;
        while (start > 0 && (available -= Cells(folder[start - 1])) >= 0) start--;
        if (start < end && char.IsLowSurrogate(folder[start])) start++;
        if (start < 3) { prefix = ""; start = 0; }
        return new(prefix, start, end, suffix);
    }

    internal static string Tail(string folder, int budget)
    {
        var slice = Slice(folder, budget, 0);
        return slice.Prefix + folder[slice.Start..slice.End] + slice.Suffix;
    }
}
