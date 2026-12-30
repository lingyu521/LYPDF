// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
namespace PdfViewer.Search;

// The host serializes scans and patch commits. File system callbacks only queue work.
internal sealed record Patch(string Drive, int ReadDirs, int New, int Removed, int Changed, bool Full, double Ms, long Errors);
internal sealed class MonitorSet : IDisposable
{
    readonly object gate = new();
    readonly HashSet<string> full = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Volume, Dictionary<string, bool>> pending = new();
    readonly Dictionary<Volume, List<FileSystemWatcher>> watching = new();
    readonly Dictionary<Volume, long> last = new();
    bool disposed;
    public int Active { get { lock (gate) return watching.Count(pair => pair.Value.All(w => w.EnableRaisingEvents)); } }
    public int Overflows { get; private set; }
    public int Failures { get; private set; }
    public int Backlog { get { lock (gate) return pending.Sum(p => p.Value.Count) + full.Count; } }
    public void Attach(IEnumerable<Volume> volumes)
    {
        lock (gate)
        {
            var targets = volumes.ToArray();
            foreach (var old in watching.Keys.Where(v => !targets.Contains(v) || watching[v].Any(w => !w.EnableRaisingEvents)).ToArray())
            {
                foreach (var w in watching[old]) w.Dispose();
                watching.Remove(old); pending.Remove(old); full.Remove(old.Key); last.Remove(old);
            }
            foreach (var v in targets)
            {
                if (watching.ContainsKey(v)) continue;
                var list = new List<FileSystemWatcher>();
                try
                {
                    pending[v] = new(StringComparer.Ordinal);
                    foreach (bool tree in new[] { true, false })
                    {
                        var fs = new FileSystemWatcher(v.Root)
                        {
                            NotifyFilter = tree ? NotifyFilters.DirectoryName | NotifyFilters.Security : NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                            IncludeSubdirectories = true,
                            InternalBufferSize = 65536,
                            Filter = tree ? "*" : "*.pdf"
                        };
                        list.Add(fs);
                        fs.Created += (_, a) => Enqueue(v, a.FullPath, tree);
                        fs.Deleted += (_, a) => Enqueue(v, a.FullPath, tree);
                        fs.Changed += (_, a) => Enqueue(v, a.FullPath, tree);
                        fs.Renamed += (_, a) => { Enqueue(v, a.OldFullPath, tree); Enqueue(v, a.FullPath, tree); };
                        fs.Error += (_, a) => { lock (gate) { if (!disposed) { full.Add(v.Key); Overflows++; } } };
                        fs.EnableRaisingEvents = true;
                    }
                    watching.Add(v, list);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    foreach (var w in list) w.Dispose();
                    pending.Remove(v); Failures++;
                }
            }
        }
    }
    void Enqueue(Volume v, string path, bool tree)
    {
        try
        {
            if (!tree && !Walker.IsPdf(path)) return;
            var folder = Walker.Trim(tree ? path : (Path.GetDirectoryName(path) ?? v.Root));
            if (!Walker.Under(folder, Walker.Trim(v.Root))) return;
            lock (gate)
            {
                if (disposed || !pending.TryGetValue(v, out var items) || full.Contains(v.Key)) return;
                if (items.Count >= 4096) { items.Clear(); full.Add(v.Key); Overflows++; return; }
                items[folder] = tree || items.GetValueOrDefault(folder);
                last[v] = Environment.TickCount64;
            }
        }
        catch (ArgumentException) { lock (gate) full.Add(v.Key); }
    }
    // Coalesce simultaneous notifications, retaining callbacks that arrive during a patch.
    public Patch[] Pump(SearchIndex index, CancellationToken token, bool force = false)
    {
        using var scope = PlaceholderScope.Enter();
        List<(Volume v, bool rescan, Dictionary<string, bool> items)> work = new();
        lock (gate)
        {
            foreach (var v in watching.Keys)
            {
                var items = pending[v]; bool rescan = full.Contains(v.Key);
                if (!rescan && items.Count == 0) continue;
                if (!force && !rescan && items.Count < 256 && Environment.TickCount64 - last.GetValueOrDefault(v) < 100) continue;
                if (index.Get(v) == null) continue;
                pending[v] = new(StringComparer.Ordinal); full.Remove(v.Key); work.Add((v, rescan, items));
            }
        }
        var results = new List<Patch>();
        foreach (var (v, rescan, items) in work)
        {
            token.ThrowIfCancellationRequested();
            var watch = Stopwatch.StartNew();
            var stats = new WalkStats();
            if (rescan)
            {
                int before = index.Get(v)!.Files;
                var next = SyncPass.Run(index, v, token);
                results.Add(new(v.Key, (int)next.Listed, Math.Max(0, next.After - before), Math.Max(0, before - next.After), 0, next.Method != "usn", watch.Elapsed.TotalMilliseconds, next.Skipped + next.Pending));
                continue;
            }
            var original = index.Get(v)!;
            Catalog? edited = null;
            void Replace(string key, Leaf[]? leaves)
            {
                var map = edited ?? original;
                if (!map.TryGetValue(key, out var old)) { if (leaves == null) return; }
                else if (old.AsSpan().SequenceEqual(leaves)) return;
                if (edited == null) { edited = new(); foreach (var p in original) edited.Add(p.Key, p.Value); }
                if (leaves == null) edited.Remove(key);
                else edited[key] = leaves;
            }
            // A directory rename may cover thousands of children. Do one traversal for each top-level subtree.
            var roots = new List<string>();
            foreach (var (folder, tree) in items.OrderBy(p => p.Key.Length))
            {
                if (roots.Any(r => Walker.Under(folder, r))) continue;
                long issues = stats.Denied + stats.Errors;
                bool canRead = Walker.CanWalk(folder);
                if (!canRead)
                {
                    try
                    {
                        var attr = File.GetAttributes(Walker.Canonical(folder));
                        if ((attr & FileAttributes.ReparsePoint) == 0 ||
                           Reach.Inspect(Walker.Canonical(folder), (uint)attr) != Presence.Unavailable) { stats.Denied++; continue; }
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stats.Denied++; continue; }
                }
                var found = canRead ? Walker.Read(folder, stats, token, tree) : new Catalog();
                if (stats.Denied + stats.Errors > issues) continue;
                if (!tree) { Replace(folder, found.GetValueOrDefault(folder)); continue; }
                roots.Add(folder);
                if (found.Count == 0 && !original.Keys.Any(key => Walker.Under(key, folder))) continue;
                foreach (var d in original.Keys)
                    if (Walker.Under(d, folder) && !found.ContainsKey(d) && !stats.Missed.Any(x => Walker.Under(d, x))) Replace(d, null);
                foreach (var p in found) Replace(p.Key, p.Value);
            }
            if (edited == null)
            {
                if (stats.Denied + stats.Errors > 0) results.Add(new(v.Key, (int)stats.Directories, 0, 0, 0, false, watch.Elapsed.TotalMilliseconds, stats.Errors + stats.Denied));
                continue;
            }
            int add = 0, remove = 0, changed = 0;
            foreach (string key in original.Keys.Concat(edited.Keys).Distinct(StringComparer.Ordinal))
            {
                var a = original.GetValueOrDefault(key);
                var b = edited.GetValueOrDefault(key);
                if (ReferenceEquals(a, b)) continue;
                var earlier = (a ?? []).ToDictionary(x => x.Name, x => x, StringComparer.Ordinal);
                foreach (var row in b ?? [])
                {
                    if (!earlier.Remove(row.Name, out var earlierRow)) { add++; continue; }
                    if (earlierRow != row) changed++;
                }
                remove += earlier.Count;
            }
            if (add + remove + changed == 0) continue;
            if (!v.Current) throw new IOException("Volume changed.");
            Book.PublishLive(index, v, original, edited, token);
            results.Add(new(v.Key, (int)stats.Directories, add, remove, changed, false, watch.Elapsed.TotalMilliseconds, stats.Errors + stats.Denied));
        }
        return results.ToArray();
    }
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var list in watching.Values) foreach (var w in list) w.Dispose();
            watching.Clear(); pending.Clear(); last.Clear(); full.Clear();
        }
    }
}
