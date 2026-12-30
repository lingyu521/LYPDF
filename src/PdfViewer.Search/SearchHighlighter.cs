// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers;
using System.Runtime.InteropServices;

namespace PdfViewer.Search;

public readonly record struct MatchRange(int Start, int Length);

/// <summary>Map positive search matches on visible rows to original UTF-16 offsets.</summary>
public sealed unsafe partial class SearchHighlighter
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport("LYPDF.Search.Native.dll")]
    private static partial int pdf_highlight(char* packet, nuint units, uint fuzzy, char* path,
        uint folder, uint name, IntPtr project, byte* work, nuint bytes);

    readonly string packet;
    readonly bool fuzzy;
    readonly FilterBounds bounds;

    public SearchHighlighter(string query, bool fuzzy = true, SearchFilter? filter = null)
    {
        packet = QueryPlan.Parse(query, filter?.NameOnly == true).Packet;
        bounds = FilterBounds.Create(filter);
        this.fuzzy = fuzzy;
        if (packet.Length != 0) Engine.RequireLibrary();
    }

    public (MatchRange[] Name, MatchRange[] Folder) Match(Hit hit)
    {
        if (packet.Length == 0 || hit.Name is not { Length: > 0 and <= 255 } ||
            hit.Folder is not { Length: >= 2 and <= 32767 } || !bounds.Contains(hit)) return ([], []);
        string path = hit.PathName;
        int length = path.Length, size = length * 6;
        byte[]? pooled = null;
        Span<byte> work = size <= 4096 ? stackalloc byte[size] :
            (pooled = ArrayPool<byte>.Shared.Rent(size)).AsSpan(0, size);
        try
        {
            fixed (byte* buffer = work)
            fixed (char* query = packet, text = path)
            {
                if (pdf_highlight(query, (nuint)packet.Length, fuzzy ? 1u : 0u, text, (uint)hit.Folder.Length,
                    (uint)hit.Name.Length, (IntPtr)(delegate* unmanaged<char*, int, byte*, int>)&Initials.Project,
                    buffer, (nuint)size) == 0) return ([], []);
            }
            Span<byte> mask = work.Slice(length * 4, length);
            return (Ranges(hit.Name, mask[(hit.Folder.Length + 1)..]), Ranges(hit.Folder, mask[..hit.Folder.Length]));
        }
        finally { if (pooled != null) ArrayPool<byte>.Shared.Return(pooled, clearArray: true); }
    }

    static MatchRange[] Ranges(string text, Span<byte> mask)
    {
        int count = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (i + 1 < mask.Length && char.IsSurrogatePair(text, i))
                mask[i] = mask[i + 1] = (byte)(mask[i] | mask[i + 1]);
            if (mask[i] != 0 && (i == 0 || mask[i - 1] == 0)) count++;
        }
        if (count == 0) return [];
        var ranges = new MatchRange[count];
        for (int i = 0, j = 0; i < mask.Length;)
        {
            if (mask[i] == 0) { i++; continue; }
            int start = i;
            while (i < mask.Length && mask[i] != 0) i++;
            ranges[j++] = new(start, i - start);
        }
        return ranges;
    }
}
