// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.ComponentModel;
using System.Buffers.Binary;
using static System.Buffers.Binary.BinaryPrimitives;
using H = Microsoft.Win32.SafeHandles.SafeFileHandle;
namespace PdfViewer.Search;

static class W
{
    [DllImport("advapi32", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int type, IntPtr p, int size, out int needed);
    [DllImport("advapi32")] static extern bool IsTokenRestricted(IntPtr token);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeName(string? sys, ref long luid, StringBuilder name, ref int n);
    public record Rights(bool Admin, bool Elevated, int Integrity, bool Restricted, string ElevationType, int SensitivePresent, int SensitiveEnabled)
    {
        public bool Standard => !Admin && !Elevated && Integrity <= 8192 && SensitiveEnabled == 0;
    }
    public static Rights Check()
    {
        using var id = WindowsIdentity.GetCurrent();
        var token = id.Token;
        bool admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        var buf = Marshal.AllocHGlobal(65536);
        try
        {
            int Read(int which)
            {
                GetTokenInformation(token, which, 0, 0, out int needed);
                if (needed < 4 || needed > 65536) throw new Win32Exception(Last(), "SizeToken" + which);
                if (!GetTokenInformation(token, which, buf, needed, out int length)) throw new Win32Exception(Last(), "ReadToken" + which);
                if (length < 4) throw new InvalidDataException();
                return Marshal.ReadInt32(buf);
            }
            bool elev = Read(20) != 0;
            string type = Read(18) switch { 2 => "Full", 3 => "Limited", _ => "Default" };
            Read(25);
            int il = int.Parse(new SecurityIdentifier(Marshal.ReadIntPtr(buf)).Value.Split('-').Last());
            int count = Read(3), conflict = 0, present = 0;
            for (int k = 0; k < count; k++)
            {
                long luid = Marshal.ReadInt64(buf, 4 + k * 12);
                int enabled = Marshal.ReadInt32(buf, 12 + k * 12) & 2;
                var sb = new StringBuilder(256); int n = sb.Capacity;
                if (!LookupPrivilegeName(null, ref luid, sb, ref n)) throw new Win32Exception();
                if (sb.ToString() is "SeBackupPrivilege" or "SeRestorePrivilege" or "SeManageVolumePrivilege" or "SeTakeOwnershipPrivilege")
                {
                    present++; if (enabled != 0) conflict++;
                }
            }
            var check = new Rights(admin, elev, il, IsTokenRestricted(token), type, present, conflict); GC.KeepAlive(id); return check;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern H CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    public static extern bool DeviceIoControl(H h, uint code, byte[]? input, int size, [Out] byte[] output, int cap, out int len, IntPtr ov);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumeNameForVolumeMountPoint(string mount, StringBuilder text, int size);
    public static H OpenDir(string root, uint rights = 0x20) => CreateFile(root, rights, 7, 0, 3, 0x02000000u | 0x00200000u, 0);
    public static long I64(byte[] a, int offset) => ReadInt64LittleEndian(a.AsSpan(offset, 8));
    public static ulong U64(byte[] a, int offset) => ReadUInt64LittleEndian(a.AsSpan(offset, 8));
    public static uint U32(byte[] a, int offset) => ReadUInt32LittleEndian(a.AsSpan(offset, 4));
    public static ushort U16(byte[] a, int offset) => ReadUInt16LittleEndian(a.AsSpan(offset, 2));
    public static void Set64(byte[] a, int offset, long n) => WriteInt64LittleEndian(a.AsSpan(offset, 8), n);
    public static void Set32(byte[] a, int offset, uint n) => WriteUInt32LittleEndian(a.AsSpan(offset, 4), n);
    public static void Set16(byte[] a, int offset, ushort n) => WriteUInt16LittleEndian(a.AsSpan(offset, 2), n);
    public static int Last() => Marshal.GetLastWin32Error();
    public static string VolumeId(string root)
    {
        var p = new StringBuilder(100);
        if (!GetVolumeNameForVolumeMountPoint(root, p, p.Capacity)) throw new Win32Exception();
        return p.ToString();
    }
}
sealed class Journal : IDisposable
{
    public const uint QueryCode = 0x900f4, ReadCode = 0x903ab;
    public record State(long Id, long First, long Next, long Lowest, long Capacity, ushort Min, ushort Max);
    public H Handle;
    public int OpenError;
    public Journal(string root, uint rights = 0x20)
    {
        Handle = W.OpenDir(root, rights); OpenError = Handle.IsInvalid ? W.Last() : 0;
    }
    public void Dispose() => Handle.Dispose();
    public int Query(out State? st)
    {
        st = null; if (OpenError != 0) return OpenError;
        byte[] b = new byte[128];
        if (!W.DeviceIoControl(Handle, QueryCode, null, 0, b, b.Length, out int n, 0)) return W.Last();
        if (n < 56) throw new InvalidDataException();
        st = new(W.I64(b, 0), W.I64(b, 8), W.I64(b, 16), W.I64(b, 24), W.I64(b, 40), n >= 60 ? W.U16(b, 56) : (ushort)2, n >= 60 ? W.U16(b, 58) : (ushort)2);
        return 0;
    }
    public int Read(long id, long start, byte[] output, out int size, ushort max = 3)
    {
        byte[] input = new byte[48];
        W.Set64(input, 0, start);
        W.Set32(input, 8, 0xffffffff);
        W.Set64(input, 32, id);
        W.Set16(input, 40, 2); W.Set16(input, 42, max);
        if (!W.DeviceIoControl(Handle, ReadCode, input, input.Length, output, output.Length, out size, 0)) return W.Last();
        if (size < 8) throw new InvalidDataException();
        return 0;
    }
}
