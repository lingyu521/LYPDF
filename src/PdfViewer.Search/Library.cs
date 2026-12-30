// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PdfViewer.Search;

internal readonly record struct Leaf(string Name, ulong Size, Presence State = Presence.Local,
    long LastWriteUtcTicks = 0, ulong FileId = 0);
public readonly record struct Hit(string Folder, string Name, ulong Size, Presence State = Presence.Local,
    long LastWriteUtcTicks = 0, ulong FileId = 0)
{
    internal string? VolumeIdentity { get; init; }
    // A row from a prior path-inclusive search must not satisfy a new name-only request.
    internal bool NameOnly { get; init; }
    public DateTime? LastWriteTimeUtc => LastWriteUtcTicks > 0 && LastWriteUtcTicks <= DateTime.MaxValue.Ticks
        ? new DateTime(LastWriteUtcTicks, DateTimeKind.Utc) : null;
    public string PathName => Folder + "\\" + Name;
}
internal readonly record struct Page(int Total, Hit[] Items);
internal sealed record Volume(string Root, string Identity)
{
    public string Key => Root[..2];
    internal string Mount => Path.GetPathRoot(Root)!;
    internal bool WholeVolume => Root == Mount;
    internal bool Current => Identity.Length != 0 && W.VolumeId(Mount) == Identity;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder id, int n);
    public static Volume[] Local()
    {
        var result = new List<Volume>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
                StringBuilder id = new(128);
                string identity = GetVolumeNameForVolumeMountPoint(d.Name, id, 128) ? id.ToString() : "";
                result.Add(new(d.Name, identity));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return result.OrderBy(x => x.Root, StringComparer.Ordinal).ToArray();
    }
}
internal sealed class WalkStats
{
    internal readonly HashSet<string> Missed = new(StringComparer.OrdinalIgnoreCase);
    public long Directories, Files, Pdfs, Links, LinkFiles, Denied, Errors, Retries;
    public readonly Dictionary<string, int> Kinds = new();
    public void Error(Exception e) { Errors++; string key = e.GetType().Name + "-" + e.HResult.ToString("X8"); Kinds[key] = Kinds.GetValueOrDefault(key) + 1; }
    public object Summary() => new { retries = Retries, kinds = Kinds, dirs = Directories, files = Files, pdfs = Pdfs, skipDirs = Links, skipFiles = LinkFiles, denied = Denied, errors = Errors };
}
internal sealed class Catalog : Dictionary<string, Leaf[]>
{
    public Catalog() : base(StringComparer.Ordinal) { }
    public int Files => Values.Sum(a => a.Length);
    public IEnumerable<Hit> All(string? identity = null)
    {
        foreach (var (folder, entries) in this) foreach (var item in entries)
            yield return new Hit(folder, item.Name, item.Size, item.State, item.LastWriteUtcTicks, item.FileId) { VolumeIdentity = identity };
    }
}
internal static class Walker
{
    static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false, BufferSize = 16384 };
    public static bool IsPdf(ReadOnlySpan<char> name) => name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    public static string Trim(string folder) => folder.TrimEnd('\\');
    public static string Canonical(string folder) => folder.Length == 2 ? folder + "\\" : folder;
    public static bool Under(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        (path.Length > folder.Length && path[folder.Length] == '\\' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    public static bool CanWalk(string path) => Reach.VerifyDirectory(path);
    public static Catalog Read(string root, WalkStats stats, CancellationToken token, bool recursive = true, Action<string>? failed = null)
    {
        using var scope = PlaceholderScope.Enter();
        Catalog result = new();
        var todo = new Stack<string>();
        todo.Push(Canonical(root));
        while (todo.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            List<Leaf>? rows = null;
            bool exact = folder.StartsWith(@"\\?\", StringComparison.Ordinal);
            string label = exact ? folder[4..] : folder;
            bool sawEntry = false;
            try
            {
                // All data comes from directory entries, without opening any PDFs.
                void Collect(ReadOnlySpan<char> name, uint flags, ulong size, long ticks, ulong id)
                {
                    sawEntry = true;
                    bool link = Reach.NeedsCheck(flags);
                    if ((flags & 16) != 0)
                    {
                        if (!recursive && !link) return;
                        var child = Path.Combine(folder, name.ToString());
                        if (link && !Reach.CanList(child, (FileAttributes)flags))
                        {
                            stats.Links++;
                            if (Reach.Inspect(child, flags) == Presence.Remote) stats.Missed.Add(Trim(child));
                        }
                        else if (recursive) todo.Push(child);
                    }
                    else
                    {
                        if ((++stats.Files & 4095) == 0) token.ThrowIfCancellationRequested();
                        if (!IsPdf(name)) return;
                        var file = name.ToString();
                        var kind = link ? Reach.Inspect(Path.Combine(folder, file), flags) : Presence.Local;
                        if (kind == Presence.Unavailable) stats.LinkFiles++;
                        else if (file.Length > 255 || label.Length > 32767) stats.Errors++;
                        else
                        {
                            (rows ??= new()).Add(new(file, size, kind, ticks, id));
                            stats.Pdfs++;
                        }
                    }
                }
                if (!RapidWalk.TryList(folder, Collect, token))
                {
                    // Providers without file IDs still expose time and size in ordinary directory records.
                    var entries = new FileSystemEnumerable<byte>(folder, (ref FileSystemEntry e) =>
                    {
                        long ticks = e.LastWriteTimeUtc.UtcTicks;
                        Collect(e.FileName, (uint)e.Attributes, (ulong)e.Length,
                            ticks > DateTime.FromFileTimeUtc(0).Ticks ? ticks : 0, 0);
                        return 0;
                    }, Options);
                    foreach (byte _ in entries) { }
                }
                stats.Directories++;
            }
            catch (DirectoryNotFoundException) when (!exact && !sawEntry)
            {
                stats.Retries++; todo.Push(@"\\?\" + folder); continue;
            }
            catch (UnauthorizedAccessException) { stats.Denied++; stats.Missed.Add(Trim(label)); failed?.Invoke(Trim(label)); rows = null; }
            catch (Exception e) when (e is IOException or ArgumentException or System.Security.SecurityException) { stats.Error(e); stats.Missed.Add(Trim(label)); failed?.Invoke(Trim(label)); rows = null; }
            if (rows != null)
            {
                rows.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                result[Trim(label)] = rows.ToArray();
            }
        }
        return result;
    }
}

internal ref struct Input(ReadOnlySpan<byte> data)
{
    ReadOnlySpan<byte> bytes = data;
    public int Count => bytes.Length;
    public int U32() { int a = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes); bytes = bytes[4..]; return a; }
    public ulong U64() { ulong a = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes); bytes = bytes[8..]; return a; }
    public string Text() { int n = checked(2 * U32()); var t = new string(MemoryMarshal.Cast<byte, char>(bytes[..n])); bytes = bytes[n..]; return t; }
}
internal static class Codec
{
    public const int Magic = 0x33464450;
    static void Text(BinaryWriter writer, string text) { writer.Write(text.Length); writer.Write(MemoryMarshal.AsBytes(text.AsSpan())); }
    public static byte[] Encode(Catalog map)
    {
        // Size the transient plaintext once. Avoid growing and then copying large buffers on every update.
        long length = 12;
        foreach (var (folder, rows) in map)
        {
            length += 8 + 2L * folder.Length;
            foreach (var f in rows) length += 28 + 2L * f.Name.Length;
        }
        if (length > 256L * 1024 * 1024) throw new InvalidDataException();
        byte[] bytes = new byte[(int)length];
        using MemoryStream ms = new(bytes);
        using BinaryWriter w = new(ms);
        w.Write(Magic); w.Write(map.Files); w.Write(map.Count);
        foreach (var name in map.Keys.Order(StringComparer.Ordinal))
        {
            Text(w, name);
            w.Write(map[name].Length);
            foreach (var f in map[name]) { w.Write(Reach.Pack(f)); w.Write(f.LastWriteUtcTicks); w.Write(f.FileId); Text(w, f.Name); }
        }
        if (ms.Position != length) throw new InvalidDataException();
        return bytes;
    }
    public static Catalog Decode(byte[] bytes, string root)
    {
        Input r = new(bytes);
        if (r.U32() != Magic) throw new InvalidDataException();
        int n = r.U32(), groups = r.U32();
        if (n < 0 || n > 1500000 || groups < 0 || groups > 500000 || groups > n) throw new InvalidDataException();
        Catalog result = new();
        for (int i = 0; i < groups; i++)
        {
            string d = r.Text(); int k = r.U32();
            if (k < 1 || k > n || !Walker.Under(d, Walker.Trim(root)) || d.Length > 32767) throw new InvalidDataException();
            n -= k;
            Leaf[] rows = new Leaf[k];
            for (int j = 0; j < k; j++)
            {
                ulong size = r.U64(), ticks = r.U64(), id = r.U64(); string name = r.Text();
                if (ticks > (ulong)DateTime.MaxValue.Ticks || name.Contains('\0')) throw new InvalidDataException();
                if (name.Length > 255 || name.AsSpan().ContainsAny('\\', '/', ':') || !Walker.IsPdf(name)) throw new InvalidDataException();
                if ((size >> 62) > 2) throw new InvalidDataException();
                rows[j] = new(name, size & Reach.SizeMask, (Presence)(size >> 62), (long)ticks, id);
            }
            result.Add(d, rows);
        }
        if (r.Count != 0 || n != 0) throw new InvalidDataException();
        return result;
    }
}
internal sealed class Cache(string directory)
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> proofs = new();
    static readonly byte[] Prefix = Encoding.ASCII.GetBytes("USN2");
    internal string Side(Volume v) => Path.ChangeExtension(FileFor(v), ".usn");
    byte[] SideSalt(Volume v) => [.. Prefix, .. Salt(v), .. proofs[v.Key]];
    internal byte[] ReadSide(Volume v)
    {
        if (new FileInfo(Side(v)).Length > 64L * 1024 * 1024) throw new InvalidDataException();
        return UserProtection.Unprotect(ReadShared(Side(v), 64), SideSalt(v));
    }
    internal long WriteSide(Volume v, byte[] plain)
    {
        var encrypted = UserProtection.Protect(plain, SideSalt(v));
        return Replace(Side(v), encrypted);
    }
    public string FileFor(Volume v) => Path.Combine(directory, v.Key[0] + ".pdx");
    static byte[] Salt(Volume v) => Encoding.UTF8.GetBytes("LYPDF/PdfSearch/v2/" + v.Key + "/" + v.Identity);
    public long Save(Volume v, byte[] data)
    {
        if (string.IsNullOrEmpty(v.Identity)) throw new IOException("Missing volume identity.");
        Directory.CreateDirectory(directory);
        var encoded = UserProtection.Protect(data, Salt(v));
        long size = Replace(FileFor(v), encoded);
        proofs[v.Key] = SHA256.HashData(encoded);
        return size;
    }
    // Old readers may keep the previous generation open across an atomic replacement.
    static byte[] ReadShared(string path, int limitMiB)
    {
        var flags = File.GetAttributes(path);
        if (Reach.NeedsCheck((uint)flags)) throw new InvalidDataException();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > limitMiB * 1024L * 1024) throw new InvalidDataException();
        var bytes = GC.AllocateUninitializedArray<byte>((int)stream.Length);
        stream.ReadExactly(bytes);
        return bytes;
    }
    static long Replace(string path, byte[] encoded)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool own = false;
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                own = true; fs.Write(encoded); fs.Flush(true);
            }
            File.Move(temp, path, true); own = false;
            return encoded.LongLength;
        }
        finally { if (own) File.Delete(temp); }
    }
    public byte[] Load(Volume v)
    {
        if (string.IsNullOrEmpty(v.Identity)) throw new InvalidDataException();
        var p = FileFor(v);
        if (new FileInfo(p).Length > 270L * 1024 * 1024) throw new InvalidDataException();
        var bytes = ReadShared(p, 270);
        var data = UserProtection.Unprotect(bytes, Salt(v));
        proofs[v.Key] = SHA256.HashData(bytes);
        return data;
    }
}
