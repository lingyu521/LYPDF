using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.UI.Dispatching;
using PdfViewer.Services.App;
using Windows.Graphics;

namespace PdfViewer.WinUI;

internal readonly record struct WeTypeAnnotationLayout(int FontHeight, int Inset, int Alignment, bool Wrap = false);

// The EDIT, its popup and its OLE/keyboard message pump belong to the same desktop STA.
// The WinUI thread exchanges immutable committed values and never sends synchronous window messages.
internal sealed class WeTypeStaEdit
{
    private const uint CloseMessage = 0x8001;
    private const uint BoundsMessage = 0x8002;
    private const uint BackdropMessage = 0x8003;
    private const uint WmTimer = 0x0113;
    private const uint WmQuit = 0x0012;
    private const uint WmCtlColorEdit = 0x0133;
    private const uint WmCommand = 0x0111;
    private const uint EnChange = 0x0300;
    private const uint EnHScroll = 0x0601;
    private const uint EnVScroll = 0x0602;
    private const uint WmKeyUp = 0x0101;
    private const uint WmImeStart = 0x010D;
    private const uint WmImeEnd = 0x010E;
    private const uint WmImeComposition = 0x010F;
    private const uint WmLeftButtonUp = 0x0202;
    private const uint WmSetFont = 0x0030;
    private const uint EmSetSelection = 0x00B1;
    private const uint EmLineScroll = 0x00B6;
    private const uint EmScrollCaret = 0x00B7;
    private const uint WsPopup = 0x80000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsExToolWindow = 0x80;
    private const uint WsExLayered = 0x00080000;
    private const uint LwaAlpha = 2;
    private const uint RedrawChildrenNow = 0x0001 | 0x0004 | 0x0080 | 0x0100; // INVALIDATE, ERASE, ALLCHILDREN, UPDATENOW
    private const uint NoActivateOrReorder = 0x0014;
    private const uint AllQueueInput = 0x04ff;
    private const uint InputAvailable = 0x0004;
    private readonly object _gate = new();
    private readonly nint _owner;
    private readonly DispatcherQueue _ui;
    private readonly NativeImeEditResult _initial;
    private readonly Action<NativeImeEditResult> _closed;
    private readonly Action<NativeImeEditResult>? _changed;
    private readonly Action<bool>? _ready;
    private Action<int, bool>? _searchKey;
    private readonly bool _multiline, _keepOnEscape;
    private readonly bool _pageBacked;
    private readonly WeTypeInputProfile.Selection _inputProfile;
    private readonly string? _fontFamily;
    private readonly int _fontHeight;
    private readonly int _dialogTextLimit;
    private readonly uint? _textColor, _background;
    private RectInt32 _bounds;
    private WeTypeAnnotationLayout? _annotationLayout;
    private WeTypePageBackdrop? _pageBackdrop;
    private uint _threadId;
    private int _closeRequest; // 1 = keep committed text, 2 = discard
    private bool _everOwnedInput, _snapshotSealed;
    private NativeImeEditResult _snapshot;
    private nint _publishedPopup, _publishedEdit;
    private nint _activationPopup;
    private volatile bool _activeWeType, _composing, _backdropPresented;

    // Worker-thread state.
    private nint _popup, _container, _edit, _brush, _font;
    private nint _pageBrush;
    private RectInt32 _appliedBounds;
    private int _appliedFontHeight;
    private int _editAlignment;
    private bool _announcedReady;
    private NativeImeEditResult? _final;
    private NativeImeEditResult? _cancelCheckpoint;
    private NativeImeEdit? _native;
    private Subclass? _colors, _composition;

    private WeTypeStaEdit(nint owner, RectInt32 bounds, string text, int start, int length,
        Action<NativeImeEditResult> closed, Action<NativeImeEditResult>? changed, bool multiline,
        bool keepOnEscape, string? fontFamily, int fontHeight, uint? textColor, uint? background,
        Action<bool>? ready, DispatcherQueue ui, WeTypeAnnotationLayout? annotationLayout, WeTypeInputProfile.Selection inputProfile, int dialogTextLimit)
    {
        _owner = owner; _bounds = bounds; _closed = closed; _changed = changed; _ui = ui; _ready = ready;
        _multiline = multiline; _keepOnEscape = keepOnEscape;
        _fontFamily = fontFamily; _fontHeight = fontHeight; _textColor = textColor; _background = background;
        _annotationLayout = annotationLayout;
        _pageBacked = annotationLayout.HasValue;
        _inputProfile = inputProfile;
        _dialogTextLimit = dialogTextLimit;
        start = Math.Clamp(start, 0, text.Length);
        _initial = _snapshot = new(text, start, Math.Clamp(length, 0, text.Length - start), NativeImeCloseReason.Blur);
    }

