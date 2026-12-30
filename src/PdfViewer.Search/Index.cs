// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace PdfViewer.Search;

sealed unsafe partial class Engine : SafeHandleZeroOrMinusOneIsInvalid
{
    [StructLayout(LayoutKind.Sequential)]
    struct NativeFilter(char* prefix, FilterBounds bounds)
    {
        public char* Prefix = prefix;
        public uint Length = (uint)(bounds.Prefix?.Length ?? 0);
        public uint Flags = bounds.Flags;
        public long Start = bounds.Start;
        public long Until = bounds.Until;
    }

    const string Lib = "LYPDF.Search.Native.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial uint pdf_abi();
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial IntPtr pdf_build(byte* buffer, nuint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial byte* pdf_merge(IntPtr* handles, uint n, char* q, nuint chars, uint mode, uint order, uint offset, uint limit, out nuint len);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial int pdf_prepare(Engine h, IntPtr callback);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial byte* pdf_search(IntPtr* handles, uint count, char* packet, nuint units, uint fuzzy, NativeFilter* filter, uint order, uint offset, uint limit, out nuint len);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial ulong pdf_index_bytes(Engine h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial void pdf_free(IntPtr h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [LibraryImport(Lib)] private static partial int pdf_locate(IntPtr* handles, uint count, char* packet, nuint units, uint fuzzy, NativeFilter* filter, uint order, char* path, uint length);
    internal static void RequireLibrary()
    {
        if (pdf_abi() != 7) throw new InvalidOperationException("Search ABI");
        Initials.Ready();
    }
    internal static int Locate(Engine[] indexes, string path, string packet, bool fuzzy, int order, bool reverse, FilterBounds bounds)
    {
        if (indexes.Length == 0) return -1;
        if (indexes.Length > 32 || order is < -1 or > 3) throw new ArgumentException();
        var handles = stackalloc IntPtr[indexes.Length];
        for (int i = 0; i < indexes.Length; i++) handles[i] = indexes[i].DangerousGetHandle();
        fixed (char* p = packet, name = path, prefix = bounds.Prefix)
        {
            NativeFilter filter = new(prefix, bounds);
            var n = pdf_locate(handles, (uint)indexes.Length, p, (nuint)packet.Length, fuzzy ? 1u : 0u, bounds.Active ? &filter : null,
                order < 0 ? 8u : (uint)(order | (reverse ? 4 : 0)), name, (uint)path.Length);
            GC.KeepAlive(indexes);
            return n >= -1 ? n : throw new ArgumentException();
        }
    }
    public Engine(byte[] data) : base(true)
    {
        if (pdf_abi() != 7) throw new InvalidOperationException("ABI");
        fixed (byte* p = data) SetHandle(pdf_build(p, (nuint)data.Length));
        if (IsInvalid) throw new InvalidDataException("Index limit");
        try
        {
            Initials.Ready();
            if (pdf_prepare(this, (IntPtr)(delegate* unmanaged<char*, int, byte*, int>)&Initials.Project) == 0)
                throw new InvalidDataException("Search keys unavailable");
        }
        catch { Dispose(); throw; }
    }
    protected override bool ReleaseHandle() { pdf_free(handle); return true; }
    public long Bytes => checked((long)pdf_index_bytes(this));
    internal static Page Find(Engine[] indexes, string text, int sort, bool reverse, int offset, int limit, int scope, bool enhanced = false, bool fuzzy = false, FilterBounds bounds = default)
    {
        if (indexes.Length == 0) return new(0, []);
        if (limit is < 0 or > 1500000 || offset < 0 || sort < 0 || (sort > 3 && !(enhanced && sort == 8 && !reverse)) || indexes.Length > 32) throw new ArgumentException();
        var handles = stackalloc IntPtr[indexes.Length];
        for (int i = 0; i < indexes.Length; i++) handles[i] = indexes[i].DangerousGetHandle();
        fixed (char* p = text, prefix = bounds.Prefix)
        {
            NativeFilter filter = new(prefix, bounds);
            nuint n;
            byte* r = enhanced ? pdf_search(handles, (uint)indexes.Length, p, (nuint)text.Length, fuzzy ? 1u : 0u, bounds.Active ? &filter : null,
                (uint)(sort | (reverse ? 4 : 0)), (uint)offset, (uint)limit, out n) : pdf_merge(handles, (uint)indexes.Length, p, (nuint)text.Length, (uint)scope,
                (uint)(sort | (reverse ? 4 : 0)), (uint)offset, (uint)limit, out n);
            if (r == null) throw new ArgumentException("请缩短关键词，最多 16 组。");
            var input = new Input(new ReadOnlySpan<byte>(r, checked((int)n)));
            int total = input.U32(), count = input.U32();
            if (count < 0 || count > limit || count > total) throw new InvalidDataException();
            Hit[] rows = new Hit[count];
            for (int i = 0; i < count; i++)
            {
                ulong size = input.U64(), ticks = input.U64(), id = input.U64();
                rows[i] = new(input.Text(), input.Text(), size & Reach.SizeMask, (Presence)(size >> 62), checked((long)ticks), id);
            }
            if (input.Count != 0) throw new InvalidDataException();
            GC.KeepAlive(indexes);
            return new(total, rows);
        }
    }
}
internal sealed class Timing
{
    public required string Drive { get; init; }
    public object? Scan { get; set; }
    public double WalkMs { get; set; }
    public double CodecMs { get; set; }
    public double NativeMs { get; set; }
    public double StoreMs { get; set; }
    public long DiskBytes { get; set; }
    public long NativeBytes { get; set; }
    public long ManifestBytes { get; set; }
    public int Files { get; set; }
    public int Groups { get; set; }
    public double TotalMs { get; set; }
}
internal sealed class SearchIndex(Cache cache) : IDisposable
{
    internal Cache Storage => cache;
    sealed record Partition(Volume V, Catalog Map, Engine? Index, int Count);
    readonly Dictionary<string, Partition> parts = new();
    readonly object gate = new();
    Engine[] active = [];
    bool disposed;
    long revision;
    public long Revision { get { lock (gate) return revision; } }
    public int Count { get { lock (gate) return parts.Values.Sum(p => p.Count); } }
    internal int Locate(string path, string query, bool fuzzy, int order, bool reverse, CancellationToken token, SearchFilter? filter = null)
    {
        var plan = QueryPlan.Parse(query, filter?.NameOnly == true);
        var bounds = FilterBounds.Create(filter);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            return Engine.Locate(active, path, plan.Packet, fuzzy, order, reverse, bounds);
        }
    }
    internal (Page Result, long Version) Query(string text, bool fuzzy, int order, bool reverse, int offset, int limit, CancellationToken token, SearchFilter? filter = null)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var page = Search(text, fuzzy, order, reverse, offset, limit, filter);
            // Bind public rows to the mounted volume before releasing the generation lock.
            for (int i = 0; i < page.Items.Length; i++)
            {
                ref var row = ref page.Items[i];
                row = row with { VolumeIdentity = parts[row.Folder[..2]].V.Identity, NameOnly = filter?.NameOnly == true };
            }
            return (page, revision);
        }
    }
    internal Volume? Source(Hit hit)
    {
        lock (gate)
        {
            if (string.IsNullOrEmpty(hit.VolumeIdentity) || hit.Folder is not { Length: >= 2 } || !parts.TryGetValue(hit.Folder[..2], out var part) ||
               hit.VolumeIdentity != part.V.Identity || !part.Map.TryGetValue(hit.Folder, out var leaves)) return null;
            return leaves.Contains(new Leaf(hit.Name, hit.Size, hit.State, hit.LastWriteUtcTicks, hit.FileId)) ? part.V : null;
        }
    }
    public int Loaded { get { lock (gate) return parts.Count; } }
    public long NativeBytes { get { lock (gate) return active.Sum(x => x.Bytes); } }
    public Catalog? Get(Volume v) { lock (gate) return parts.TryGetValue(v.Key, out var p) && p.V == v ? p.Map : null; }
    public Volume[] Volumes() { lock (gate) return parts.Values.Select(p => p.V).OrderBy(v => v.Key).ToArray(); }
    public Page Find(string text, int order = 0, bool desc = false, int offset = 0, int limit = 100, int scope = 1)
    {
        lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); return Engine.Find(active, text, order, desc, offset, limit, scope); }
    }
    public Page Search(string query, bool fuzzy = true, int order = -1, bool reverse = false, int offset = 0, int limit = 100, SearchFilter? filter = null)
    {
        var plan = QueryPlan.Parse(query, filter?.NameOnly == true);
        var bounds = FilterBounds.Create(filter);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Engine.Find(active, plan.Packet, order < 0 ? 8 : order, order >= 0 && reverse, offset, limit, 1, true, fuzzy, bounds);
        }
    }
    void Set(Volume v, Catalog map, byte[] data, Timing t, bool persist, CancellationToken ct)
    {
        t.Files = map.Files; t.Groups = map.Count; t.ManifestBytes = data.Length;
        var clock = Stopwatch.StartNew();
        Engine? engine = map.Count > 0 ? new(data) : null;
        try
        {
            t.NativeMs = clock.Elapsed.TotalMilliseconds; t.NativeBytes = engine?.Bytes ?? 0;
            ct.ThrowIfCancellationRequested();
            if (persist) { clock.Restart(); t.DiskBytes = cache.Save(v, data); t.StoreMs = clock.Elapsed.TotalMilliseconds; }
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (parts.Remove(v.Key, out var old)) old.Index?.Dispose();
                parts[v.Key] = new(v, map, engine, t.Files); engine = null; revision++;
                active = parts.Values.Where(p => p.Index != null).Select(p => p.Index!).ToArray();
            }
        }
        finally { engine?.Dispose(); }
    }
    public void Drop(Volume v)
    {
        lock (gate)
        {
            if (parts.Remove(v.Key, out var old)) { old.Index?.Dispose(); revision++; }
            active = parts.Values.Where(p => p.Index != null).Select(p => p.Index!).ToArray();
        }
    }
    public Timing Restore(Volume v, CancellationToken ct = default)
    {
        var all = Stopwatch.StartNew();
        Timing t = new() { Drive = v.Key };
        var data = cache.Load(v); t.StoreMs = all.Elapsed.TotalMilliseconds;
        t.DiskBytes = new FileInfo(cache.FileFor(v)).Length;
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew(); var map = Codec.Decode(data, v.Root); t.CodecMs = clock.Elapsed.TotalMilliseconds;
        ct.ThrowIfCancellationRequested();
        Set(v, map, data, t, false, ct);
        t.TotalMs = all.Elapsed.TotalMilliseconds;
        return t;
    }
    public Timing Publish(Volume v, Catalog map, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        Timing t = new() { Drive = v.Key };
        var bytes = Codec.Encode(map); t.CodecMs = clock.Elapsed.TotalMilliseconds;
        Set(v, map, bytes, t, true, ct); t.TotalMs = clock.Elapsed.TotalMilliseconds;
        return t;
    }
    public Timing Scan(Volume v, WalkStats stats, CancellationToken ct)
    {
        var all = Stopwatch.StartNew();
        var map = Walker.Read(v.Root, stats, ct); double walk = all.Elapsed.TotalMilliseconds;
        ct.ThrowIfCancellationRequested();
        if (stats.Directories == 0) throw new IOException("Volume not accessible");
        Timing t = Publish(v, map, ct); t.WalkMs = walk; t.Scan = stats.Summary(); t.TotalMs = all.Elapsed.TotalMilliseconds;
        return t;
    }
    public void Dispose() { lock (gate) { disposed = true; foreach (var e in active) e.Dispose(); active = []; parts.Clear(); } }
}
