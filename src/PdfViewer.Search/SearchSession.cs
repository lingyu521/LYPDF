// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Security.Cryptography;

namespace PdfViewer.Search;

public readonly record struct SearchPage(int Total, Hit[] Items, long Revision);
public enum SearchPhase { Idle, Loading, Building, Checking, Rebuilding, Ready, Stopped, Waiting, Cleared, Error }
public sealed record SearchStatus(SearchPhase Phase, bool Scanning, bool Writer, int Count, int Completed, int Volumes,
    int Watching, int Incremental, int Full, int Blocked, int Pending, int Skipped, int Failed, long Revision);

/// <summary>One main window owns one lazily activated session. Events are delivered off the UI thread.</summary>
public sealed partial class SearchSession : IDisposable, IAsyncDisposable
{
    private enum Request { None, Show, Refresh, Rebuild, Stop, Clear }
    private readonly object gate = new();
    private readonly Func<Volume[]> mounted;
    private readonly TimeSpan idle;
    private readonly Storage storage;
    private readonly SearchIndex index;
    private readonly CancellationTokenSource exit = new();
    private Task? worker;
    private Request requested;
    private CancellationTokenSource? operation;
    private bool visible, disposed;

    private SearchStatus status = new(SearchPhase.Idle, false, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    public SearchStatus Status => Volatile.Read(ref status);
    public event Action<SearchStatus>? Changed;
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "PdfSearch", "v2");

    public SearchSession(string? directory = null)
        : this(directory ?? DefaultDirectory, Volume.Local, TimeSpan.FromMinutes(5)) { }

    internal SearchSession(string directory, Func<Volume[]> volumes, TimeSpan idleTimeout)
    {
        storage = new(Storage.LocalPath(directory));
        index = new(storage.Cache);
        mounted = volumes;
        idle = idleTimeout;
    }

    public void Show() => Post(Request.Show);
    public void Refresh(bool rebuild = false) => Post(rebuild ? Request.Rebuild : Request.Refresh);
    public void Clear() => Post(Request.Clear);
    public void Stop() => Post(Request.Stop);