    internal static WeTypeStaEdit? TryOpen(nint owner, RectInt32 bounds, string text, int selectionStart, int selectionLength,
        Action<NativeImeEditResult> closed, Action<NativeImeEditResult>? changed = null,
        bool multiline = false, bool keepTextOnEscape = false, string? fontFamily = null, int fontPixelHeight = 0,
        uint? textColorRef = null, uint? backgroundColorRef = null, Action<bool>? ready = null,
        WeTypeAnnotationLayout? annotationLayout = null, int dialogTextLimit = 0, Action<int, bool>? searchKey = null)
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        if (ui == null || owner == 0 || bounds.Width < 8 || bounds.Height < 8 || GetForegroundWindow() != owner ||
            GetWindowThreadProcessId(owner, out _) != GetCurrentThreadId() || !WeTypeInputProfile.TryGetActive(out var profile)) return null;
        var session = new WeTypeStaEdit(owner, bounds, text, selectionStart, selectionLength, closed, changed,
            multiline, keepTextOnEscape, fontFamily, fontPixelHeight, textColorRef, backgroundColorRef, ready, ui, annotationLayout, profile, dialogTextLimit);
        session._searchKey = searchKey;
        var worker = new Thread(session.Run) { IsBackground = true, Name = "LYPDF desktop text input" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return session;
    }

    internal nint WindowHwnd => Volatile.Read(ref _publishedPopup);
    internal nint EditorHwnd => Volatile.Read(ref _publishedEdit);
    internal bool ActiveWeType => _activeWeType;
    internal bool Composing => _composing;
    internal bool BackdropPresented => _backdropPresented;
    internal NativeImeEditResult ReadSnapshot() { lock (_gate) return _snapshot; }
    // The WinUI save/finish path may continue immediately after this call. Any queued
    // worker updates are excluded from this sealed copy. Null leaves the XAML draft intact.
    internal NativeImeEditResult? CloseAndReadCommitted()
    {
        lock (_gate)
        {
            _snapshotSealed = true;
            RequestCloseLocked(false);
            return _everOwnedInput && _closeRequest != 2 ? _snapshot : null;
        }
    }

    internal void FlushAndClose() => RequestClose(false);
    internal void Discard() => RequestClose(true);

    private void RequestClose(bool discard)
    {
        lock (_gate) RequestCloseLocked(discard);
    }

    private void RequestCloseLocked(bool discard)
    {
        _closeRequest = Math.Max(_closeRequest, discard ? 2 : 1);
        if (_threadId != 0) PostThreadMessageW(_threadId, CloseMessage, 0, 0);
    }

    internal void UpdateBounds(RectInt32 bounds, WeTypeAnnotationLayout? annotationLayout = null)
    {
        if (bounds.Width < 8 || bounds.Height < 8) return;
        lock (_gate)
        {
            _bounds = bounds;
            _annotationLayout = annotationLayout;
            if (_threadId != 0 && _closeRequest == 0) PostThreadMessageW(_threadId, BoundsMessage, 0, 0);
        }
    }

    internal void UpdateBackdrop(WeTypePageBackdrop backdrop)
    {
        lock (_gate)
        {
            if (_closeRequest != 0) return;
            _pageBackdrop = backdrop;
            if (_threadId != 0) PostThreadMessageW(_threadId, BackdropMessage, 0, 0);
        }
    }

