using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfViewer.WinUI;

internal sealed class Win32ShellFileDrop : IDisposable
{
	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

	private const uint DropFiles = 563u;

	private const uint NonClientDestroy = 130u;

	private const nuint SubclassId = 1280921668u;

	private readonly SubclassProc _procedure;

	private readonly Action<string[]> _received;

	private nint _window;

	public bool IsAttached => _window != IntPtr.Zero;

	public Win32ShellFileDrop(nint window, Action<string[]> received)
	{
		_procedure = WindowProc;
		_received = received;
		if (window != IntPtr.Zero && SetWindowSubclass(window, _procedure, 1280921668u, 0u))
		{
			_window = window;
			DragAcceptFiles(window, accept: true);
		}
	}

	private nint WindowProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
	{
		switch (message)
		{
		case 563u:
			try
			{
				_received(ReadAndRelease(wParam));
			}
			catch (Exception ex)
			{
				Logger.Warn("Windows 文件拖入：" + ex.Message);
			}
			return IntPtr.Zero;
		case 130u:
			Dispose();
			break;
		}
		return DefSubclassProc(window, message, wParam, lParam);
	}

	internal static string[] ReadAndRelease(nint drop)
	{
		if (drop == IntPtr.Zero)
		{
			return Array.Empty<string>();
		}
		try
		{
			uint num = DragQueryFileW(drop, uint.MaxValue, null, 0u);
			if (num > 4096)
			{
				return Array.Empty<string>();
			}
			List<string> list = new List<string>();
			for (uint num2 = 0u; num2 < num; num2++)
			{
				uint num3 = DragQueryFileW(drop, num2, null, 0u);
				if (num3 != 0 && num3 <= 32767)
				{
					StringBuilder stringBuilder = new StringBuilder((int)(num3 + 1));
					if (DragQueryFileW(drop, num2, stringBuilder, (uint)stringBuilder.Capacity) == num3)
					{
						list.Add(stringBuilder.ToString());
					}
				}
			}
			return list.ToArray();
		}
		finally
		{
			DragFinish(drop);
		}
	}

	public void Dispose()
	{
		nint window = _window;
		_window = IntPtr.Zero;
		if (window != IntPtr.Zero)
		{
			DragAcceptFiles(window, accept: false);
			RemoveWindowSubclass(window, _procedure, 1280921668u);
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

	[DllImport("shell32.dll")]
	private static extern void DragAcceptFiles(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);

	[DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern uint DragQueryFileW(nint drop, uint index, StringBuilder? file, uint length);

	[DllImport("shell32.dll")]
	private static extern void DragFinish(nint drop);
}
