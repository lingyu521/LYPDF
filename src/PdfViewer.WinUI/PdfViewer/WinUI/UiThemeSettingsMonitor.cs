using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PdfViewer.WinUI;

internal sealed class UiThemeSettingsMonitor : IDisposable
{
	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

	private const nuint SubclassId = 1280922696u;

	private readonly SubclassProc _procedure;

	private readonly Action _changed;

	private nint _window;

	internal UiThemeSettingsMonitor(nint window, Action changed)
	{
		_procedure = WindowProc;
		_changed = changed;
		if (window == IntPtr.Zero || !SetWindowSubclass(window, _procedure, 1280922696u, 0u))
		{
			throw new Win32Exception("Unable to monitor this window's theme settings.");
		}
		_window = window;
	}

	private nint WindowProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
	{
		if ((message == 21 || message == 26 || message == 794))
		{
			_changed();
		}
		if (message == 130)
		{
			Dispose();
		}
		return DefSubclassProc(window, message, wParam, lParam);
	}

	public void Dispose()
	{
		nint window = _window;
		_window = IntPtr.Zero;
		if (window != IntPtr.Zero)
		{
			RemoveWindowSubclass(window, _procedure, 1280922696u);
		}
	}

	[DllImport("comctl32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetWindowSubclass(nint hwnd, SubclassProc procedure, nuint id, nuint data);

	[DllImport("comctl32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc procedure, nuint id);

	[DllImport("comctl32.dll")]
	private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
}
