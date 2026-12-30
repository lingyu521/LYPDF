// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using H = Microsoft.Win32.SafeHandles.SafeFileHandle;
using static PdfViewer.Search.W;
namespace PdfViewer.Search;

readonly record struct FileKey(ulong Low, ulong High = 0);
readonly record struct Record(FileKey File, FileKey Parent, long Usn, uint Reason, uint Attr, int NameBytes, int Version);
record Cursor(string Volume, long Journal, long Next);
class Batch
{
    public readonly List<Record> Items = new();
    public long Bytes;
    public int Calls;
    public double Ms;
    public required Cursor End;
    public object Summary() => new
    {
        records = Items.Count,
        parents = Items.Select(x => x.Parent).Distinct().Count(),
        version2 = Items.Count(x => x.Version == 2),
        version3 = Items.Count(x => x.Version == 3),
        names = Items.Count(x => x.NameBytes > 0),
        dirs = Items.Count(x => (x.Attr & 16) != 0),
        bytes = Bytes,
        calls = Calls,
        ms = Ms
    };
}
static class Feed
{
    public static Cursor Mark(string root)
    {
        using var j = new Journal(root); int err = j.Query(out var st);
        if (err != 0 || st == null) throw new Win32Exception(err);
        return new(VolumeId(root), st.Id, st.Next);
    }
    public static bool Valid(Cursor c, string vol, Journal.State s) =>
        c.Volume == vol && c.Journal == s.Id && c.Next >= s.First && c.Next >= s.Lowest && c.Next <= s.Next;
    public static Batch Read(string root, Cursor from, CancellationToken cancel = default)
    {
        var time = Stopwatch.StartNew(); using var j = new Journal(root); int err = j.Query(out var st);
        if (err != 0 || st == null) throw new Win32Exception(err);
        string vol = VolumeId(root);
        if (!Valid(from, vol, st)) throw new InvalidDataException("stale cursor");
        var batch = new Batch { End = new(vol, st.Id, st.Next) };
        byte[] buf = new byte[256 * 1024];
        long at = from.Next, last = at - 1;
        // Snapshot [from, next) once. Never chase records generated during the examination.
        do
        {
            cancel.ThrowIfCancellationRequested();
            err = j.Read(st.Id, at, buf, out int n);
            if (err != 0) throw new Win32Exception(err);
            batch.Calls++; batch.Bytes += n;
            if (batch.Bytes > 16L * 1024 * 1024) throw new InvalidOperationException("budget");
            long next = I64(buf, 0);
            if (next < at || next == at && at < st.Next) throw new InvalidDataException("cursor stalled");
            for (int p = 8; p < n;)
            {
                if (n - p < 8) throw new InvalidDataException("header");
                int len = checked((int)U32(buf, p)); int v = U16(buf, p + 4);
                if (v != 2 && v != 3) throw new NotSupportedException("unexpected version");
                int off = v == 2 ? 0 : 16;
                if (len < 60 + off || len > n - p) throw new InvalidDataException("length");
                long seq = I64(buf, p + 24 + off);
                if (seq < at || seq >= next || seq <= last) throw new InvalidDataException("order");
                last = seq;
                int nameBytes = U16(buf, p + 56 + off), nameOffset = U16(buf, p + 58 + off);
                if ((nameBytes & 1) != 0 || nameBytes != 0 && (nameOffset < 60 + off || nameOffset + nameBytes > len)) throw new InvalidDataException("name");
                if (seq < st.Next)
                {
                    var file = new FileKey(U64(buf, p + 8), v == 2 ? 0 : U64(buf, p + 16));
                    var parent = new FileKey(U64(buf, p + 16 + off / 2), v == 2 ? 0 : U64(buf, p + 32));
                    batch.Items.Add(new(file, parent, seq, U32(buf, p + 40 + off), U32(buf, p + 52 + off), nameBytes, v));
                }
                p += len;
            }
            at = next;
        } while (at < st.Next);
        Array.Clear(buf);
        err = j.Query(out var after);
        if (err != 0 || after == null || !Valid(from, vol, after) || after.Next < batch.End.Next) throw new InvalidDataException("changed journal");
        batch.Ms = time.Elapsed.TotalMilliseconds; return batch;
    }
    public static bool GapChecks(string root, Cursor c)
    {
        using var j = new Journal(root); if (j.Query(out var s) != 0 || s == null) return false;
        var vol = VolumeId(root);
        return Valid(c, vol, s) && !Valid(c with { Volume = "mismatch" }, vol, s) && !Valid(c with { Journal = c.Journal ^ 1 }, vol, s)
            && !Valid(c with { Next = Math.Max(s.Lowest, s.First) - 1 }, vol, s) && !Valid(c with { Next = s.Next + 1 }, vol, s);
    }
}
static class Mapping
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern H OpenFileById(H hint, byte[] desc, uint rights, uint share, IntPtr att, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(H h, StringBuilder output, uint len, uint mode);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetFileInformationByHandle(H h, [Out] byte[] output);
    internal static bool SameFilePath(H handle, Hit hit)
    {
        // VOLUME_NAME_GUID | FILE_NAME_NORMALIZED identifies the actual volume reached by
        // the open, including a parent that was replaced or remounted during validation.
        string expected = hit.VolumeIdentity + hit.PathName[3..];
        var name = new StringBuilder(expected.Length + 1);
        uint length = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 1);
        return length == expected.Length && name.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    public static FileKey Id(string path)
    {
        // Raw P/Invoke does not expand long paths like System.IO. Use the exact
        // local spelling recorded by the directory iterator for long components.
        if (path.Length >= 248 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
            path = @"\\?\" + path;
        using var h = OpenDir(path, 0x80);
        if (h.IsInvalid) throw new Win32Exception(Last());
        var data = new byte[52];
        if (!GetFileInformationByHandle(h, data)) throw new Win32Exception(Last());
        if ((U32(data, 0) & 0x400) != 0 && !Reach.CanList(path, (FileAttributes)U32(data, 0))) throw new InvalidDataException("link");
        return new(((ulong)U32(data, 44) << 32) | U32(data, 48));
    }
    internal static bool Exact(H h, FileKey id, string path)
    {
        byte[] data = new byte[52];
        if (!GetFileInformationByHandle(h, data) || (U32(data, 0) & 16) == 0 ||
            (((ulong)U32(data, 44) << 32) | U32(data, 48)) != id.Low || id.High != 0) return false;
        var b = new StringBuilder(Math.Min(path.Length + 32, 32768));
        var n = GetFinalPathNameByHandle(h, b, (uint)b.Capacity, 0);
        if (n == 0 || n >= b.Capacity) return false;
        string result = b.ToString();
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            string.Equals(Walker.Trim(result[4..]), Walker.Trim(path), StringComparison.OrdinalIgnoreCase);
    }
    public static int Resolve(H hint, FileKey id, out string path)
    {
        path = "";
        byte[] desc = new byte[24];
        Set32(desc, 0, 24); Set32(desc, 4, id.High == 0 ? 0u : 2u);
        Set64(desc, 8, unchecked((long)id.Low)); Set64(desc, 16, unchecked((long)id.High));
        // Read attributes only, no data access and no traversal of reparse points.
        using var h = OpenFileById(hint, desc, 0x80, 7, 0, 0x02000000u | 0x00200000u);
        if (h.IsInvalid) return Last();
        var b = new StringBuilder(512); uint n = GetFinalPathNameByHandle(h, b, (uint)b.Capacity, 0);
        if (n >= b.Capacity && n < 32768) { b.EnsureCapacity((int)n + 1); n = GetFinalPathNameByHandle(h, b, (uint)b.Capacity, 0); }
        if (n == 0) return Last();
        if (n >= b.Capacity) return 206;
        path = b.ToString();
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return 0;
    }
}
