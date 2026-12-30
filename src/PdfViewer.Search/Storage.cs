// SPDX-License-Identifier: GPL-3.0-only

namespace PdfViewer.Search;

internal sealed class Storage(string directory)
{
    private readonly string marker = Path.Combine(directory, ".lypdf-search-v1");
    private readonly string cleared = Path.Combine(directory, ".cleared");
    internal Cache Cache { get; } = new(directory);
    internal bool Cleared => File.Exists(cleared);

    internal static string LocalPath(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) ||
            directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Expected a dedicated local search directory.");
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string? root = Path.GetPathRoot(path);
        if (root is not { Length: 3 } || path.Length <= root.Length)
            throw new ArgumentException("Invalid search directory.");
        return path;
    }

    private static void LocalOnly(string path)
    {
        try
        {
            if (Reach.NeedsCheck((uint)File.GetAttributes(path)))
                throw new InvalidDataException("Unsafe search cache.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal void Prepare(bool create)
    {
        using var scope = PlaceholderScope.Enter();
        string root = Path.GetPathRoot(directory)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException();
        string path = root;
        foreach (string component in directory[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, component);
            LocalOnly(path);
        }
        if (!create) return;
        Directory.CreateDirectory(directory);
        LocalOnly(directory);
        LocalOnly(marker);
        LocalOnly(cleared);
        // Never claim an existing directory containing private snapshots of another application.
        if (!File.Exists(marker) && Directory.EnumerateFiles(directory).Any(IsSnapshot))
            throw new InvalidDataException("Search cache belongs to another installation.");
    }

    private static bool IsSnapshot(string name)
    {
        var file = Path.GetFileName(name);
        return file.Length == 5 && char.IsAsciiLetter(file[0]) &&
            (file.EndsWith(".pdx", StringComparison.OrdinalIgnoreCase) ||
             file.EndsWith(".usn", StringComparison.OrdinalIgnoreCase));
    }

    // The open kernel handle is the lease. A crash or normal close releases it even if
    // the format marker survives. A reader never deletes or steals a live lease.
    internal FileStream? TryAcquire()
    {
        LocalOnly(marker);
        FileStream lease;
        try { lease = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33) { return null; }
        try
        {
            // Legacy leases were empty. Never migrate, overwrite or clear a legacy snapshot.
            if (lease.Length == 0 && !Directory.EnumerateFiles(directory).Any(IsSnapshot) && !Cleared)
            {
                lease.Write("PDF3"u8);
                lease.Flush(true);
            }
            else
            {
                Span<byte> version = stackalloc byte[4];
                if (lease.Length != version.Length || lease.Read(version) != version.Length || !version.SequenceEqual("PDF3"u8))
                    throw new InvalidDataException("Unsupported search cache version.");
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    internal void Clear()
    {
        using (new FileStream(cleared, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { }
        foreach (string path in Directory.EnumerateFiles(directory))
        {
            string file = Path.GetFileName(path);
            bool temporary = file.Length == 42 && file[5] == '.' && file.EndsWith(".tmp", StringComparison.Ordinal) &&
                Guid.TryParseExact(file.AsSpan(6, 32), "N", out _) && IsSnapshot(file[..5]);
            if (!temporary && !IsSnapshot(file)) continue;
            LocalOnly(path);
            File.Delete(path);
        }
    }

    internal void Resume() => File.Delete(cleared);

    internal (long Time, long Length) Stamp(Volume volume)
    {
        var file = new FileInfo(Cache.FileFor(volume));
        return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : default;
    }
}

public static class SearchSnapshots
{
    // Offline review of committed snapshots. No watcher, write lease, journal read or rebuild.
    public static Hit[] Load(string directory)
    {
        var storage = new Storage(Storage.LocalPath(directory));
        List<Hit> results = [];
        Lower.UserWork(() =>
        {
            using var scope = PlaceholderScope.Enter();
            storage.Prepare(false);
            if (storage.Cleared) return;
            foreach (var v in Volume.Local())
            {
                if (!File.Exists(storage.Cache.FileFor(v))) continue;
                results.AddRange(Codec.Decode(storage.Cache.Load(v), v.Root).All(v.Identity));
            }
            if (storage.Cleared) results.Clear();
        });
        return results.ToArray();
    }
}
