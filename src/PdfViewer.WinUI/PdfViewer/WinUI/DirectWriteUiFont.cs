using System;
using System.Runtime.InteropServices;

namespace PdfViewer.WinUI;

internal static class DirectWriteUiFont
{
	[UnmanagedFunctionPointer(CallingConvention.StdCall)]
	private delegate int CreateFile(nint self, [MarshalAs(UnmanagedType.LPWStr)] string path, nint modified, out nint file);

	[UnmanagedFunctionPointer(CallingConvention.StdCall)]
	private delegate int Analyze(nint self, out int supported, out int fileType, out int faceType, out uint faces);

	[UnmanagedFunctionPointer(CallingConvention.StdCall)]
	private delegate int SystemCollection(nint self, out nint collection, int update);

	[UnmanagedFunctionPointer(CallingConvention.StdCall)]
	private delegate int FindFamily(nint self, [MarshalAs(UnmanagedType.LPWStr)] string family, out uint index, out int exists);

	[DllImport("dwrite.dll", ExactSpelling = true)]
	private static extern int DWriteCreateFactory(int type, in Guid iid, out nint factory);

	private static T Method<T>(nint instance, int slot) where T : Delegate
	{
		return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
	}

	private static nint Factory()
	{
		Marshal.ThrowExceptionForHR(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out var factory));
		return factory;
	}

	internal static bool Supports(string path)
	{
		nint num = Factory();
		nint file = IntPtr.Zero;
		try
		{
			Marshal.ThrowExceptionForHR(Method<CreateFile>(num, 7)(num, path, IntPtr.Zero, out file));
			Marshal.ThrowExceptionForHR(Method<Analyze>(file, 5)(file, out var supported, out var _, out var _, out var faces));
			return supported != 0 && faces == 2u;
		}
		finally
		{
			if (file != IntPtr.Zero)
			{
				Marshal.Release(file);
			}
			Marshal.Release(num);
		}
	}

	internal static bool IsInstalled(string family)
	{
		nint num = Factory();
		nint collection = IntPtr.Zero;
		try
		{
			Marshal.ThrowExceptionForHR(Method<SystemCollection>(num, 3)(num, out collection, 0));
			Marshal.ThrowExceptionForHR(Method<FindFamily>(collection, 5)(collection, family, out var _, out var exists));
			return exists != 0;
		}
		finally
		{
			if (collection != IntPtr.Zero)
			{
				Marshal.Release(collection);
			}
			Marshal.Release(num);
		}
	}
}
