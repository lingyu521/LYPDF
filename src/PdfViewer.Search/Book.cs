// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Security.Cryptography;
using System.ComponentModel;
namespace PdfViewer.Search;

[Flags] internal enum Duty : byte { Parent = 1, Tree = 2, Old = 4, Gone = 8 }
internal sealed class Book(Cursor cursor, Dictionary<FileKey, string> dirs, Dictionary<FileKey, Duty> retry)
{
    internal readonly Cursor Position = cursor;
    internal readonly Dictionary<FileKey, string> Dirs = dirs;
    internal readonly Dictionary<FileKey, Duty> Retry = retry;
    internal readonly Dictionary<FileKey, long> DeferUntil = new();
    internal bool Legacy;
    const uint LegacyHeader = 0x324E5355, PartialHeader = 0x334E5355, Header = 0x344E5355;
    static string[] Paths(Volume v, Catalog files)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { Walker.Trim(v.Root) };
        foreach (var folder in files.Keys)
        {
            string? dir = folder;
            while (dir != null && keys.Add(dir))
            {
                if (dir.Length <= 2 || !Walker.Under(dir, v.Key)) throw new InvalidDataException();
                int cut = dir.LastIndexOf('\\');
                if (cut < 2) throw new InvalidDataException();
                dir = dir[..cut];
            }
        }
        return keys.Order(StringComparer.Ordinal).ToArray();
    }
    // The PDX ciphertext is unique to each commit. DPAPI binds this sidecar to those exact
    // bytes and volume. If a write or shutdown interrupts either replacement, re-scan that volume.
    public static Book? Read(SearchIndex ix, Volume v, Catalog files)
    {
        if (string.IsNullOrEmpty(v.Identity)) return null;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(ix.Storage.ReadSide(v), false), Encoding.UTF8);
            uint signature = reader.ReadUInt32();
            if (signature is not (Header or LegacyHeader or PartialHeader) || reader.ReadString() != v.Identity) return null;
            var pos = new Cursor(v.Identity, reader.ReadInt64(), reader.ReadInt64());
            var paths = Paths(v, files);
            if (reader.ReadInt32() != paths.Length) return null;
            Dictionary<FileKey, string> ids = new(paths.Length);
            foreach (string path in paths) ids.Add(new(reader.ReadUInt64()), path);
            int n = reader.ReadInt32();
            if (n is < 0 or > 8192) return null;
            Dictionary<FileKey, Duty> pending = new(n);
            var result = new Book(pos, ids, pending) { Legacy = signature != Header };
            for (int i = 0; i < n; i++)
            {
                FileKey key = new(reader.ReadUInt64(), reader.ReadUInt64());
                Duty flags = (Duty)reader.ReadByte();
                if (flags == 0 || (byte)flags > 15) return null;
                pending.Add(key, flags);
                if (signature != LegacyHeader)
                {
                    var until = reader.ReadInt64();
                    if (until < 0 || until > DateTime.MaxValue.Ticks) return null;
                    if (until > 0) result.DeferUntil.Add(key, until);
                }
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length) return null;
            return result;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or UnauthorizedAccessException or ArgumentException or KeyNotFoundException or FormatException) { return null; }
    }
    public static long Save(SearchIndex ix, Volume v, Catalog files, Cursor pos, Book? prior,
        Dictionary<FileKey, Duty> pending, HashSet<FileKey>? discard, CancellationToken token, Dictionary<string, FileKey>? observed = null, Dictionary<FileKey, long>? limited = null)
    {
        if (pos.Volume != v.Identity || pending.Count > 8192 || v.Identity.Length == 0) throw new InvalidDataException();
        var paths = Paths(v, files);
        var retained = prior?.Dirs.Where(p => discard?.Contains(p.Key) != true)
             .ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, true);
        writer.Write(prior?.Legacy == true ? PartialHeader : Header); writer.Write(v.Identity);
        writer.Write(pos.Journal); writer.Write(pos.Next); writer.Write(paths.Length);
        var seen = new HashSet<FileKey>();
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            FileKey id = default;
            if ((retained == null || !retained.TryGetValue(path, out id)) && (observed == null || !observed.TryGetValue(path, out id)))
            {
                try { id = Mapping.Id(Walker.Canonical(path)); }
                catch (Win32Exception) when (path.Length > 2) { id = Mapping.Id(@"\\?\" + path); }
            }
            if (id.High != 0 || !seen.Add(id)) throw new InvalidDataException("directory identity");
            writer.Write(id.Low);
        }
        writer.Write(pending.Count);
        foreach (var (key, flags) in pending)
        {
            writer.Write(key.Low); writer.Write(key.High); writer.Write((byte)flags);
            writer.Write((limited ?? prior?.DeferUntil)?.GetValueOrDefault(key) ?? 0L);
        }
        writer.Flush(); token.ThrowIfCancellationRequested();
        return ix.Storage.WriteSide(v, ms.ToArray());
    }
    public static void PublishLive(SearchIndex ix, Volume v, Catalog old, Catalog next, CancellationToken token)
    {
        var state = Read(ix, v, old);
        ix.Publish(v, next, token);
        // Retain the previous log position. The next pass safely replays any in-flight events.
        if (state != null) Save(ix, v, next, state.Position, state, state.Retry, null, token);
    }
}
