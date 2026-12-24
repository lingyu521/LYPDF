using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class WeTypeLiveInterop
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 2;
    private const ushort Control = 0x11;
    private const int CloakedAttribute = 14;
    private const string CandidateClass = "WeType.NativeCandidate.Direct2D.v2";

    public sealed class FocusSnapshot
    {
        public long Window { get; set; }
        public uint ProcessId { get; set; }
        public uint ThreadId { get; set; }
        public long OwnerWindow { get; set; }
        public long FocusedWindow { get; set; }
        public uint FocusedProcessId { get; set; }
        public uint FocusedThreadId { get; set; }
        public long FocusedRoot { get; set; }
        public string FocusedClass { get; set; }
        public uint LanguageId { get; set; }
        public bool EditorOwnsCaret { get; set; }
        public bool CaretBlinking { get; set; }
        public int CaretHeight { get; set; }
    }

    public sealed class CandidateSnapshot
    {
        public long Window { get; set; }
        public uint ProcessId { get; set; }
        public bool Visible { get; set; }
        public bool Cloaked { get; set; }
        public bool OnMonitor { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public static FocusSnapshot GetFocusSnapshot()
    {
        IntPtr foreground = GetForegroundWindow();
        uint processId;
        uint thread = GetWindowThreadProcessId(foreground, out processId);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        IntPtr focus = thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
        uint focusedProcessId;
        uint focusedThread = GetWindowThreadProcessId(focus, out focusedProcessId);
        uint layoutThread = focusedThread == 0 ? thread : focusedThread;
        return new FocusSnapshot
        {
            Window = foreground.ToInt64(),
            ProcessId = processId,
            ThreadId = thread,
            OwnerWindow = GetWindow(foreground, 4).ToInt64(),
            FocusedWindow = focus.ToInt64(),
            FocusedProcessId = focusedProcessId,
            FocusedThreadId = focusedThread,
            FocusedRoot = GetAncestor(focus, 2).ToInt64(),
            FocusedClass = WindowClass(focus),
            EditorOwnsCaret = focus != IntPtr.Zero && info.Caret == focus,
            CaretBlinking = (info.Flags & 1) != 0,
            CaretHeight = info.CaretBounds.Bottom - info.CaretBounds.Top,
            LanguageId = layoutThread == 0 ? 0 : (uint)(GetKeyboardLayout(layoutThread).ToInt64() & 0xFFFF)
        };
    }

    public static bool IsDetachedStaTestEditor(FocusSnapshot focus, uint pid, long readerWindow,
        uint readerThreadId, uint editorThreadId, long popup, long editor)
    {
        uint readerPid;
        uint actualReaderThread = GetWindowThreadProcessId(new IntPtr(readerWindow), out readerPid);
        return readerPid == pid && readerThreadId != 0 && actualReaderThread == readerThreadId &&
            editorThreadId != 0 && readerThreadId != editorThreadId && readerWindow != popup &&
            popup != 0 && editor != 0 && popup != editor && focus.Window == popup && focus.OwnerWindow == 0 &&
            focus.FocusedWindow == editor && focus.FocusedRoot == popup &&
            focus.ProcessId == pid && focus.FocusedProcessId == pid &&
            focus.ThreadId == editorThreadId && focus.FocusedThreadId == editorThreadId &&
            String.Equals(focus.FocusedClass, "Edit", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryForeground(long window, uint expectedProcessId)
    {
        var handle = new IntPtr(window);
        uint processId;
        return handle != IntPtr.Zero && GetWindowThreadProcessId(handle, out processId) != 0 &&
            processId == expectedProcessId && SetForegroundWindow(handle);
    }

    public static bool SpaceDownInEditor(uint pid, long top, long editor)
    {
        var focus = GetFocusSnapshot();
        return focus.ProcessId == pid && focus.FocusedProcessId == pid &&
            focus.Window == top && focus.FocusedWindow == editor && editor != 0 &&
            (GetAsyncKeyState(0x20) & 0x8000) != 0;
    }

    public static string ReadFocusedFixtureEdit(uint pid, long popup, long expectedEdit)
    {
        var focus = GetFocusSnapshot();
        if (focus.ProcessId != pid || focus.FocusedProcessId != pid || focus.Window != popup ||
            focus.FocusedRoot != popup || focus.FocusedWindow != expectedEdit ||
            !String.Equals(focus.FocusedClass, "Edit", StringComparison.OrdinalIgnoreCase)) return null;
        var value = new StringBuilder(32);
        UIntPtr copied;
        return ReadFixtureText(new IntPtr(expectedEdit), 0x000D, new UIntPtr((uint)value.Capacity),
            value, 0x0002, 75, out copied) == IntPtr.Zero ? null : value.ToString();
    }

    public static CandidateSnapshot[] GetCandidates(uint rendererPid)
    {
        var candidates = new List<CandidateSnapshot>();
        IntPtr oldDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            EnumWindows((handle, _) =>
            {
                uint processId;
                GetWindowThreadProcessId(handle, out processId);
                if (processId != rendererPid || WindowClass(handle) != CandidateClass)
                    return true;

                Rect bounds;
                if (GetWindowRect(handle, out bounds))
                {
                    int cloaked;
                    bool knownDwmState = DwmGetWindowAttribute(handle, CloakedAttribute, out cloaked, sizeof(int)) == 0;
                    candidates.Add(new CandidateSnapshot
                    {
                        Window = handle.ToInt64(),
                        ProcessId = processId,
                        Visible = IsWindowVisible(handle),
                        Cloaked = !knownDwmState || cloaked != 0,
                        OnMonitor = MonitorFromRect(ref bounds, 0) != IntPtr.Zero,
                        Left = bounds.Left,
                        Top = bounds.Top,
                        Width = bounds.Right - bounds.Left,
                        Height = bounds.Bottom - bounds.Top
                    });
                }
                return true;
            }, IntPtr.Zero);
        }
        finally
        {
            if (oldDpi != IntPtr.Zero)
                SetThreadDpiAwarenessContext(oldDpi);
        }
        return candidates.ToArray();
    }

    public static void SendKey(uint expectedProcessId, long expectedWindow, long expectedEditor, ushort key, bool withControl, bool requireNativeEdit)
    {
        var focus = GetFocusSnapshot();
        if (focus.ProcessId != expectedProcessId || focus.FocusedProcessId != expectedProcessId ||
            focus.Window != expectedWindow || focus.FocusedWindow != expectedEditor || focus.FocusedWindow == 0 ||
            (requireNativeEdit && !string.Equals(focus.FocusedClass, "Edit", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The dedicated test editor does not own foreground keyboard focus.");

        if (focus.LanguageId != 0x0804)
            throw new InvalidOperationException("The test field currently has no Simplified Chinese keyboard layout.");

        foreach (int modifier in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
        {
            if ((GetAsyncKeyState(modifier) & 0x8000) != 0)
                throw new InvalidOperationException("An external modifier key is held. The probe did not type.");
        }

        Input[] events = withControl
            ? new[] { KeyboardEvent(Control, false), KeyboardEvent(key, false), KeyboardEvent(key, true), KeyboardEvent(Control, true) }
            : new[] { KeyboardEvent(key, false), KeyboardEvent(key, true) };
        var beforeSend = GetFocusSnapshot();
        if (beforeSend.Window != expectedWindow || beforeSend.FocusedWindow != expectedEditor)
            throw new InvalidOperationException("The foreground or focused editor switched immediately before sending a key.");
        uint inserted = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (inserted != events.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput did not send the full keystroke.");
    }

    private static Input KeyboardEvent(ushort key, bool isKeyUp)
    {
        return new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = key, Flags = isKeyUp ? KeyUp : 0 } }
        };
    }

    private static string WindowClass(IntPtr handle)
    {
        var name = new StringBuilder(128);
        return handle != IntPtr.Zero && GetClassNameW(handle, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretBounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public UIntPtr ExtraInfo;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr ReadFixtureText(IntPtr window, uint msg, UIntPtr count, StringBuilder text, uint flags, uint timeout, out UIntPtr copied);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect bounds, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, [In] Input[] events, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