    private void Run()
    {
        bool ole = false;
        nuint timer = 0;
        string startup = "initialize STA";
        int? profileActivation = null;
        try
        {
            ole = OleInitialize(0) >= 0;
            if (!ole) return;
            PeekMessageW(out _, 0, 0, 0, 0); // Publish the thread only after its message queue exists.
            RectInt32 area;
            WeTypeAnnotationLayout? layout;
            lock (_gate)
            {
                _threadId = GetCurrentThreadId();
                if (_closeRequest != 0) return;
                area = _bounds;
                layout = _annotationLayout;
            }
            startup = "validate source window";
            if (GetForegroundWindow() != _owner || !IsWindowVisible(_owner) || IsIconic(_owner)) return;
            startup = "create and activate edit window";
            _popup = CreateWindowExW(WsExToolWindow | (_pageBacked ? WsExLayered : 0), "STATIC", NativeImeEdit.PopupTitle, WsPopup | WsClipChildren,
                area.X, area.Y, area.Width, area.Height, 0, 0, 0, 0);
            if (_popup == 0 || GetForegroundWindow() != _owner) return;
            _appliedBounds = area;
            // Keep the HWND activatable for TSF while its default GDI background is still unprepared.
            if (_pageBacked && !SetLayeredWindowAttributes(_popup, 0, 0, LwaAlpha)) return;
            if (!ActivatePopup()) return;
            startup = "focus EDIT";
            _native = NativeImeEdit.TryShow(_popup, area, _initial.Text, _initial.SelectionStart, _initial.SelectionLength,
                NativeClosed, _multiline, _keepOnEscape, SaveChange, useChildWindow: true, alignment: layout?.Alignment ?? 0, wrap: layout?.Wrap == true);
            _editAlignment = layout?.Alignment ?? 0;
            _container = FindWindowExW(_popup, 0, "STATIC", null);
            _edit = _container == 0 ? 0 : FindWindowExW(_container, 0, "EDIT", null);
            if (_native == null || _edit == 0 || GetFocus() != _edit) return;
            startup = "initialize WeType profile";
            if (GetForegroundWindow() == _popup)
                profileActivation = WeTypeInputProfile.CarryToCurrentThread(_inputProfile);
            // Input ownership begins at focused WeType EDIT, before formatting and
            // diagnostic HWND publication. WinUI may commit the draft in this interval.
            if (GetForegroundWindow() == _popup && WeTypeInputProfile.IsActive())
            {
                lock (_gate)
                {
                    if (_closeRequest != 0) return;
                    _everOwnedInput = true;
                }
                CaptureConfirmedValue();
            }
            if (_dialogTextLimit > 0) SendMessageW(_edit, 0x00C5, _dialogTextLimit, 0); // EM_SETLIMITTEXT
            ApplyFontAndInsets(area, layout);
            if (layout.HasValue)
            {
                // The WinUI click supplied this exact selection. Apply it after setting the
                // native font and formatting rectangle so the caret uses the final coordinates.
                SendMessageW(_edit, EmSetSelection, _initial.SelectionStart, _initial.SelectionStart + _initial.SelectionLength);
                SendMessageW(_edit, EmScrollCaret, 0, 0);
            }
            startup = "initialize the editor message loop";
            if (_textColor != null || _background != null)
                _brush = CreateSolidBrush(_background ?? GetSysColor(5));
            _colors = ContainerProc;
            if (!SetWindowSubclass(_container, _colors, 2, 0)) return;
            _composition = TrackComposition;
            if (!SetWindowSubclass(_edit, _composition, 2, 0)) return;
            timer = SetTimer(0, 0, 125, 0);
            if (timer == 0) return;
            if (GetFocus() == _edit && GetForegroundWindow() == _popup && WeTypeInputProfile.IsActive())
            {
                _activeWeType = true;
                CaptureConfirmedValue();
                PublishReady();
            }
            startup = "verify active WeType in the edit window";
            long deadline = Environment.TickCount64 + 1500;
            while (_final == null && GetMessageW(out var m, 0, 0, 0) > 0)
            {
                if (m.Window == 0 && m.Id == CloseMessage) break;
                if (m.Window == 0 && m.Id == BoundsMessage) { MoveEditor(); continue; }
                if (m.Window == 0 && m.Id == BackdropMessage) { RefreshPageBrush(); continue; }
                if (m.Window == 0 && m.Id == WmTimer && m.WParam == timer)
                {
                    if (!IsWindowVisible(_owner) || IsIconic(_owner)) break;
                    if (GetForegroundWindow() != _popup || GetFocus() != _edit)
                    {
                        if (_activeWeType && (_composing || _native.HasUncommittedComposition()) && IsWeTypeCandidateForeground())
                            continue;
                        break;
                    }
                    _activeWeType = WeTypeInputProfile.IsActive();
                    if (!_activeWeType && (_announcedReady || Environment.TickCount64 >= deadline)) break;
                    if (_pageBacked && !_backdropPresented && Environment.TickCount64 >= deadline)
                    {
                        Logger.Warn("[ANNOT-IME] page background did not become ready");
                        break;
                    }
                    if (_activeWeType && !_announcedReady) PublishReady();
                    continue;
                }
                // Search owns only these commands, never the keystroke that chose
                // or cancelled a candidate. Consume before TranslateMessage (no WM_CHAR).
                if (_searchKey is { } command && m.Window == _edit && m.Id == 0x0100 &&
                    !_composing && !_native.IsComposing())
                {
                    int key = (int)m.WParam;
                    bool ctrl = GetKeyState(0x11) < 0;
                    if (key == 'F' && ctrl)
                    {
                        SendMessageW(_edit, EmSetSelection, 0, -1);
                        continue;
                    }
                    if (key is 13 or 27 or 33 or 34 or 38 or 40 or 116)
                    {
                        CaptureConfirmedValue();
                        _ui.TryEnqueue(() => command(key, ctrl));
                        continue;
                    }
                }
                // Route Tab back to the dialog only when the input method has finished selecting a word.
                if ((_dialogTextLimit > 0 || _searchKey != null) && m.Window == _edit && m.Id == 0x0100 && m.WParam == 9 &&
                    !_composing && !(_searchKey != null ? _native.IsComposing() : _native.HasUncommittedComposition()))
                {
                    _native.FlushAndClose();
                    if (_final is { } last)
                        _final = last with { Reason = GetKeyState(0x10) < 0 ? NativeImeCloseReason.PreviousField : NativeImeCloseReason.NextField };
                    break;
                }
                TranslateMessage(in m);
                DispatchMessageW(in m);
            }
        }
        catch (Exception ex) { Logger.Exception("Desktop text input worker", ex); }
        finally
        {
            Volatile.Write(ref _activationPopup, 0);
            if (!_announcedReady && Volatile.Read(ref _closeRequest) == 0)
                Logger.Info($"[WETYPE] desktop editor setup stopped at {startup}; profile activation HRESULT={profileActivation:X8}");
            if (timer != 0) KillTimer(0, timer);
            if (_edit != 0 && _composition != null) RemoveWindowSubclass(_edit, _composition, 2);
            if (_container != 0 && _colors != null) RemoveWindowSubclass(_container, _colors, 2);
            // Cancelling composition can deliver more notifications synchronously. Only
            // the last confirmed value may be used when this close began during preedit.
            if (_final == null && _native?.HasUncommittedComposition() == true) _cancelCheckpoint = ReadSnapshot();
            _native?.FlushAndClose();
            if (_popup != 0) DestroyWindow(_popup);
            if (_font != 0) DeleteObject(_font);
            if (_brush != 0) DeleteObject(_brush);
            if (_pageBrush != 0) DeleteObject(_pageBrush);
            if (ole) OleUninitialize();
            Volatile.Write(ref _publishedEdit, 0);
            Volatile.Write(ref _publishedPopup, 0);
            _activeWeType = _composing = false;
            NativeImeEditResult value;
            lock (_gate)
            {
                _threadId = 0;
                value = !_everOwnedInput || _closeRequest == 2 ? _initial with { Reason = NativeImeCloseReason.Discard } : _final ?? _snapshot;
                if (!_snapshotSealed) _snapshot = value;
            }
            _ui.TryEnqueue(() => { if (!_announcedReady) _ready?.Invoke(false); _closed(value); });
        }
    }

