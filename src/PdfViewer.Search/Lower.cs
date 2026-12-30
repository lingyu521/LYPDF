// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
namespace PdfViewer.Search;

// Only restrict a duplicate token for the duration of a synchronous worker.
static class Lower
{
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool SetTokenInformation(SafeAccessTokenHandle token, int info, IntPtr block, int len);
    static void SetMedium(SafeAccessTokenHandle token)
    {
        var sid = new SecurityIdentifier("S-1-16-8192");
        byte[] bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        using var block = new Allocation(16 + bytes.Length);
        Marshal.Copy(bytes, 0, block.P + 16, bytes.Length);
        Marshal.WriteIntPtr(block.P, block.P + 16);
        Marshal.WriteInt64(block.P, 8, 32);
        if (!SetTokenInformation(token, 25, block.P, 16 + bytes.Length)) throw new Win32Exception();
    }
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CreateRestrictedToken(SafeAccessTokenHandle source, uint flags, int count, IntPtr disable, int del, IntPtr delete, int limit, IntPtr restrict, out SafeAccessTokenHandle reduced);
    public static void UserWork(Action work)
    {
        var before = W.Check();
        if (before.Standard) { work(); return; }
        // An asInvoker launch on a UAC-off machine can inherit a high token. Never use it for indexing.
        using var me = WindowsIdentity.GetCurrent();
        var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        byte[] bytes = new byte[admin.BinaryLength]; admin.GetBinaryForm(bytes, 0);
        using var block = new Allocation(16 + bytes.Length);
        Marshal.Copy(bytes, 0, block.P + 16, bytes.Length);
        Marshal.WriteIntPtr(block.P, block.P + 16); Marshal.WriteInt64(block.P, 8, 0);
        if (!CreateRestrictedToken(me.AccessToken, 0x05, before.Admin ? 1 : 0, block.P, 0, 0, 0, 0, out var token))
            throw new Win32Exception();
        using (token)
        {
            if (before.Integrity > 8192) SetMedium(token);
            WindowsIdentity.RunImpersonated(token, () =>
            {
                if (!W.Check().Standard) throw new UnauthorizedAccessException();
                work();
            });
        }
    }
    sealed class Allocation(int n) : IDisposable
    {
        public readonly IntPtr P = Marshal.AllocHGlobal(n);
        public void Dispose() => Marshal.FreeHGlobal(P);
    }
}
