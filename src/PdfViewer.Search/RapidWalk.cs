// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using System.Diagnostics;
namespace PdfViewer.Search;

// Ordinary directory listing. Never open files, never request backup/restore or raw-volume access.
// Each worker owns one aligned directory buffer and its own result. Open child handles relative to
// the parent that yielded their exact name. Only a bounded number of subtrees can be in flight.
internal static unsafe class RapidWalk
{
    [StructLayout(LayoutKind.Sequential)]
    struct UnicodeName { internal ushort Len, Max; internal char* Text; }
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { internal uint Length; internal nint Parent; internal UnicodeName* Name; internal uint Flags; internal nint Security, Qos; }
    [StructLayout(LayoutKind.Sequential)]
    struct Result { internal nint State; internal nuint Used; }
    [DllImport("ntdll.dll")] static extern uint NtOpenFile(out nint h, uint mask, Attributes* attributes, Result* result, uint share, uint options);
    [DllImport("ntdll.dll")]
    static extern uint NtQueryDirectoryFile(nint h, nint ev, nint callback, nint context, Result* result,
        byte* data, uint size, uint kind, byte single, nint filter, byte restart);
    [DllImport("ntdll.dll")] static extern uint NtClose(nint h);
    [DllImport("ntdll.dll")] static extern uint RtlNtStatusToDosError(uint status);
    [DllImport("ntdll.dll")] static extern uint NtQueryInformationFile(nint file, Result* io, ulong* result, uint size, uint kind);
    [DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] static extern int GetThreadPriority(nint h);
    [DllImport("kernel32.dll")] static extern bool SetThreadPriority(nint h, int priority);
    const int Block = 64 * 1024;
    const uint End = 0x80000006, Missing = 0xC000000F;
    // FILE_ID_FULL_DIR_INFORMATION, x64. Time is LastWriteTime, not ChangeTime.
    // Use the same layout for initial scans, watcher updates and USN corrections.
    const uint FileIdFullDirectoryInformation = 38;
    ref struct Entries(byte* data, int length)
    {
        int pos = 0;
        byte* item;
        internal readonly uint Flags => *(uint*)(item + 56);
        internal readonly ulong Size => *(ulong*)(item + 40);
        internal readonly long Modified => Reach.UtcTicks(*(long*)(item + 24));
        internal readonly ulong Id => *(ulong*)(item + 72);
        internal readonly ReadOnlySpan<char> Name => new(item + 80, (int)(*(uint*)(item + 60) >> 1));
        internal bool Next()
        {
            if (pos < 0) return false;
            if (length - pos < 80) throw new InvalidDataException("header");
            item = data + pos;
            uint next = *(uint*)item, bytes = *(uint*)(item + 60);
            if (bytes < 2 || (bytes & 1) != 0 || bytes > length - pos - 80 ||
                next != 0 && ((next & 7) != 0 || next < 80 + bytes || next > length - pos))
                throw new InvalidDataException("entry");
            pos = next == 0 ? -1 : pos + (int)next;
            return true;
        }
    }