    private bool ActivatePopup()
    {
        nint popup = _popup;
        ShowWindow(popup, 4); // SW_SHOWNOACTIVATE. The foreground owner performs the handoff.
        Volatile.Write(ref _activationPopup, popup);
        if (!_ui.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            if (Volatile.Read(ref _activationPopup) == popup && Volatile.Read(ref _closeRequest) == 0 && GetForegroundWindow() == _owner)
                SetForegroundWindow(popup);
        })) return false;

        long deadline = Environment.TickCount64 + 400;
        while (Environment.TickCount64 < deadline && Volatile.Read(ref _closeRequest) == 0)
        {
            nint foreground = GetForegroundWindow();
            if (foreground == popup) return true;
            if (foreground != 0 && foreground != _owner) return false;
            // A request from another GUI thread may complete after this STA dispatches its messages.
            MsgWaitForMultipleObjectsEx(0, 0, 16, AllQueueInput, InputAvailable);
            while (PeekMessageW(out var message, 0, 0, 0, 1))
            {
                if ((message.Id == CloseMessage && message.Window == 0) || message.Id == WmQuit) return false;
                TranslateMessage(in message);
                DispatchMessageW(in message);
            }
        }
        return GetForegroundWindow() == popup && Volatile.Read(ref _closeRequest) == 0;
    }

    private void PublishReady()
    {
        lock (_gate)
        {
            if (_closeRequest != 0) return;
            _everOwnedInput = true;
        }
        _announcedReady = true;
        Volatile.Write(ref _publishedPopup, _popup);
        Volatile.Write(ref _publishedEdit, _edit);
        _ui.TryEnqueue(() => _ready?.Invoke(true));
    }

    private void SaveChange(NativeImeEditResult value)
    {
        lock (_gate)
        {
            if (_snapshotSealed || _closeRequest == 2 || _cancelCheckpoint != null || _snapshot.Equals(value)) return;
            _snapshot = value;
        }
        if (_announcedReady && _changed != null) _ui.TryEnqueue(() => _changed(value));
    }

    private void NativeClosed(NativeImeEditResult result)
    {
        if (_cancelCheckpoint is { } committed) result = committed with { Reason = result.Reason };
        lock (_gate)
        {
            _final = _snapshotSealed ? _snapshot with { Reason = result.Reason } : result;
            if (!_snapshotSealed) _snapshot = result;
        }
        PostQuitMessage(0);
    }

    private static bool IsWeTypeCandidateForeground()
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0 || GetWindowThreadProcessId(foreground, out uint pid) == 0) return false;
        var cls = new StringBuilder(128);
        if (GetClassNameW(foreground, cls, cls.Capacity) == 0 || cls.ToString() != "WeType.NativeCandidate.Direct2D.v2") return false;
        try
        {
            using var renderer = Process.GetProcessById((int)pid);
            return string.Equals(renderer.ProcessName, "wetype_renderer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private void MoveEditor()
    {
        RectInt32 area;
        WeTypeAnnotationLayout? layout;
        lock (_gate) { area = _bounds; layout = _annotationLayout; }
        SetWindowPos(_popup, 0, area.X, area.Y, area.Width, area.Height, NoActivateOrReorder);
        SetWindowPos(_container, 0, 0, 0, area.Width, area.Height, NoActivateOrReorder);
        SetWindowPos(_edit, 0, 0, 0, area.Width, area.Height, NoActivateOrReorder);
        _appliedBounds = area;
        ApplyFontAndInsets(area, layout);
        RefreshPageBrush();
    }

    private void RefreshPageBrush()
    {
        if (!_pageBacked)
        {
            InvalidateRect(_edit, 0, true);
            return;
        }
        WeTypePageBackdrop? backdrop;
        lock (_gate) backdrop = _pageBackdrop;
        nint next = backdrop?.CreateBrush(_appliedBounds, _background ?? GetSysColor(5)) ?? 0;
        if (next == 0) return; // Keep an existing page brush through a missed capture.
        if (_pageBrush != 0) DeleteObject(_pageBrush);
        _pageBrush = next;
        if (_backdropPresented)
        {
            InvalidateRect(_edit, 0, true);
            return;
        }
        // Paint the native edit and its host before exposing the first frame.
        if (Volatile.Read(ref _closeRequest) != 0 || !RedrawWindow(_popup, 0, 0, RedrawChildrenNow))
            return;
        GdiFlush();
        if (SetLayeredWindowAttributes(_popup, 0, byte.MaxValue, LwaAlpha))
            _backdropPresented = true;
    }

    private void ApplyFontAndInsets(RectInt32 area, WeTypeAnnotationLayout? layout)
    {
        int height = layout?.FontHeight ?? _fontHeight;
        if (height <= 0 && _fontFamily != null)
            height = (int)Math.Round(10 * GetDpiForWindow(_popup) / 72d);
        if (height > 0 && height != _appliedFontHeight)
        {
            nint font = CreateFontW(-Math.Clamp(height, 1, 4096), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, _fontFamily ?? "Segoe UI");
            if (font != 0)
            {
                SendMessageW(_edit, WmSetFont, font, 1);
                if (_font != 0) DeleteObject(_font);
                _font = font;
                _appliedFontHeight = height;
            }
        }
        if (layout is not { } annotation) return;
        if (annotation.Alignment != _editAlignment)
        {
            const int styleIndex = -16;
            int style = GetWindowLongW(_edit, styleIndex);
            SetWindowLongW(_edit, styleIndex, (style & ~3) | annotation.Alignment);
            _editAlignment = annotation.Alignment;
        }
        // WM_SETFONT and WM_SIZE can reset the native EDIT's font-dependent margins.
        // Place its text at the same inset as the PDF annotation, in physical pixels.
        int inset = Math.Min(annotation.Inset, Math.Min(area.Width, area.Height) / 2 - 1);
        var format = new FormatRectangle { Left = inset, Top = inset, Right = area.Width - inset, Bottom = area.Height };
        SendMessageW(_edit, 0x00D3, 3, 0); // EM_SETMARGINS, EC_LEFTMARGIN | EC_RIGHTMARGIN
        SetEditFormatRect(_edit, 0x00B3, 0, ref format); // EM_SETRECT takes left/top/right/bottom
    }

    private nint ContainerProc(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data)
    {
        if (msg == WmCtlColorEdit && lp == _edit && (_brush != 0 || _pageBrush != 0))
        {
            SetTextColor(wp, _textColor ?? GetSysColor(8));
            SetBkColor(wp, _background ?? GetSysColor(5));
            if (_pageBrush != 0)
            {
                SetBkMode(wp, 1); // TRANSPARENT: draw glyphs over the page rather than filling character cells.
                return _pageBrush;
            }
            return _brush;
        }
        nint result = DefSubclassProc(hwnd, msg, wp, lp);
        if (msg == WmCommand && lp == _edit)
        {
            uint notification = (uint)(((nuint)wp >> 16) & 0xFFFF);
            if (notification is EnChange or EnHScroll or EnVScroll) InvalidatePageText();
            if (notification == EnChange && !_composing) CaptureConfirmedValue();
        }
        return result;
    }

    private void InvalidatePageText()
    {
        // EDIT's incremental redraw assumes opaque glyph cells. With a page brush,
        // restore the cached paper under old glyphs, including lines moved by wrapping.
        // Queue a client repaint on this STA without recapturing the PDF or resetting the caret.
        if (_pageBrush != 0) InvalidateRect(_edit, 0, true);
    }

    private void CaptureConfirmedValue()
    {
        if (_native?.ReadCommittedValue() is { } value) SaveChange(value);
    }

    private nint TrackComposition(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data)
    {
        if (msg == WmImeStart) _composing = true;
        nint result = DefSubclassProc(hwnd, msg, wp, lp);
        if (msg == WmImeEnd) _composing = false;
        // Programmatic scrolling can move existing pixels without a scroll notification.
        if (msg is WmImeComposition or WmImeEnd or EmLineScroll or EmScrollCaret) InvalidatePageText();
        // Moving the caret or selecting text does not raise EN_CHANGE.
        if (!_composing && (msg == WmImeEnd || (_multiline && msg is WmKeyUp or WmLeftButtonUp)))
            CaptureConfirmedValue();
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint Subclass(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data);
    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder cls, int capacity);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int width, int height, nint owner, nint menu, nint instance, nint param);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string cls, string? name);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(nint window, nint rectangle, nint region, uint flags);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PeekMessageW(out Message msg, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint wakeMask, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetMessageW(out Message msg, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(in Message msg);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint DispatchMessageW(in Message msg);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint interval, nint proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint SendMessageW(nint window, uint msg, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)]
    private struct FormatRectangle { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)] private static extern nint SetEditFormatRect(nint window, uint msg, nint wParam, ref FormatRectangle rect);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, Subclass proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, Subclass proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint CreateFontW(int height, int width, int escapement, int angle, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(nint dc, uint color);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rect, bool erase);
}
