// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace PdfViewer.Navigation;

/// <summary>Physical pages of one open document. No file paths, page objects or undo frames.</summary>
public sealed class QuickFindHistory(int pageCount)
{
    public const int Capacity = 64;
    public const int RecentLimit = 12;

    private readonly List<int> _back = [];
    private readonly List<int> _forward = [];
    private readonly List<int> _recent = [];

    public void Record(int from, int to)
    {
        if (from == to || !Valid(from) || !Valid(to)) return;
        Push(_back, from);
        _forward.Clear();
        Visit(from);
        Visit(to);
    }

    // A continuous scroll may have reached an existing destination without an
    // explicit jump. Skip the redundant entry, even when testing availability.
    public int? Target(int current, bool forward)
    {
        if (!Valid(current)) return null;
        var pages = forward ? _forward : _back;
        for (int i = pages.Count - 1; i >= 0; i--)
            if (pages[i] != current) return pages[i];
        return null;
    }

    public bool Move(int current, bool forward, Func<int, bool> navigate)
    {
        // The host can reject a jump, e.g. while a drawing gesture is active.
        // Never pop the destination or discard the other direction in that case.
        if (Target(current, forward) is not int target || !navigate(target)) return false;
        var source = forward ? _forward : _back;
        int index = source.LastIndexOf(target);
        source.RemoveRange(index, source.Count - index);
        Push(forward ? _back : _forward, current);
        Visit(current);
        Visit(target);
        return true;
    }

    public IEnumerable<int> Recent(int current)
    {
        int remaining = RecentLimit;
        if (Valid(current))
        {
            yield return current;
            remaining--;
        }
        foreach (int page in _recent)
        {
            if (page == current) continue;
            yield return page;
            if (--remaining == 0) break;
        }
    }

    private bool Valid(int page) => page >= 0 && page < pageCount;

    private static void Push(List<int> stack, int page)
    {
        if (stack.Count > 0 && stack[^1] == page) return;
        if (stack.Count == Capacity) stack.RemoveAt(0);
        stack.Add(page);
    }

    private void Visit(int page)
    {
        _recent.Remove(page);
        _recent.Insert(0, page);
        if (_recent.Count > RecentLimit) _recent.RemoveAt(RecentLimit);
    }
}
