using System;
using System.Runtime.InteropServices;
using System.Text;
using PdfViewer.Services.App;
using Windows.Graphics;

namespace PdfViewer.WinUI;

internal enum NativeImeCloseReason { Blur, Submit, Escape, Discard, NextField, PreviousField }

internal readonly record struct NativeImeEditResult(string Text, int SelectionStart, int SelectionLength, NativeImeCloseReason Reason);

// A standard HWND EDIT gives Windows a desktop text target for input methods that cannot use the XAML editor.
internal sealed class NativeImeEdit
{
	internal const string PopupTitle = "LYPDF native text input";
	private const uint WmActivate = 0x0006;
	private const uint WmKillFocus = 0x0008;
	private const uint WmClose = 0x0010;
	private const uint WmSetFont = 0x0030;
	private const uint WmNcDestroy = 0x0082;
	private const uint WmKeyDown = 0x0100;
	private const uint WmChar = 0x0102;
	private const uint WmImeStartComposition = 0x010D;
	private const uint WmImeEndComposition = 0x010E;
	private const uint WmCommand = 0x0111;
	private const uint WmCheckActivation = 0x8001;
	private const uint WmClearComposition = 0x8002;
	private const uint WmReportTextChange = 0x8003;
	private const uint EnChange = 0x0300;
	private const uint EmGetSel = 0x00B0;
	private const uint EmSetSel = 0x00B1;
	private const uint EmSetLimitText = 0x00C5;
	private const int VkReturn = 0x0D;
	private const int VkEscape = 0x1B;
	private const int VkControl = 0x11;
	private const uint WsExToolWindow = 0x00000080;
	private const uint WsPopup = 0x80000000;
	private const uint WsChild = 0x40000000;
	private const uint WsVisible = 0x10000000;
	private const uint WsClipChildren = 0x02000000;
	private const uint WsBorder = 0x00800000;
	private const uint EsAutoHScroll = 0x0080;
	private const uint EsAutoVScroll = 0x0040;
	private const uint EsMultiline = 0x0004;
	private const uint EsWantReturn = 0x1000;
	private const uint IaceDefault = 0x0010;
	private static readonly SubclassProc PopupProcedure = PopupProc;
	private static readonly SubclassProc EditProcedure = EditProc;

	private readonly string _originalText;
	private readonly int _originalStart;
	private readonly int _originalLength;
	private readonly bool _multiline;
	private readonly bool _keepTextOnEscape;
	private readonly bool _useChildWindow;
	private readonly Action<NativeImeEditResult>? _changed;
	private Action<NativeImeEditResult>? _closed;
	private GCHandle _handle;
	private nint _popup;
	private nint _owner;
	private nint _edit;
	private nint _font;
	private bool _armed;
	private bool _closing;
	private bool _composing;
	private bool _compositionJustEnded;
	private uint _compositionGeneration;

	private NativeImeEdit(string text, int selectionStart, int selectionLength, bool multiline,
		bool keepTextOnEscape, bool useChildWindow, Action<NativeImeEditResult> closed, Action<NativeImeEditResult>? changed)
	{
		_originalText = text;
		_originalStart = Math.Clamp(selectionStart, 0, text.Length);
		_originalLength = Math.Clamp(selectionLength, 0, text.Length - _originalStart);
		_multiline = multiline;
		_keepTextOnEscape = keepTextOnEscape;
		_useChildWindow = useChildWindow;
		_closed = closed;
		_changed = changed;
	}

	// Bounds are physical screen pixels.
	internal static NativeImeEdit? TryShow(nint owner, RectInt32 bounds, string text, int selectionStart, int selectionLength,
		Action<NativeImeEditResult> closed, bool multiline = false, bool keepTextOnEscape = false,
		Action<NativeImeEditResult>? changed = null, bool useChildWindow = false, int alignment = 0, bool wrap = false)
	{
		if (owner == 0 || bounds.Width < 8 || bounds.Height < 8 || GetWindowThreadProcessId(owner, out _) != GetCurrentThreadId())
			return null;

		var editor = new NativeImeEdit(text, selectionStart, selectionLength, multiline, keepTextOnEscape, useChildWindow, closed, changed);
		try
		{
			if (!editor.Open(owner, bounds, alignment, wrap))
			{
				editor.Close(NativeImeCloseReason.Discard);
				return null;
			}
			return editor;
		}
		catch (Exception ex)
		{
			editor.Close(NativeImeCloseReason.Discard);
			Logger.Exception("Open native IME edit", ex);
			return null;
		}
	}

