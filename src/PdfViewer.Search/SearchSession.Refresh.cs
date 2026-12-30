// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;

namespace PdfViewer.Search;

public sealed partial class SearchSession
{
    private void Poll(Request request, CancellationToken token)
    {
        bool acquired = lease == null && (lease = storage.TryAcquire()) != null;
        bool manual = request is Request.Refresh or Request.Rebuild;
        if (storage.Cleared || request == Request.Clear && lease != null)
        {
            monitors?.Dispose();
            monitors = null;
            if (lease != null && (acquired || manual || request == Request.Clear)) storage.Clear();
            DropAll();
            if (lease == null || !manual)
            {
                Notify(lease == null ? SearchPhase.Waiting : SearchPhase.Cleared);
                return;
            }
            storage.Resume();
        }

        var present = mounted();
        bool changed = !volumes.SequenceEqual(present);
        if (lease != null && !acquired && !changed && request == Request.None &&
            monitors?.Active == present.Length) return;

        if (request != Request.None || acquired || changed) Notify(SearchPhase.Loading, lease != null);
        ResetCounters();
        foreach (var v in index.Volumes().Except(present)) { index.Drop(v); stamps.Remove(v); }
        volumes = present;
        if (lease != null && Visible)
        {
            monitors ??= new();
            // Attach before restoring. Pump runs only once all scans have returned.
            monitors.Attach(volumes);
            failed = volumes.Length - monitors.Active;
        }
        RestoreChanged(token, acquired);
        if (lease == null)
        {
            if (storage.Cleared) DropAll();
            else completed = index.Loaded;
            Notify(SearchPhase.Waiting);
            return;
        }

        bool rebuild = request == Request.Rebuild;
        SearchPhase phase = rebuild ? SearchPhase.Rebuilding :
            index.Loaded < volumes.Length ? SearchPhase.Building : SearchPhase.Checking;
        Notify(phase, true);
        token.ThrowIfCancellationRequested();
        RunVolumes(phase, rebuild, manual, token);
        // A concurrent hide stops listeners even if the initial build is allowed to finish.
        if (Visible && monitors != null)
        {
            var replay = monitors.Pump(index, token, true);
            skipped += (int)replay.Sum(p => p.Errors);
        }
        Notify(failed == 0 ? SearchPhase.Ready : SearchPhase.Error);
    }

    private void RestoreChanged(CancellationToken token, bool acquired)
    {
        var pendingLoads = new List<(Volume Volume, (long Time, long Length) Stamp)>();
        foreach (var volume in volumes)
        {
            token.ThrowIfCancellationRequested();
            var stamp = storage.Stamp(volume);
            if (!acquired && stamps.TryGetValue(volume, out var known) && known == stamp &&
                index.Get(volume) != null) continue;
            stamps.Remove(volume);
            if (stamp == default) index.Drop(volume);
            else pendingLoads.Add((volume, stamp));
        }
        if (pendingLoads.Count == 0) return;

        // DPAPI, decoding and native construction are independent per volume. Limit transient
        // plaintext and scratch memory. Large caches retain the serial restore path.
        var restored = new bool[pendingLoads.Count];
        void Restore(int i)
        {
            var volume = pendingLoads[i].Volume;
            token.ThrowIfCancellationRequested();
            try
            {
                if (!W.Check().Standard) throw new UnauthorizedAccessException();
                using var scope = PlaceholderScope.Enter();
                index.Restore(volume, token);
                restored[i] = true;
            }
            catch (Exception e) when (Recoverable(e))
            {
                // Never pair a corrupt or foreign manifest with a previously valid cursor.
                index.Drop(volume);
            }
        }
        if (pendingLoads.Count > 1 && pendingLoads.All(x => x.Stamp.Length <= 12L * 1024 * 1024))
        {
            pendingLoads.Sort((a, b) => b.Stamp.Length.CompareTo(a.Stamp.Length));
            Parallel.For(0, pendingLoads.Count,
                new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, Restore);
        }
        else for (int i = 0; i < pendingLoads.Count; i++) Restore(i);
        for (int i = 0; i < pendingLoads.Count; i++)
        {
            var entry = pendingLoads[i];
            if (restored[i]) stamps[entry.Volume] = entry.Stamp;
            else if (lease == null) failed++;
        }
    }

    private void RunVolumes(SearchPhase phase, bool rebuild, bool manual, CancellationToken token)
    {
        var completedVolumes = new ConcurrentQueue<(Volume Volume, CheckResult? Report)>();
        var wave = Task.Run(() => Layout.Schedule(volumes, token, (v, width) =>
        {
            try
            {
                if (!W.Check().Standard) throw new UnauthorizedAccessException();
                var result = SyncPass.Run(index, v, token, rebuild, width: width, manual: manual);
                completedVolumes.Enqueue((v, result));
            }
            catch (Exception error) when (Recoverable(error))
            {
                completedVolumes.Enqueue((v, null));
            }
        }), token);
        void Progress()
        {
            while (completedVolumes.TryDequeue(out var item))
            {
                completed++;
                if (item.Report is not { } r) { failed++; continue; }
                if (r.Method == "usn") incremental++;
                else full++;
                blocked += r.Background;
                pending += r.Pending;
                skipped += (int)(r.Skipped + r.Work.Links + r.Work.LinkFiles);
                stamps[item.Volume] = storage.Stamp(item.Volume);
            }
        }
        try
        {
            while (!wave.IsCompleted)
            {
                if (!Visible && monitors != null) { monitors.Dispose(); monitors = null; }
                Progress();
                Notify(phase, true);
                ((IAsyncResult)wave).AsyncWaitHandle.WaitOne(75);
            }
        }
        finally
        {
            // Never release the write lease or replay changes while a worker can still publish.
            try { wave.GetAwaiter().GetResult(); }
            catch (AggregateException) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            finally { wave.Dispose(); }
        }
        Progress();
        token.ThrowIfCancellationRequested();
    }
}
