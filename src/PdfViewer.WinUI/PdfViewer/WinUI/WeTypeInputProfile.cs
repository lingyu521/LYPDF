using System;
using System.Runtime.InteropServices;

namespace PdfViewer.WinUI;

internal static class WeTypeInputProfile
{
    private static readonly Guid InputProcessorProfilesClass = new("33C53A50-F456-4884-B049-85FD643ECFED");
    private static readonly Guid InputProcessorProfileManager = new("71C6E74C-0F28-11D8-A82A-00065B84435C");
    private static readonly Guid KeyboardCategory = new("34745C63-B2F0-4784-8B67-5E12C8701A31");
    private static readonly Guid WeTypeClass = new("86598FB9-66A2-463E-B9C2-AEB906D477AD");
    private const uint InProcessServer = 1;
    private const uint TextServiceProfile = 1;
    private const int ActivateProfileSlot = 3;
    private const int GetActiveProfileSlot = 10;

    internal readonly record struct Selection(ushort Language, Guid ProfileId, nint KeyboardLayout);

    // Query the focused application's UI thread. This does not activate or enable a profile.
    internal static bool IsActive() => TryGetActive(out _);

    internal static unsafe bool TryGetActive(out Selection selection)
    {
        selection = default;
        nint manager = 0;
        try
        {
            int result = CoCreateInstance(in InputProcessorProfilesClass, 0, InProcessServer, in InputProcessorProfileManager, out manager);
            if (result != 0 || manager == 0)
                return false;

            nint* methods = *(nint**)manager;
            var getActiveProfile = (delegate* unmanaged[Stdcall]<nint, Guid*, InputProcessorProfile*, int>)methods[GetActiveProfileSlot];
            Guid category = KeyboardCategory;
            InputProcessorProfile profile = default;
            result = getActiveProfile(manager, &category, &profile);
            if (result != 0 || profile.ProfileType != TextServiceProfile || profile.ClassId != WeTypeClass)
                return false;
            selection = new Selection(profile.Language, profile.ProfileId, GetKeyboardLayout(0));
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (manager != 0)
                Marshal.Release(manager);
        }
    }

    // The new input thread can initially have its own default TSF profile.
    // Apply the already-selected profile on this thread only, with no registry,
    // process-wide or desktop-wide activation flags.
    internal static unsafe int CarryToCurrentThread(Selection selection)
    {
        if (TryGetActive(out var current) && current.Language == selection.Language && current.ProfileId == selection.ProfileId)
            return 0;
        if (selection.KeyboardLayout != 0 && GetKeyboardLayout(0) != selection.KeyboardLayout)
            ActivateKeyboardLayout(selection.KeyboardLayout, 0);
        nint manager = 0;
        try
        {
            int created = CoCreateInstance(in InputProcessorProfilesClass, 0, InProcessServer, in InputProcessorProfileManager, out manager);
            if (created != 0 || manager == 0)
                return created;
            nint* methods = *(nint**)manager;
            var activate = (delegate* unmanaged[Stdcall]<nint, uint, ushort, Guid*, Guid*, nint, uint, int>)methods[ActivateProfileSlot];
            Guid service = WeTypeClass;
            Guid profile = selection.ProfileId;
            return activate(manager, TextServiceProfile, selection.Language, &service, &profile, 0, 0);
        }
        catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException)
        {
            return ex.HResult;
        }
        finally
        {
            if (manager != 0)
                Marshal.Release(manager);
        }
    }

    // Matches TF_INPUTPROCESSORPROFILE in msctf.h, including native-size HKLs.
    [StructLayout(LayoutKind.Sequential)]
    private struct InputProcessorProfile
    {
        internal uint ProfileType;
        internal ushort Language;
        internal Guid ClassId;
        internal Guid ProfileId;
        internal Guid Category;
        internal nint SubstituteLayout;
        internal uint Capabilities;
        internal nint KeyboardLayout;
        internal uint Flags;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint ActivateKeyboardLayout(nint layout, uint flags);
}