	internal void FlushAndClose() => Close(NativeImeCloseReason.Blur);

	private bool Open(nint owner, RectInt32 bounds, int alignment, bool wrap)
	{
		_owner = owner;
		Point origin = new() { X = bounds.X, Y = bounds.Y };
		if (_useChildWindow && !ScreenToClient(owner, ref origin))
			return false;
		_popup = CreateWindowExW(_useChildWindow ? 0 : WsExToolWindow, "STATIC", PopupTitle,
			(_useChildWindow ? WsChild : WsPopup | WsBorder) | WsClipChildren,
			origin.X, origin.Y, bounds.Width, bounds.Height, owner, 0, 0, 0);
		if (_popup == 0 || !GetClientRect(_popup, out Rect area))
			return false;

		_handle = GCHandle.Alloc(this);
		nuint reference = (nuint)GCHandle.ToIntPtr(_handle);
		if (!SetWindowSubclass(_popup, PopupProcedure, 1, reference))
			return false;

		uint editorStyle = WsChild | WsVisible | (_multiline && wrap ? 0u : EsAutoHScroll) |
			(_multiline ? EsMultiline | EsAutoVScroll | EsWantReturn : 0u);
		if (_multiline)
			editorStyle |= (uint)Math.Clamp(alignment, 0, 2); // ES_LEFT, ES_CENTER, ES_RIGHT
		_edit = CreateWindowExW(0, "EDIT", "", editorStyle, 0, 0, area.Right, area.Bottom, _popup, 0, 0, 0);
		if (_edit == 0 || !SetWindowSubclass(_edit, EditProcedure, 1, reference))
			return false;
		// This EDIT is independent of WinUI's text services context.
		ImmAssociateContextEx(_edit, 0, IaceDefault);

		_font = CreateFontW(-(int)Math.Round(Math.Max(GetDpiForWindow(owner), 96u) * 10d / 72),
			0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
		if (_font != 0)
			SendMessageW(_edit, WmSetFont, _font, 1);
		SendMessageW(_edit, EmSetLimitText, 0x7FFFFFFE, 0);
		if (!SetWindowTextW(_edit, _originalText))
			return false;
		SendMessageW(_edit, EmSetSel, _originalStart, _originalStart + _originalLength);
		if (_useChildWindow)
			SetWindowPos(_popup, 0, 0, 0, 0, 0, 0x0053); // Show at the top of the parent without activating a second window.
		else
			ShowWindow(_popup, 5);
		SetFocus(_edit);
		_armed = _edit != 0 && GetFocus() == _edit;
		return _armed;
	}

	private bool OwnsFocus() => GetFocus() == _edit && GetForegroundWindow() == (_useChildWindow ? _owner : _popup);

	private static NativeImeEdit FromReference(nuint reference) => (NativeImeEdit)GCHandle.FromIntPtr((nint)reference).Target!;

	private static nint PopupProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint reference)
	{
		var editor = FromReference(reference);
		switch (message)
		{
			case WmActivate when ((long)wParam & 0xFFFF) == 0:
				PostMessageW(window, WmCheckActivation, 0, 0);
				break;
			case WmCheckActivation:
				if (editor._armed && !editor.OwnsFocus() && !editor.IsComposing())
					editor.Close(NativeImeCloseReason.Blur);
				return 0;
			case WmClearComposition:
				if (editor._compositionGeneration == (uint)wParam)
				{
					editor._compositionJustEnded = false;
					editor.ReportTextChange();
					if (!editor.OwnsFocus())
						PostMessageW(window, WmCheckActivation, 0, 0);
				}
				return 0;
			case WmCommand when lParam == editor._edit && (((nuint)wParam >> 16) & 0xFFFF) == EnChange:
				if (editor._armed && editor._changed != null)
					PostMessageW(window, WmReportTextChange, 0, 0);
				break;
			case WmReportTextChange:
				editor.ReportTextChange();
				return 0;
			case WmClose:
				editor.Close(NativeImeCloseReason.Discard);
				return 0;
			case WmNcDestroy:
				RemoveWindowSubclass(window, PopupProcedure, id);
				nint result = DefSubclassProc(window, message, wParam, lParam);
				editor.Cleanup();
				editor.NotifyClosed(new NativeImeEditResult(editor._originalText, editor._originalStart, editor._originalLength, NativeImeCloseReason.Discard));
				return result;
		}
		return DefSubclassProc(window, message, wParam, lParam);
	}

