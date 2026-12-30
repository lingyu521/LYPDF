// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace PdfViewer.Search;

public enum Presence : byte { Local = 0, Synced = 1, Remote = 2, Unavailable = 3 }
public enum AccessResult { Ready, Cloud, Denied, Busy, Missing, Unsafe, Changed, Error }

internal static class Reach
{
    const uint Deferred = 0x1000 | 0x40000 | 0x400000;
    const uint Reparse = 0x400, DirectoryBit = 0x10;
    internal const ulong SizeMask = 0x3fffffffffffffff;
    [StructLayout(LayoutKind.Sequential)] struct TagInfo { public uint Attributes, Tag; }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out TagInfo data, uint len);
    [DllImport("cldapi.dll", ExactSpelling = true)]
    static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint tag);
    internal static bool CloudTag(uint tag) => (tag & 0xffff0fffu) == 0x9000001au;
    internal static string Long(string path) => path.Length >= 248 && !path.StartsWith(@"\\?\", StringComparison.Ordinal) ? @"\\?\" + path : path;
    internal static uint Tag(string path)
    {
        using var h = W.CreateFile(Long(path), 0, 7, 0, 3, 0x02300000, 0);
        if (h.IsInvalid) return 0;
        if (GetFileInformationByHandleEx(h, 9, out var data, 8) && data.Tag != 0) return data.Tag;
        byte[] b = new byte[16384];
        return W.DeviceIoControl(h, 0x900a8, null, 0, b, b.Length, out var n, 0) && n >= 8 ? W.U32(b, 0) : 0;
    }
    internal static Presence Classify(uint attr, uint tag)
    {
        if ((attr & Reparse) != 0 && !CloudTag(tag)) return Presence.Unavailable;
        if ((attr & Deferred) != 0) return Presence.Remote;
        if ((attr & Reparse) == 0) return Presence.Local;
        try
        {
            uint state = CfGetPlaceholderStateFromAttributeTag(attr, tag);
            if (state == uint.MaxValue || (state & 0x30) != 0) return Presence.Remote;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return Presence.Remote; }
        return Presence.Synced;
    }
    internal static bool NeedsCheck(uint attr) => (attr & (Reparse | Deferred)) != 0;
    internal static Presence Inspect(string path, uint attr) => Classify(attr, (attr & Reparse) == 0 ? 0 : Tag(path));
    internal static bool CanList(string path, FileAttributes attr) =>
        (attr & FileAttributes.Directory) != 0 && Inspect(path, (uint)attr) is Presence.Local or Presence.Synced;
    internal static bool VerifyDirectory(string path, FileKey? expected = null)
    {
        using var scope = PlaceholderScope.Enter();
        string clean = Walker.Canonical(path);
        if (!Path.IsPathFullyQualified(clean) || clean.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (clean != Path.GetFullPath(clean) || clean.AsSpan(2).Contains(':')) return false;
        var ancestors = new Stack<string>();
        for (string? p = clean; p != null; p = Path.GetDirectoryName(p)) ancestors.Push(p);
        bool restricted = false;
        while (ancestors.TryPop(out string? current))
        {
            try { if (!CanList(current, File.GetAttributes(current))) return false; }
            catch (UnauthorizedAccessException) when (current != clean) { restricted = true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
        if (!restricted && expected == null) return true;
        try
        {
            var id = Mapping.Id(clean);
            if (expected.HasValue && id != expected.Value) return false;
            if (!restricted) return true;
            // The parent may deny attribute reads while the child explicitly allows listing.
            // Require the same local ID and canonical name via the volume and a list-only handle.
            using var root = new Journal(Path.GetPathRoot(clean)!);
            if (root.OpenError != 0 || Mapping.Resolve(root.Handle, id, out var final) != 0 ||
                !string.Equals(Walker.Trim(final), Walker.Trim(clean), StringComparison.OrdinalIgnoreCase)) return false;
            using var h = W.OpenDir(Long(clean), 1);
            return !h.IsInvalid && Mapping.Exact(h, id, clean);
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }
    internal static long UtcTicks(long fileTime) =>
        fileTime > 0 && fileTime <= DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks
            ? DateTime.FromFileTimeUtc(fileTime).Ticks : 0;

    static AccessResult VerifyHandle(SafeFileHandle h, Hit hit, out Presence current)
    {
        current = Presence.Unavailable;
        if (h.IsInvalid) return Error(W.Last());
        byte[] info = new byte[52]; // BY_HANDLE_FILE_INFORMATION
        if (!Mapping.GetFileInformationByHandle(h, info)) return Error(W.Last());
        uint attr = W.U32(info, 0);
        if ((attr & DirectoryBit) != 0) return AccessResult.Unsafe;
        uint tag = 0;
        if ((attr & Reparse) != 0)
        {
            if (!GetFileInformationByHandleEx(h, 9, out var attributes, 8)) return AccessResult.Unsafe;
            tag = attributes.Tag;
        }
        current = Classify(attr, tag);
        if (current == Presence.Unavailable) return AccessResult.Unsafe;
        ulong size = ((ulong)W.U32(info, 32) << 32) | W.U32(info, 36);
        ulong id = ((ulong)W.U32(info, 44) << 32) | W.U32(info, 48);
        if (hit.State != current || hit.Size != size || hit.LastWriteUtcTicks != UtcTicks(W.I64(info, 20)) ||
            hit.FileId != 0 && hit.FileId != id) return AccessResult.Changed;
        if (current == Presence.Remote) return AccessResult.Cloud;
        return size == 0 ? AccessResult.Error : AccessResult.Ready;
    }

    internal static AccessResult Check(Hit hit, out Presence presence, bool requestRead = true)
    {
        using var scope = PlaceholderScope.Enter();
        presence = Presence.Unavailable;
        if (!Walker.IsPdf(hit.Name) || hit.Name.AsSpan().ContainsAny('\\', '/', ':') || hit.Name.Contains('\0') ||
            !Path.IsPathFullyQualified(hit.PathName) || !VerifyDirectory(hit.Folder)) return AccessResult.Unsafe;
        if (hit.LastWriteTimeUtc == null) return AccessResult.Changed;
        try
        {
            string path = Long(hit.PathName);
            // No data access for a placeholder. Never follow a final symlink or request hydration.
            using var metadata = W.CreateFile(path, 0x80, 7, 0, 3, 0x00300000, 0);
            var result = VerifyHandle(metadata, hit, out presence);
            if (result != AccessResult.Ready || !requestRead) return result;
            // Verify again on the actual permissions probe. Neither handle reads PDF content.
            using var readable = W.CreateFile(path, 0x80000000, 7, 0, 3, 0x00300000, 0);
            return VerifyHandle(readable, hit, out presence);
        }
        catch (UnauthorizedAccessException) { return AccessResult.Denied; }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return Error(e.HResult & 0xffff); }
    }
    // The returned stream owns the exact handle just checked. This component never reads its data.
    internal static FileStream? BindRead(Hit hit, bool cloudConsent)
    {
        if (hit.FileId is 0 or ulong.MaxValue || hit.Size == 0 || string.IsNullOrEmpty(hit.VolumeIdentity)) return null;
        bool cloud = hit.State == Presence.Remote;
        if (cloud && !cloudConsent) return null;
        AccessResult expected = cloud ? AccessResult.Cloud : AccessResult.Ready;
        if (Check(hit, out _, requestRead: false) != expected) return null;
        // OPEN_REPARSE_POINT never follows a replacement symlink. OPEN_NO_RECALL is
        // removed only for a remote item the user has explicitly agreed to retrieve.
        var handle = W.CreateFile(Long(hit.PathName), 0x80000000, (uint)FileShare.Read,
            0, 3, cloud ? 0x00200000u : 0x00300000u, 0);
        try
        {
            if (VerifyHandle(handle, hit, out _) != expected || !Mapping.SameFilePath(handle, hit)) return null;
            var stream = new FileStream(handle, FileAccess.Read, 65536, isAsync: false);
            handle = null;
            return stream;
        }
        finally { handle?.Dispose(); }
    }

    static AccessResult Error(int e) => e switch { 2 or 3 => AccessResult.Missing, 5 => AccessResult.Denied, 32 or 33 => AccessResult.Busy, _ => AccessResult.Error };
    internal static ulong Pack(Leaf l)
    {
        if (l.Size > SizeMask || l.State > Presence.Remote || l.LastWriteUtcTicks < 0 || l.LastWriteUtcTicks > DateTime.MaxValue.Ticks) throw new InvalidDataException("invalid file metadata");
        return l.Size | ((ulong)l.State << 62);
    }
}