    internal delegate void Visit(ReadOnlySpan<char> name, uint flags, ulong size, long ticks, ulong id);
    internal static bool TryList(string path, Visit visit, CancellationToken token)
    {
        using var dir = W.OpenDir(Reach.Long(path), 1);
        if (dir.IsInvalid) return false;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(Block);
        try
        {
            fixed (byte* data = buffer)
            {
                byte restart = 1;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Result io = default;
                    uint status = NtQueryDirectoryFile(dir.DangerousGetHandle(), 0, 0, 0, &io, data, Block,
                        FileIdFullDirectoryInformation, 0, 0, restart);
                    if (status == End || status == Missing) return true;
                    // Fall back only before publishing any entries from this directory.
                    if (status != 0 && restart != 0) return false;
                    if (status != 0 || io.Used == 0 || io.Used > Block) throw new IOException("directory");
                    restart = 0;
                    var entries = new Entries(data, (int)io.Used);
                    while (entries.Next())
                    {
                        var name = entries.Name;
                        if (name.SequenceEqual(".") || name.SequenceEqual("..")) continue;
                        if (name.ContainsAny('\\', '/', ':') || name.Contains('\0')) throw new IOException("leaf");
                        visit(name, entries.Flags, entries.Size, entries.Modified, entries.Id);
                    }
                }
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
    static nint Open(nint parent, string leaf, out uint status)
    {
        fixed (char* text = leaf)
        {
            ushort len = checked((ushort)(leaf.Length * 2));
            var name = new UnicodeName { Text = text, Len = len, Max = len };
            // Exact child name, OBJ_DONT_REPARSE. Request only listing and synchronization.
            var attr = new Attributes { Length = (uint)sizeof(Attributes), Parent = parent, Name = &name, Flags = 0x1000 };
            Result io = default;
            status = NtOpenFile(out var h, 0x100001, &attr, &io, 7, 0x00200021);
            return status == 0 ? h : 0;
        }
    }
    internal sealed class Stats
    {
        public long Opens, Queries, Bytes, Dispatch, Slow, Lowered, Backoffs;
        internal readonly Dictionary<string, FileKey> Observed = new(StringComparer.Ordinal);
    }
    readonly record struct Branch(nint Handle, string Path);
    sealed class Queue(int width, CancellationToken external) : IDisposable
    {
        readonly BlockingCollection<Branch> inbox = new(width * 3);
        readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(external);
        int active = 1;
        public readonly int Width = width;
        public CancellationToken Token => stop.Token;
        long defer;
        public bool CanPost => Width > 1 && Volatile.Read(ref active) < Width * 2 && Environment.TickCount64 >= Volatile.Read(ref defer);
        public void Backoff() { Interlocked.Exchange(ref defer, Environment.TickCount64 + 350); }
        public bool Post(Branch work)
        {
            Interlocked.Increment(ref active);
            if (inbox.TryAdd(work)) return true;
            Done(); return false;
        }
        public void Done() { if (Interlocked.Decrement(ref active) == 0) inbox.CompleteAdding(); }
        public IEnumerable<Branch> Jobs() => inbox.GetConsumingEnumerable(Token);
        public void Abort() { stop.Cancel(); }
        public void Dispose()
        {
            while (inbox.TryTake(out var left)) NtClose(left.Handle);
            inbox.Dispose(); stop.Dispose();
        }
    }
    sealed class Worker(Queue q)
    {
        internal readonly WalkStats Work = new();
        internal readonly Stats Detail = new();
        internal readonly Catalog Map = new();
        readonly byte[] buffer = GC.AllocateUninitializedArray<byte>(Block, pinned: true);
        readonly List<List<string>> levels = new();
        readonly StringBuilder path = new(512);
        long nativeTicks;
        int sample;
        void Pace()
        {
            if (q.Width == 1 || ++sample < 64) return;
            // Measure only directory system calls. Time blocked on the work queue,
            // including earlier backoff, must never cause another delay.
            if (nativeTicks > Stopwatch.Frequency * 128L / 1000) { q.Backoff(); Detail.Backoffs++; }
            nativeTicks = 0; sample = 0;
        }
        void Keep(nint handle, string dir)
        {
            Result io = default; ulong id = 0;
            if (NtQueryInformationFile(handle, &io, &id, 8, 6) == 0 && io.Used == 8 && id != 0) Detail.Observed.TryAdd(dir, new(id));
        }
        void Slow(string path)
        {
            Detail.Slow++;
            if (!Walker.CanWalk(path)) { Work.Denied++; Work.Missed.Add(path); return; }
            var nested = Walker.Read(path, Work, q.Token);
            foreach (var entry in nested) Map[entry.Key] = entry.Value;
        }
        void Unavailable(string folder, uint status)
        {
            uint code = RtlNtStatusToDosError(status);
            if (code == 5 || code == 1314) { Work.Denied++; Work.Missed.Add(folder); return; }
            if (code == 2 || code == 3 || code == 267 || status == 0xC000050B) { Work.Retries++; return; }
            Slow(folder);
        }
        // No child is opened until its parent has been listed.
        void Walk(nint dir, int depth)
        {
            int prefix = path.Length; int before = Map.Count;
            q.Token.ThrowIfCancellationRequested();
            if (depth >= 96) { Slow(path.ToString()); return; }
            if (depth == levels.Count) levels.Add(new());
            var children = levels[depth]; children.Clear();
            List<Leaf>? rows = null;
            byte restart = 1;
            fixed (byte* data = buffer)
            {
                while (true)
                {
                    Result io = default;
                    long callAt = Stopwatch.GetTimestamp();
                    uint status = NtQueryDirectoryFile(dir, 0, 0, 0, &io, data, Block, FileIdFullDirectoryInformation, 0, 0, restart);
                    nativeTicks += Stopwatch.GetTimestamp() - callAt;
                    Detail.Queries++;
                    if (status == End || status == Missing) break;
                    if (status != 0) { Unavailable(path.ToString(), status); return; }
                    if (io.Used == 0 || io.Used > Block) throw new InvalidDataException("size");
                    restart = 0; Detail.Bytes += (long)io.Used;
                    var entries = new Entries(data, (int)io.Used);
                    while (entries.Next())
                    {
                        uint flags = entries.Flags;
                        var name = entries.Name;
                        bool link = Reach.NeedsCheck(flags);
                        if ((flags & 0x10) != 0)
                        {
                            if (link)
                            {
                                if (!name.SequenceEqual(".") && !name.SequenceEqual("..") && !name.ContainsAny('\\', '/', ':') && !name.Contains('\0'))
                                {
                                    var child = Path.Combine(Walker.Canonical(path.ToString()), name.ToString());
                                    if (Reach.CanList(child, (FileAttributes)flags)) Slow(child);
                                    else { Work.Links++; if (Reach.Inspect(child, flags) == Presence.Remote) Work.Missed.Add(child); }
                                }
                            }
                            else if (!name.SequenceEqual(".") && !name.SequenceEqual(".."))
                            {
                                if (name.ContainsAny('\\', '/', ':') || name.Contains('\0')) throw new InvalidDataException("leaf");
                                children.Add(name.ToString());
                            }
                        }
                        else
                        {
                            Work.Files++;
                            if (Walker.IsPdf(name))
                            {
                                var state = link ? Reach.Inspect(Path.Combine(Walker.Canonical(path.ToString()), name.ToString()), flags) : Presence.Local;
                                if (state == Presence.Unavailable) Work.LinkFiles++;
                                else if (name.Length > 255 || path.Length > 32767) Work.Errors++;
                                else
                                {
                                    (rows ??= new()).Add(new(name.ToString(), entries.Size, state, entries.Modified, entries.Id));
                                    Work.Pdfs++;
                                }
                            }
                        }
                    }
                    q.Token.ThrowIfCancellationRequested();
                }
            }
            Work.Directories++; Pace();
            if (rows != null)
            {
                rows.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                Map[path.ToString()] = rows.ToArray();
            }
            for (int j = children.Count - 1; j >= 0; j--)
            {
                q.Token.ThrowIfCancellationRequested();
                string leaf = children[j];
                path.Length = prefix;
                path.Append('\\').Append(leaf);
                long openAt = Stopwatch.GetTimestamp();
                nint child = Open(dir, leaf, out uint status);
                nativeTicks += Stopwatch.GetTimestamp() - openAt;
                Detail.Opens++;
                if (child == 0) { Unavailable(path.ToString(), status); continue; }
                try
                {
                    if (q.CanPost && q.Post(new(child, path.ToString()))) { child = 0; Detail.Dispatch++; continue; }
                    Walk(child, depth + 1);
                }
                finally { if (child != 0) NtClose(child); }
            }
            children.Clear();
            path.Length = prefix;
            if (Map.Count > before) Keep(dir, path.ToString());
        }
        public void Execute(nint root, string rootName)
        {
            var thread = GetCurrentThread(); int prior = GetThreadPriority(thread);
            bool low = prior >= 0 && prior <= 15 && SetThreadPriority(thread, -1);
            if (low) Detail.Lowered++;
            try
            {
                using var scope = PlaceholderScope.Enter();
                if (!W.Check().Standard) throw new UnauthorizedAccessException("worker");
                if (root != 0) { path.Clear().Append(rootName); Walk(root, 0); q.Done(); }
                foreach (var task in q.Jobs())
                {
                    try { path.Clear().Append(task.Path); Walk(task.Handle, 0); }
                    finally { NtClose(task.Handle); q.Done(); }
                }
            }
            catch { q.Abort(); throw; }
            finally { if (low) SetThreadPriority(thread, prior); }
        }
    }
    public static Catalog Read(string path, int width, WalkStats work, Stats detail, CancellationToken cancel)
    {
        width = Math.Clamp(width, 1, 6);
        using var root = W.OpenDir(Walker.Canonical(path), 1);
        if (root.IsInvalid) throw new Win32Exception(W.Last());
        using var q = new Queue(width, cancel);
        var set = Enumerable.Range(0, width).Select(_ => new Worker(q)).ToArray();
        var others = set.Skip(1).Select(t => Task.Factory.StartNew(() => t.Execute(0, ""), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { set[0].Execute(root.DangerousGetHandle(), Walker.Trim(path)); }
        finally
        {
            try { Task.WaitAll(others); }
            catch (AggregateException a) { cancel.ThrowIfCancellationRequested(); throw new IOException("worker", a.Flatten().InnerExceptions[0]); }
        }
        cancel.ThrowIfCancellationRequested();
        foreach (var w in set)
        {
            work.Missed.UnionWith(w.Work.Missed);
            work.Directories += w.Work.Directories; work.Files += w.Work.Files; work.Pdfs += w.Work.Pdfs;
            work.Links += w.Work.Links; work.LinkFiles += w.Work.LinkFiles; work.Errors += w.Work.Errors;
            work.Denied += w.Work.Denied; work.Retries += w.Work.Retries;
            detail.Queries += w.Detail.Queries; detail.Opens += w.Detail.Opens; detail.Bytes += w.Detail.Bytes;
            detail.Lowered += w.Detail.Lowered; detail.Backoffs += w.Detail.Backoffs;
            foreach (var p in w.Detail.Observed) detail.Observed.TryAdd(p.Key, p.Value);
            detail.Slow += w.Detail.Slow; detail.Dispatch += w.Detail.Dispatch;
            if (w != set[0]) foreach (var item in w.Map) set[0].Map.Add(item.Key, item.Value);
        }
        return set[0].Map;
    }
}