	private static nint EditProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint reference)
	{
		var editor = FromReference(reference);
		switch (message)
		{
			case WmKillFocus when editor._useChildWindow:
				PostMessageW(editor._popup, WmCheckActivation, 0, 0);
				break;
			case WmImeStartComposition:
				editor._composing = true;
				editor._compositionJustEnded = false;
				editor._compositionGeneration++;
				break;
			case WmImeEndComposition:
				editor._composing = false;
				editor._compositionJustEnded = PostMessageW(editor._popup, WmClearComposition,
					(nint)(++editor._compositionGeneration), 0);
				break;
			case WmKeyDown when wParam == 'A' && GetKeyState(VkControl) < 0 && GetKeyState(0x10) >= 0 &&
				GetKeyState(0x12) >= 0 && GetKeyState(0x5B) >= 0 && GetKeyState(0x5C) >= 0 && !editor.IsComposing():
				SendMessageW(window, EmSetSel, 0, -1);
				editor.ReportTextChange();
				return 0;
			case WmChar when wParam == 1 && !editor.IsComposing(): // Translated Ctrl+A
				return 0;
			case WmKeyDown when (wParam == VkEscape || wParam == VkReturn) && !editor.IsComposing():
				if (wParam == VkReturn && editor._multiline && GetKeyState(VkControl) >= 0)
					break;
				editor.Close(wParam == VkReturn ? NativeImeCloseReason.Submit : NativeImeCloseReason.Escape);
				return 0;
			case WmNcDestroy:
				RemoveWindowSubclass(window, EditProcedure, id);
				break;
		}
		return DefSubclassProc(window, message, wParam, lParam);
	}

	// The short post-composition key guard keeps Enter/Escape from closing the editor
	// on candidate selection. The confirmed text itself is already readable after
	// the standard EDIT finishes processing WM_IME_ENDCOMPOSITION.
	internal bool IsComposing() => _compositionJustEnded || HasUncommittedComposition();

	internal bool HasUncommittedComposition()
	{
		if (_composing)
			return true;
		if (_edit == 0)
			return false;
		nint context = ImmGetContext(_edit);
		if (context == 0)
			return false;
		try { return ImmGetCompositionStringW(context, 0x0008, 0, 0) > 0; } // GCS_COMPSTR
		finally { ImmReleaseContext(_edit, context); }
	}

	// Called on the editor's own thread from a control notification, never across HWND threads.
	internal NativeImeEditResult? ReadCommittedValue() =>
		_armed && !_closing && !HasUncommittedComposition() ? ReadValue(NativeImeCloseReason.Blur) : null;

	private void Close(NativeImeCloseReason reason)
	{
		if (_closing)
			return;
		_closing = true;
		NativeImeEditResult result = new(_originalText, _originalStart, _originalLength, reason);
		if (_edit != 0 && reason != NativeImeCloseReason.Discard && (reason != NativeImeCloseReason.Escape || _keepTextOnEscape))
		{
			if (IsComposing())
				CancelUncommittedComposition();
			result = ReadValue(reason);
		}
		var closed = _closed;
		_closed = null; // Cleanup can receive WM_NCDESTROY synchronously.
		if (_popup != 0 && !DestroyWindow(_popup))
		{
			// If Windows refuses to destroy the window, prevent either subclass from using freed GCHandle state.
			if (_edit != 0)
				RemoveWindowSubclass(_edit, EditProcedure, 1);
			RemoveWindowSubclass(_popup, PopupProcedure, 1);
			ShowWindow(_popup, 0);
		}
		Cleanup();
		_closed = closed;
		NotifyClosed(result);
	}

	private NativeImeEditResult ReadValue(NativeImeCloseReason reason)
	{
		var buffer = new StringBuilder(GetWindowTextLengthW(_edit) + 1);
		GetWindowTextW(_edit, buffer, buffer.Capacity);
		string text = buffer.ToString();
		GetSelection(_edit, EmGetSel, out uint selectionStart, out uint selectionEnd);
		int start = (int)Math.Min(selectionStart, (uint)text.Length);
		int end = (int)Math.Min(selectionEnd, (uint)text.Length);
		return new NativeImeEditResult(text, start, Math.Max(0, end - start), reason);
	}

	private void ReportTextChange()
	{
		if (!_armed || _closing || _changed == null || IsComposing())
			return;
		try { _changed(ReadValue(NativeImeCloseReason.Blur)); }
		catch (Exception ex) { Logger.Exception("Synchronize native IME edit", ex); }
	}

	private void CancelUncommittedComposition()
	{
		nint context = ImmGetContext(_edit);
		if (context == 0)
			return;
		try { ImmNotifyIME(context, 0x0015, 0x0004, 0); } // NI_COMPOSITIONSTR, CPS_CANCEL
		finally { ImmReleaseContext(_edit, context); }
	}

	private void NotifyClosed(NativeImeEditResult result)
	{
		var closed = _closed;
		_closed = null;
		if (!_armed || closed == null)
			return;
		_armed = false;
		try { closed(result); }
		catch (Exception ex) { Logger.Exception("Complete native IME edit", ex); }
	}

	private void Cleanup()
	{
		_popup = _edit = 0;
		if (_font != 0)
		{
			DeleteObject(_font);
			_font = 0;
		}
		if (_handle.IsAllocated)
			_handle.Free();
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Rect { public int Left; public int Top; public int Right; public int Bottom; }
	[StructLayout(LayoutKind.Sequential)]
	private struct Point { public int X; public int Y; }
	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

	[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
	private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
		int x, int y, int width, int height, nint owner, nint menu, nint instance, nint parameter);
	[DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
	[DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref Point point);
	[DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
	[DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
	[DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
	[DllImport("user32.dll")] private static extern nint SetFocus(nint window);
	[DllImport("user32.dll")] private static extern nint GetFocus();
	[DllImport("user32.dll")] private static extern nint GetForegroundWindow();
	[DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
	[DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
	[DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
	[DllImport("user32.dll")] private static extern short GetKeyState(int key);
	[DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
	[DllImport("user32.dll", ExactSpelling = true)] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
	[DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)] private static extern nint GetSelection(nint window, uint message, out uint start, out uint end);
	[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
	[DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowTextLengthW(nint window);
	[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int capacity);
	[DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc procedure, nuint id, nuint data);
	[DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc procedure, nuint id);
	[DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
	[DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
	private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight,
		uint italic, uint underline, uint strikeout, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
	[DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
	[DllImport("imm32.dll")] private static extern nint ImmGetContext(nint window);
	[DllImport("imm32.dll")] private static extern bool ImmAssociateContextEx(nint window, nint context, uint flags);
	[DllImport("imm32.dll", ExactSpelling = true)] private static extern int ImmGetCompositionStringW(nint context, uint kind, nint buffer, uint size);
	[DllImport("imm32.dll")] private static extern bool ImmNotifyIME(nint context, uint action, uint index, uint value);
	[DllImport("imm32.dll")] private static extern bool ImmReleaseContext(nint window, nint context);
}
