// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using PdfViewer.Annotations;

namespace PdfViewer.Navigation;

// Preorder rows deliberately exclude bookmark actions, payloads and object graphs.
public readonly record struct QuickFindBookmark(int Depth, int Page, string Title, string ActionType);

public sealed record QuickFindResult(int Page, string Label, string Drawing, string Path);

/// <summary>Search metadata already available in the reader. All page indices are zero based.</summary>
public sealed class QuickFindIndex
{
    public const int MaxBookmarks = 10_000;
    public const int MaxDepth = 128;
    public const int MaxFields = 20_000;
    public const int MaxQuery = 160;
    private const int MaxCharacters = 2 * 1024 * 1024;
    private const int MaxEntries = 100_000;
    private const int MaxText = 512;
    private const int MaxPath = 2048;

    private sealed class Entry
    {
        internal string Label = "";
        internal string LabelKey = "";
        internal string Drawing = "";
        internal string Key = "";
        internal List<(string Path, string Key)>? Paths;
    }

    private readonly int _count;
    private readonly Dictionary<int, Entry> _entries = new();
    private int _remaining = MaxCharacters;
    public bool IsPartial { get; private set; }

    private QuickFindIndex(int pageCount) => _count = pageCount;

    public static QuickFindIndex NumbersOnly(int pageCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);
        return new QuickFindIndex(pageCount);
    }

    public static QuickFindIndex Build(int pageCount, Func<int, string> labelAt,
        IEnumerable<QuickFindBookmark> bookmarks, IEnumerable<(int Page, string Text)> fields,
        CancellationToken token = default)
    {
        var index = NumbersOnly(pageCount);
        for (int page = 0; page < pageCount; page++)
        {
            token.ThrowIfCancellationRequested();
            string label = index.Text(labelAt(page));
            if (label.Length == 0) continue;
            if (!index.Reserve(label.Length)) break;
            index.EntryFor(page).Label = label;
        }

        int visited = 0;
        foreach (var (page, text) in fields)
        {
            token.ThrowIfCancellationRequested();
            if (++visited > MaxFields) { index.IsPartial = true; break; }
            if ((uint)page >= (uint)pageCount) continue;
            string value = index.Text(text);
            if (value.Length == 0) continue;
            if (!index.Reserve(value.Length)) break;
            var entry = index.EntryFor(page);
            if (entry.Drawing.Length == 0) entry.Drawing = value;
            else if (entry.Drawing.Length + value.Length + 3 <= MaxPath) entry.Drawing += " · " + value;
            else index.IsPartial = true;
        }

        // A section with no local target can still name a valid child. Never
        // execute an action or treat a remote bookmark's page as a local page.
        var parents = new string[MaxDepth + 1];
        int nextDepth = 0;
        visited = 0;
        foreach (var node in bookmarks)
        {
            token.ThrowIfCancellationRequested();
            int depth = node.Depth;
            if (++visited > MaxBookmarks || depth < 0 || depth > MaxDepth || depth > nextDepth)
            {
                index.IsPartial = true;
                break;
            }
            string parent = depth == 0 ? "" : parents[depth - 1];
            string title = index.Text(node.Title);
            string path = title.Length == 0 ? parent : parent.Length == 0 ? title : parent + " › " + title;
            if (path.Length > MaxPath)
            {
                index.IsPartial = true;
                int start = path.Length - MaxPath + 1;
                if (char.IsLowSurrogate(path[start])) start++;
                path = "…" + path[start..];
            }
            parents[depth] = path;
            nextDepth = depth + 1;
            if (path.Length == 0 || (uint)node.Page >= (uint)pageCount ||
                (!string.IsNullOrEmpty(node.ActionType) && node.ActionType != "GoTo")) continue;
            if (!index.Reserve(path.Length)) break;
            var paths = index.EntryFor(node.Page).Paths ??= [];
            paths.Add((path, Fold(path)));
        }
        foreach (var entry in index._entries.Values)
        {
            token.ThrowIfCancellationRequested();
            entry.LabelKey = Fold(entry.Label);
            entry.Key = entry.Drawing.Length == 0 ? entry.LabelKey : entry.LabelKey + "\n" + Fold(entry.Drawing);
        }
        return index;
    }

    // Only actual title/number fields are eligible. Exclude scales, issue text,
    // arbitrary annotations, detail references and generated geometry.
    public static string? DrawingText(AnnotSpec annotation) =>
        annotation is { Type: "text", Draft: { } part } && (part.Kind, part.Field) is
            (DraftKind.Title, 0) or (DraftKind.SheetTitle, 1 or 2) or (DraftKind.Detail, 1)
            ? annotation.Text : null;

    public QuickFindResult Describe(int page)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(page, _count);
        return _entries.TryGetValue(page, out var e)
            ? new(page, e.Label, e.Drawing, e.Paths?[0].Path ?? "")
            : new(page, "", "", "");
    }

    public QuickFindResult[] Find(string query, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Length, MaxQuery);
        var folded = Fold(query).Trim();
        string[] terms = folded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return [];
        int physical = PhysicalPage(query.Trim());
        var exact = new List<QuickFindResult>();
        var hits = new List<QuickFindResult>();
        foreach (var (page, entry) in _entries)
        {
            token.ThrowIfCancellationRequested();
            if (page == physical) continue;
            if (entry.LabelKey.Equals(folded, StringComparison.OrdinalIgnoreCase))
            {
                exact.Add(Describe(page));
                continue;
            }
            // All terms must match this page and a single route to it. If
            // several routes exist, show the one that satisfied the filter.
            if (Matches(entry.Key, "")) hits.Add(Describe(page));
            else if (entry.Paths != null)
            {
                foreach (var (path, key) in entry.Paths)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Matches(entry.Key, key)) continue;
                    hits.Add(new(page, entry.Label, entry.Drawing, path));
                    break;
                }
            }
        }
        // Enter selects a physical page first, then an exact label. A partial
        // match such as D-010 must not outrank a full D-01 elsewhere.
        exact.Sort(static (a, b) => a.Page.CompareTo(b.Page));
        hits.Sort(static (a, b) => a.Page.CompareTo(b.Page));
        token.ThrowIfCancellationRequested();
        if (physical < 0 && exact.Count == 0) return hits.ToArray();
        var results = new QuickFindResult[exact.Count + hits.Count + (physical >= 0 ? 1 : 0)];
        if (physical >= 0) results[0] = Describe(physical);
        exact.CopyTo(results, physical >= 0 ? 1 : 0);
        hits.CopyTo(results, results.Length - hits.Count);
        return results;

        bool Matches(string key, string path)
        {
            foreach (string term in terms)
                if (!key.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                    !path.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
    }

    private int PhysicalPage(string text)
    {
        // Parse the original input, not the search tokens. Separators or
        // multiple numeric fields (e.g. 1/2) are not a physical page (12).
        Span<char> digits = stackalloc char[text.Length]; // Limited by MaxQuery.
        for (int i = 0; i < text.Length; i++) digits[i] = HalfWidth(text[i]);
        ReadOnlySpan<char> number = digits;
        if (number.StartsWith("第") && number.EndsWith("页") && number.Length > 2) number = number[1..^1];
        else if (number.StartsWith("Page", StringComparison.OrdinalIgnoreCase)) number = number[4..];
        else if (number is ['p' or 'P' or '#', ..]) number = number[1..];
        return int.TryParse(number.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
               n > 0 && n <= _count ? n - 1 : -1;
    }

    private Entry EntryFor(int page)
    {
        if (!_entries.TryGetValue(page, out var entry)) _entries.Add(page, entry = new());
        return entry;
    }

    private bool Reserve(int length)
    {
        if (_entries.Count >= MaxEntries || length > _remaining) { IsPartial = true; return false; }
        _remaining -= length;
        return true;
    }

    private string Text(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Length > MaxText)
        {
            int length = char.IsHighSurrogate(value[MaxText - 1]) ? MaxText - 1 : MaxText;
            value = value[..length];
            IsPartial = true;
        }
        return value.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }

    private static char HalfWidth(char c) => c is >= '！' and <= '～' ? (char)(c - 0xfee0) : c;

    private static string Fold(string text) => string.Create(text.Length, text, static (result, source) =>
    {
        for (int i = 0; i < source.Length; i++)
        {
            char c = HalfWidth(source[i]);
            result[i] = c switch
            {
                '›' or '>' or '/' or '\\' or '→' or '»' or '·' => ' ',
                '−' or '‐' or '‑' or '–' or '—' => '-',
                _ => c
            };
        }
    });
}
