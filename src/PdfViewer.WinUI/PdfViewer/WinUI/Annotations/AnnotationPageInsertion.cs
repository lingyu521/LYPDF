// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

// Keep the same page lists for older undo commands. Only the compact recipes
// survive undo: the active copies are created afresh on every insert.
internal sealed class AnnotationPageInsertion
{
    private sealed record Row(AnnotationPageCopy Copy, int Index, bool HadPage);
    private readonly Row[] rows;

    internal AnnotationPageInsertion(Dictionary<int,List<AnnotSpec>> pages, IReadOnlyList<AnnotationPageCopy> plan)
    {
        if (plan.Count == 0 || plan.Select(p => p.Page).Distinct().Count() != plan.Count)
            throw new InvalidDataException("Invalid target pages.");
        rows = plan.Select(copy => pages.TryGetValue(copy.Page, out var page)
            ? new Row(copy, page.Count, true) : new Row(copy, 0, false)).ToArray();
    }

    internal void Insert(Dictionary<int,List<AnnotSpec>> pages, int pageCount)
    {
        var prepared = new (List<AnnotSpec> Target, List<AnnotSpec> Items)[rows.Length];
        int missing = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var copy = rows[i].Copy;
            if ((uint)copy.Page >= pageCount) throw new InvalidDataException("Invalid target page.");
            if (!pages.TryGetValue(copy.Page, out var target))
            {
                target = [];
                missing++;
            }
            var items = copy.CreateItems();
            if (items.Count == 0 || items.Count != copy.Ids.Count || !copy.Ids.SetEquals(items.Select(x => x.Id)) ||
                target.Any(x => copy.Ids.Contains(x.Id)))
                throw new InvalidDataException("Annotation identity conflict.");
            target.EnsureCapacity(checked(target.Count + items.Count));
            prepared[i] = (target, items);
        }
        // Validation, decoding and capacity allocations must precede the first mutation.
        pages.EnsureCapacity(checked(pages.Count + missing));
        for (int i = 0; i < rows.Length; i++)
        {
            var (target, items) = prepared[i];
            target.InsertRange(Math.Min(rows[i].Index, target.Count), items);
            pages[rows[i].Copy.Page] = target;
        }
    }

    internal void Remove(Dictionary<int,List<AnnotSpec>> pages)
    {
        foreach (var row in rows)
        {
            if (!pages.TryGetValue(row.Copy.Page, out var page)) continue;
            page.RemoveAll(item => row.Copy.Ids.Contains(item.Id));
            if (page.Count == 0 && !row.HadPage) pages.Remove(row.Copy.Page);
        }
    }
}