    private void Post(Request request)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (request == Request.Show)
            {
                if (visible && worker != null) return;
                visible = true;
            }
            else if (request == Request.Stop && worker == null) return;
            if (requested != Request.Clear) requested = request;
            if (request != Request.Show) operation?.Cancel();
            worker ??= Task.Factory.StartNew(Run, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Monitor.PulseAll(gate);
        }
    }

    public void Hide()
    {
        lock (gate)
        {
            visible = false;
            if (Status.Phase != SearchPhase.Building) operation?.Cancel();
            Monitor.PulseAll(gate);
        }
    }

    private bool Visible { get { lock (gate) return visible; } }

    public Task<SearchPage> SearchAsync(string query, bool fuzzy = true, int order = -1, bool reverse = false,
        int offset = 0, int limit = 128, CancellationToken cancellationToken = default, SearchFilter? filter = null)
    {
        if (order is < -1 or > 3 || offset < 0 || limit is < 0 or > 4096) throw new ArgumentOutOfRangeException();
        return Schedule(() =>
        {
            var (page, revision) = index.Query(query, fuzzy, order, reverse, offset, limit, cancellationToken, filter);
            return new SearchPage(page.Total, page.Items, revision);
        }, cancellationToken);
    }

    public Task<int> LocateAsync(string pathName, string query, bool fuzzy = true, int order = -1,
        bool reverse = false, CancellationToken cancellationToken = default, SearchFilter? filter = null) =>
        Schedule(() => index.Locate(pathName, query, fuzzy, order, reverse, cancellationToken, filter), cancellationToken);

    public Task<string[]> GetDrivesAsync(CancellationToken cancellationToken = default) =>
        Schedule(() =>
        {
            string[] drives = [];
            Lower.UserWork(() =>
            {
                using var scope = PlaceholderScope.Enter();
                drives = mounted().Select(v => v.Key).ToArray();
            });
            return drives;
        }, cancellationToken);

    static bool WithinFilter(Hit hit, SearchFilter? filter) =>
        (filter?.NameOnly != true || hit.NameOnly) && FilterBounds.Create(filter).Contains(hit);

    public Task<AccessResult> CheckAsync(Hit hit, CancellationToken cancellationToken = default, SearchFilter? filter = null) =>
        Schedule(() =>
        {
            AccessResult result = AccessResult.Error;
            try
            {
                Lower.UserWork(() =>
                {
                    using var scope = PlaceholderScope.Enter();
                    var source = index.Source(hit);
                    if (source == null || hit.FileId is 0 or ulong.MaxValue || !WithinFilter(hit, filter) ||
                        !mounted().Contains(source)) { result = AccessResult.Changed; return; }
                    result = Reach.Check(hit, out _);
                    if (result is AccessResult.Ready or AccessResult.Cloud &&
                        (index.Source(hit) != source || !source.Current)) result = AccessResult.Changed;
                });
            }
            catch (UnauthorizedAccessException) { result = AccessResult.Denied; }
            catch (Exception e) when (Recoverable(e)) { result = AccessResult.Error; }
            return result;
        }, cancellationToken);

    /// <summary>Bind the selected PDF for the duration of the reader's snapshot. Caller must dispose it.</summary>
    public Task<FileStream?> OpenReadAsync(Hit hit, bool cloudConsent = false,
        CancellationToken cancellationToken = default, SearchFilter? filter = null)
    {
        lock (gate) ObjectDisposedException.ThrowIf(disposed, this);
        // A cancelled result must never strand a stream between the work item and its owner.
        return Task.Run<FileStream?>(() =>
        {
            FileStream? pending = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = index.Source(hit);
                if (source == null || !WithinFilter(hit, filter)) return null;
                bool verified = false;
                Lower.UserWork(() =>
                {
                    using var scope = PlaceholderScope.Enter();
                    if (!mounted().Contains(source)) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    pending = Reach.BindRead(hit, cloudConsent);
                    verified = pending != null && source.Current && index.Source(hit) == source;
                });
                cancellationToken.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (!verified || disposed) return null;
                    var stream = pending;
                    pending = null;
                    return stream;
                }
            }
            catch (Exception e) when (Recoverable(e)) { return null; }
            finally { pending?.Dispose(); }
        }, cancellationToken);
    }

    private Task<T> Schedule<T>(Func<T> work, CancellationToken cancellationToken)
    {
        lock (gate) ObjectDisposedException.ThrowIf(disposed, this);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = work();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }, cancellationToken);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Changed = null;
            exit.Cancel();
            operation?.Cancel();
            if (worker == null) Finish();
            Monitor.PulseAll(gate);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        lock (gate) return new(worker ?? Task.CompletedTask);
    }

    private void Finish()
    {
        index.Dispose();
        exit.Dispose();
    }

    private static bool Recoverable(Exception e) => e is IOException or InvalidDataException or
        UnauthorizedAccessException or Win32Exception or CryptographicException or NotSupportedException or
        ArgumentException or InvalidOperationException or OverflowException or EntryPointNotFoundException or
        DllNotFoundException or BadImageFormatException or TypeInitializationException or AggregateException;

    private void Run()
    {
        try
        {
            while (!exit.IsCancellationRequested)
            {
                try { Lower.UserWork(Loop); return; }
                catch (OperationCanceledException) when (exit.IsCancellationRequested) { return; }
                catch (Exception)
                {
                    Release();
                    ResetCounters();
                    failed = 1;
                    // Initialization may fail before Loop consumes Show. Do not spin on
                    // the failed request. A new explicit retry can wake the worker.
                    lock (gate) requested = Request.None;
                    Notify(SearchPhase.Error);
                    lock (gate)
                    {
                        while (!disposed && visible && requested == Request.None) Monitor.Wait(gate);
                        if (!visible || disposed) { requested = Request.None; return; }
                    }
                }
            }
        }
        finally
        {
            Release();
            DropAll();
            lock (gate)
            {
                worker = null;
                if (disposed)
                {
                    Notify(SearchPhase.Idle);
                    Finish();
                }
                else if (visible || requested != Request.None)
                {
                    if (requested == Request.None) requested = Request.Show;
                    worker = Task.Factory.StartNew(Run, CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }
        }
    }

    // Only the coordinator mutates the lease and monitor set. A volume task may commit
    // one partition at a time, and the coordinator joins the entire batch before replay.
    private FileStream? lease;
    private MonitorSet? monitors;
    private Volume[] volumes = [];
    private readonly Dictionary<Volume, (long Time, long Length)> stamps = [];
    private int completed, incremental, full, blocked, pending, skipped, failed;

    private void Release()
    {
        try { monitors?.Dispose(); }
        finally { monitors = null; lease?.Dispose(); lease = null; }
    }

    private void DropAll()
    {
        foreach (var v in index.Volumes()) index.Drop(v);
        stamps.Clear();
        volumes = [];
        ResetCounters();
    }

    private void ResetCounters() => completed = incremental = full = blocked = pending = skipped = failed = 0;

    private void Notify(SearchPhase phase, bool scanning = false)
    {
        var next = new SearchStatus(phase, scanning, lease != null, index.Count, completed, volumes.Length,
            monitors?.Active ?? 0, incremental, full, blocked, pending, skipped, failed, index.Revision);
        if (Status == next) return;
        Volatile.Write(ref status, next);
        try { Changed?.Invoke(next); }
        catch (Exception) { /* A closing window must not break the writer or another window. */ }
    }

    private void Loop()
    {
        if (!W.Check().Standard) throw new UnauthorizedAccessException();
        Engine.RequireLibrary();
        storage.Prepare(true);
        long probeAt = 0;
        long hiddenAt = -1;
        while (!exit.IsCancellationRequested)
        {
            Request command;
            lock (gate)
            {
                command = requested;
                requested = Request.None;
            }
            if (!Visible && command is not (Request.Clear or Request.Refresh or Request.Rebuild))
            {
                Release();
                Notify(SearchPhase.Idle);
                long now = Environment.TickCount64;
                if (hiddenAt < 0) hiddenAt = now;
                int remaining = (int)idle.TotalMilliseconds - (int)(now - hiddenAt);
                if (remaining <= 0) { DropAll(); Notify(SearchPhase.Idle); return; }
                lock (gate)
                {
                    if (!visible && requested == Request.None && !disposed) Monitor.Wait(gate, remaining);
                }
                continue;
            }

            hiddenAt = -1;
            using var token = CancellationTokenSource.CreateLinkedTokenSource(exit.Token);
            lock (gate)
            {
                if (requested != Request.None) continue;
                operation = token;
            }
            try
            {
                if (command == Request.Stop) Notify(SearchPhase.Stopped);
                else if (command != Request.None || Environment.TickCount64 >= probeAt)
                {
                    Poll(command, token.Token);
                    probeAt = Environment.TickCount64 + (lease == null ? 650 : 2500);
                }
                if (Visible && monitors != null && Status.Phase != SearchPhase.Cleared)
                {
                    var patches = monitors.Pump(index, token.Token);
                    if (patches.Length > 0)
                    {
                        skipped += (int)patches.Sum(p => p.Errors);
                        Notify(Status.Phase);
                    }
                }
            }
            catch (OperationCanceledException) { Notify(SearchPhase.Stopped); }
            catch (Exception e) when (Recoverable(e))
            {
                failed++;
                probeAt = Environment.TickCount64 + 2500;
                Notify(SearchPhase.Error);
            }
            finally { lock (gate) operation = null; }
            lock (gate)
            {
                if (visible && requested == Request.None && !disposed) Monitor.Wait(gate, lease == null ? 350 : 125);
            }
        }
    }
}
