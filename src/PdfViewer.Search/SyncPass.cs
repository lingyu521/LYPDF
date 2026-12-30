// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
namespace PdfViewer.Search;

internal sealed class CheckResult(string drive)
{
    public string Drive => drive;
    public string Method { get; set; } = "usn";
    public string Reason { get; set; } = "";
    public int Before { get; set; }
    public int After { get; set; }
    public int Records { get; set; }
    public int Unique { get; set; }
    public int Resolved { get; set; }
    public int Gone { get; set; }
    public int Pending { get; set; }
    public int DeniedIds { get; set; }
    public int Background { get; set; }
    public int Deferred { get; set; }
    public int PriorGone { get; set; }
    public int PriorFixed { get; set; }
    public int PriorBlocked { get; set; }
    public int PriorActive { get; set; }
    public int ExactRecovered { get; set; }
    public long LogBytes { get; set; }
    public long DiskBytes { get; set; }
    public bool Changed { get; set; }
    public double ElapsedMs { get; set; }
    public double FeedMs { get; set; }
    public int Width { get; set; }
    public int Reused { get; set; }
    public long Lowered => Rapid.Lowered;
    public long Backoffs => Rapid.Backoffs;
    public long Batches => Rapid.Queries;
    public long DirectOpen => Rapid.Opens;
    public long Fallback => Rapid.Slow;
    internal readonly RapidWalk.Stats Rapid = new();
    public long Listed => Work.Directories;
    public long Entries => Work.Files;
    public long Skipped => Work.Denied + Work.Errors;
    public bool Standard { get; set; }
    internal readonly WalkStats Work = new();
}
internal static class SyncPass
{
    internal static bool Equal(Catalog? a, Catalog b) => a != null && a.Count == b.Count &&
        a.All(pair => b.TryGetValue(pair.Key, out var rows) && pair.Value.AsSpan().SequenceEqual(rows));
    static bool Recoverable(Exception ex) => ex is Win32Exception or IOException or InvalidDataException
        or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
        or System.Security.Cryptography.CryptographicException or OverflowException;
    internal static CheckResult Run(SearchIndex ix, Volume v, CancellationToken cancel, bool force = false, bool original = false, int width = 1, bool manual = false)
    {
        using var scope = PlaceholderScope.Enter();
        cancel.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        var before = ix.Get(v);
        var r = new CheckResult(v.Key) { Before = before?.Files ?? 0, Standard = W.Check().Standard, Width = width };
        if (original) Full(ix, v, before, r, cancel, true);
        else
        {
            Book? book = before == null ? null : Book.Read(ix, v, before);
            bool complete = false;
            if (v.WholeVolume && book != null && !force && !book.Legacy)
            {
                try { Delta(ix, v, before!, book, r, cancel, manual); complete = true; }
                catch (Exception ex) when (Recoverable(ex))
                {
                    r.Reason = ex is InvalidDataException ? "gap or invalid" : "journal or path unavailable";
                }
            }
            if (!complete)
            {
                if (r.Reason == "") r.Reason = force ? "manual" : before == null ? "initial" : "no matching checkpoint";
                if (book?.Legacy == true) r.Reason = "cloud coverage upgrade";
                Full(ix, v, ix.Get(v), r, cancel, false, book);
            }
        }
        r.After = ix.Get(v)!.Files;
        r.ElapsedMs = clock.Elapsed.TotalMilliseconds;
        return r;
    }
    static void Full(SearchIndex ix, Volume v, Catalog? previous, CheckResult r, CancellationToken cancel, bool original, Book? prior = null)
    {
        r.Method = original ? "original" : "full";
        Cursor? from = null;
        if (!original && v.WholeVolume)
        {
            try { from = Feed.Mark(v.Root); }
            catch (Exception e) when (Recoverable(e)) { r.Reason = "no journal"; }
        }
        long opened = r.Work.Directories;
        Catalog map;
        if (original || r.Width < 1 || !string.Equals(new DriveInfo(v.Root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            map = Walker.Read(v.Root, r.Work, cancel);
        else
        {
            try { map = RapidWalk.Read(v.Root, r.Width, r.Work, r.Rapid, cancel); }
            catch (Exception ex) when (Recoverable(ex) || ex is EntryPointNotFoundException or DllNotFoundException)
            {
                cancel.ThrowIfCancellationRequested();
                r.Reason = "directory fallback";
                map = Walker.Read(v.Root, r.Work, cancel);
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (r.Work.Directories == opened || !v.Current) throw new IOException();
        // An inaccessible subtree does not establish deletion. Keep its known rows and
        // withhold the checkpoint so this volume can resolve them on the next pass.
        if (previous != null && r.Work.Missed.Count != 0)
        {
            foreach (var (path, leaves) in previous)
            {
                if (map.ContainsKey(path)) continue;
                for (string? dir = path; dir != null; dir = Path.GetDirectoryName(dir))
                {
                    if (!r.Work.Missed.Contains(Walker.Trim(dir))) continue;
                    map[path] = leaves; r.Pending++; break;
                }
            }
        }
        if (!Equal(previous, map))
        {
            r.DiskBytes += ix.Publish(v, map, cancel).DiskBytes; r.Changed = true;
        }
        else map = previous!;
        if (original) return;
        // An old checkpoint must never be valid for a partial full walk.
        if (from == null || r.Work.Errors != 0 || r.Pending != 0)
        {
            File.Delete(ix.Storage.Side(v)); r.Method = "fullOnly"; return;
        }
        try
        {
            r.Reused = r.Rapid.Observed.Count;
            // A full scan cannot discover the children of a protected parent. Preserve its
            // outstanding IDs and discard only deletions confirmed by a continuous journal.
            var waiting = new Dictionary<FileKey, Duty>();
            var throttles = new Dictionary<FileKey, long>();
            if (prior != null && prior.Position.Journal == from.Journal)
            {
                waiting = new(prior.Retry);
                throttles = new(prior.DeferUntil);
                if (waiting.Count > 0 && prior.Position.Next < from.Next)
                {
                    try
                    {
                        var oldChanges = Feed.Read(v.Root, prior.Position, cancel);
                        foreach (var change in oldChanges.Items)
                        {
                            if ((change.Attr & 16) == 0 || !waiting.TryGetValue(change.File, out var job)) continue;
                            if ((change.Reason & 0x200) != 0) waiting[change.File] = job | Duty.Gone;
                            if ((change.Reason & 0x103900) != 0) throttles.Remove(change.File);
                        }
                    }
                    catch (Exception e) when (Recoverable(e)) { throttles.Clear(); }
                }
            }
            r.DiskBytes += Book.Save(ix, v, map, from, null, waiting, null, cancel, r.Rapid.Observed, throttles);
            r.Rapid.Observed.Clear();
            var book = Book.Read(ix, v, map) ?? throw new InvalidDataException();
            // Catch changes that arrived while the initial/full pipeline traversed this drive.
            Delta(ix, v, map, book, r, cancel);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            File.Delete(ix.Storage.Side(v)); r.Method = "fullOnly"; r.Reason = "recheck " + ex.GetType().Name + " " + ex.TargetSite?.Name;
        }
    }
    internal static bool Delay(long retry, long now, bool explicitCheck, bool important, bool known) =>
        !explicitCheck && !important && !known && retry > now && retry - now <= TimeSpan.TicksPerDay;
    static void Delta(SearchIndex ix, Volume v, Catalog old, Book state, CheckResult r, CancellationToken cancel, bool manual = false)
    {
        var log = Feed.Read(v.Root, state.Position, cancel);
        r.Records = log.Items.Count; r.LogBytes = log.Bytes; r.FeedMs = log.Ms;
        if (log.End == state.Position && state.Retry.Count == 0 && !manual && !state.Legacy) return;
        var urgent = new HashSet<FileKey>();
        var limited = new Dictionary<FileKey, long>();
        long now = DateTime.UtcNow.Ticks;
        Dictionary<FileKey, Duty> needs = new(state.Retry);
        void Require(FileKey id, Duty job) => needs[id] = needs.GetValueOrDefault(id) | job;
        foreach (var row in log.Items)
        {
            Require(row.Parent, Duty.Parent);
            if ((row.Reason & (0x800u | 0x100000u)) != 0) urgent.Add(row.Parent);
            if ((row.Attr & 16) == 0) continue;
            if ((row.Reason & (0x100 | 0x200 | 0x800 | 0x1000 | 0x2000 | 0x100000)) != 0) urgent.Add(row.File);
            if ((row.Reason & 0x200) != 0) Require(row.File, Duty.Gone | Duty.Old);
            if ((row.Reason & 0x1000) != 0) Require(row.File, Duty.Old | Duty.Tree);
            if ((row.Reason & (0x100 | 0x2000 | 0x100000 | 0x800)) != 0) Require(row.File, Duty.Tree);
        }
        // File changes are journalled. Explicit F5 also checks already known cloud locations.
        if (manual)
        {
            foreach (var pair in state.Dirs)
                if (old.TryGetValue(pair.Value, out var leaves) && leaves.Any(f => f.State != Presence.Local)) Require(pair.Key, Duty.Parent);
        }
        if (needs.Count > 8192) throw new InvalidDataException("too many directories");
        r.Unique = needs.Count;
        var pending = new Dictionary<FileKey, Duty>();
        var discard = new HashSet<FileKey>();
        var jobs = new Dictionary<string, (FileKey Key, bool Tree)>(StringComparer.Ordinal);
        var removals = new HashSet<string>(StringComparer.Ordinal);
        void Hold(FileKey key, Duty duty, bool permissions)
        {
            pending[key] = duty;
            if (permissions && !state.Dirs.ContainsKey(key)) limited[key] = now + TimeSpan.TicksPerDay;
        }
        var priorGone = new HashSet<FileKey>();
        using var root = new Journal(v.Root);
        foreach (var (id, job) in needs)
        {
            cancel.ThrowIfCancellationRequested();
            bool wasKnown = state.Dirs.TryGetValue(id, out var prior);
            if (job.HasFlag(Duty.Gone))
            {
                if (wasKnown) removals.Add(prior!);
                discard.Add(id); r.Gone++; priorGone.Add(id); continue;
            }
            long until = state.DeferUntil.GetValueOrDefault(id);
            if (Delay(until, now, manual, urgent.Contains(id), wasKnown))
            {
                pending[id] = job; limited[id] = until; r.Deferred++; continue;
            }
            int err = Mapping.Resolve(root.Handle, id, out var path);
            if (err == 5 && wasKnown && Reach.VerifyDirectory(prior!, id))
            {
                path = prior!; err = 0; r.ExactRecovered++;
            }
            if (err != 0)
            {
                if (err == 5) r.DeniedIds++;
                Hold(id, job, err == 5); continue;
            }
            path = Walker.Trim(path);
            if (!Walker.Under(path, v.Key)) throw new InvalidDataException("unexpected root");
            if (!Walker.CanWalk(path))
            {
                // Reparse points are outside the search scope. Other failures may be temporary.
                try
                {
                    var current = File.GetAttributes(Walker.Canonical(path));
                    if ((current & FileAttributes.ReparsePoint) != 0 && Reach.Inspect(Walker.Canonical(path), (uint)current) == Presence.Unavailable)
                    {
                        if (wasKnown) removals.Add(prior!);
                        discard.Add(id); continue;
                    }
                }
                catch (Exception ex) when (Recoverable(ex)) { }
                Hold(id, job, false); continue;
            }
            if (Mapping.Id(Walker.Canonical(path)) != id) throw new InvalidDataException("identity changed");
            r.Resolved++;
            bool moved = wasKnown && prior != path;
            if (moved) { removals.Add(prior!); discard.Add(id); }
            bool tree = moved || job.HasFlag(Duty.Tree);
            jobs[path] = (id, tree);
        }
        Catalog? edit = null;
        void Apply(string folder, Leaf[]? rows)
        {
            var prev = (edit ?? old).GetValueOrDefault(folder);
            if (ReferenceEquals(prev, rows) || prev != null && rows != null && prev.AsSpan().SequenceEqual(rows)) return;
            if (edit == null) { edit = new(); foreach (var p in old) edit.Add(p.Key, p.Value); }
            if (rows == null) edit.Remove(folder); else edit[folder] = rows;
        }
        foreach (var gone in removals)
            foreach (var folder in old.Keys)
                if (Walker.Under(folder, gone)) Apply(folder, null);
        var trees = new List<string>();
        foreach (var (path, job) in jobs.OrderBy(p => p.Key.Length))
        {
            cancel.ThrowIfCancellationRequested();
            if (trees.Any(t => Walker.Under(path, t))) continue;
            var denied = new List<string>();
            var data = Walker.Read(path, r.Work, cancel, job.Tree, denied.Add);
            if (denied.Count > 0 || r.Work.Missed.Any(d => Walker.Under(d, path))) pending[job.Key] = needs[job.Key];
            if (!job.Tree)
            {
                if (denied.Count == 0) Apply(path, data.GetValueOrDefault(path));
                continue;
            }
            trees.Add(path);
            foreach (var folder in old.Keys)
                if (Walker.Under(folder, path) && !data.ContainsKey(folder) && !denied.Any(d => Walker.Under(folder, d)) && !r.Work.Missed.Any(d => Walker.Under(folder, d))) Apply(folder, null);
            foreach (var p in data) Apply(p.Key, p.Value);
        }
        r.Background = limited.Count; r.Pending = pending.Count - limited.Count;
        foreach (var priorId in state.Retry.Keys)
        {
            if (priorGone.Contains(priorId)) r.PriorGone++;
            else if (limited.ContainsKey(priorId)) r.PriorBlocked++;
            else if (pending.ContainsKey(priorId)) r.PriorActive++;
            else r.PriorFixed++;
        }
        bool changed = edit != null && !Equal(old, edit);
        if (!state.Legacy && !changed && state.Position == log.End && discard.Count == 0 &&
           pending.Count == state.Retry.Count && pending.All(p => state.Retry.GetValueOrDefault(p.Key) == p.Value) &&
           limited.Count == state.DeferUntil.Count && limited.All(p => state.DeferUntil.GetValueOrDefault(p.Key) == p.Value)) return;
        cancel.ThrowIfCancellationRequested();
        if (!v.Current) throw new IOException();
        if (changed) { r.DiskBytes += ix.Publish(v, edit!, cancel).DiskBytes; r.Changed = true; }
        // The watermark never advances until all affected directories are either committed
        // or in the DPAPI-protected retry set. A torn pair cannot be used to skip changes.
        r.DiskBytes += Book.Save(ix, v, changed ? edit! : old, log.End, state, pending, discard, cancel, limited: limited);
    }
}
