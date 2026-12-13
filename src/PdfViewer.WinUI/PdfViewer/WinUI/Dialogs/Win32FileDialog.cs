using System;
using System.IO;
using System.Runtime.InteropServices;
using PdfViewer.Localization;

namespace PdfViewer.WinUI.Dialogs;

internal static class Win32FileDialog
{
	private const uint NoChangeDirectory = 0x8;
	private const uint ForceFileSystem = 0x40;
	private const uint PathMustExist = 0x800;
	private const uint NoTestFileCreate = 0x10000;
	private const int Cancelled = unchecked((int)0x800704C7);
	private static readonly Guid OpenDialogClass = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
	private static readonly Guid SaveDialogClass = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct COMDLG_FILTERSPEC
	{
		[MarshalAs(UnmanagedType.LPWStr)]
		public string pszName;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string pszSpec;
	}

	[ComImport]
	[Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellItem
	{
		void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);

		void GetParent(out IShellItem ppsi);

		void GetDisplayName(uint sigdnName, out nint ppszName);

		void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

		void Compare(IShellItem psi, uint hint, out int piOrder);
	}

	[ComImport]
	[Guid("42F85136-DB7E-439C-85F1-E4075D135FC8")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IFileDialog
	{
		[PreserveSig]
		int Show(nint hwndOwner);

		void SetFileTypes(uint cFileTypes, nint rgFilterSpec);

		void SetFileTypeIndex(uint iFileType);

		void GetFileTypeIndex(out uint piFileType);

		void Advise(nint pfde, out uint pdwCookie);

		void Unadvise(uint dwCookie);

		void SetOptions(uint fos);

		void GetOptions(out uint pfos);

		void SetDefaultFolder(IShellItem psi);

		void SetFolder(IShellItem psi);

		void GetFolder(out IShellItem ppsi);

		void GetCurrentSelection(out IShellItem ppsi);

		void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);

		void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);

		void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);

		void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);

		void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);

		void GetResult(out IShellItem ppsi);

		void AddPlace(IShellItem psi, int fdap);

		void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);

		void Close(int hr);

		void SetClientGuid(ref Guid guid);

		void ClearClientData();

		void SetFilter(nint pFilter);

	}

	public static string? OpenFile(nint ownerHwnd, string? initialDir, string filterName, string filterSpec, string title, bool pickFolder = false)
	{
		IFileDialog fileOpenDialog = null;
		IShellItem item = null;
		IShellItem ppsi = null;
		nint num = IntPtr.Zero;
		try
		{
			fileOpenDialog = CreateDialog(OpenDialogClass);
			fileOpenDialog.SetOptions((uint)(0x1848 | (pickFolder ? 32 : 0)));
			fileOpenDialog.SetTitle(title);
			fileOpenDialog.SetOkButtonLabel(UiText.L("选择"));
			COMDLG_FILTERSPEC structure = new COMDLG_FILTERSPEC
			{
				pszName = filterName,
				pszSpec = filterSpec
			};
			num = Marshal.AllocCoTaskMem(Marshal.SizeOf<COMDLG_FILTERSPEC>());
			Marshal.StructureToPtr(structure, num, fDeleteOld: false);
			if (!pickFolder)
			{
				fileOpenDialog.SetFileTypes(1u, num);
			}
			if (TryCreateShellItem(initialDir, out item) && item != null)
			{
				fileOpenDialog.SetFolder(item);
			}
			if (fileOpenDialog.Show(ownerHwnd) < 0)
			{
				return null;
			}
			fileOpenDialog.GetResult(out ppsi);
			if (ppsi == null)
			{
				return null;
			}
			return GetFileSystemPath(ppsi);
		}
		catch
		{
			return null;
		}
		finally
		{
			if (num != IntPtr.Zero)
			{
				Marshal.FreeCoTaskMem(num);
			}
			if (ppsi != null)
			{
				Marshal.ReleaseComObject(ppsi);
			}
			if (item != null)
			{
				Marshal.ReleaseComObject(item);
			}
			if (fileOpenDialog != null)
			{
				Marshal.ReleaseComObject(fileOpenDialog);
			}
		}
	}

	public static string? SelectNewPdfPath(nint ownerHwnd, string? initialDir, string suggestedName, string title) =>
		SelectNewPath(ownerHwnd, initialDir, suggestedName, title, (UiText.L("PDF 文件"), ".pdf"));

	public static string? SelectNewPath(nint ownerHwnd, string? initialDir, string suggestedName, string title,
		params (string Name, string Extension)[] types)
	{
		if (types.Length == 0) throw new ArgumentException(nameof(types));
		IFileDialog? dialog = null;
		IShellItem? folder = null;
		IShellItem? result = null;
		nint filter = IntPtr.Zero;
		int initialized = 0;
		int size = Marshal.SizeOf<COMDLG_FILTERSPEC>();
		try
		{
			dialog = CreateDialog(SaveDialogClass);
			// The Shell only selects a path. The output transaction creates the file.
			dialog.SetOptions(NoChangeDirectory | ForceFileSystem | PathMustExist | NoTestFileCreate);
			dialog.SetTitle(title);
			dialog.SetOkButtonLabel(UiText.L("保存"));
			filter = Marshal.AllocCoTaskMem(checked(size * types.Length));
			foreach (var type in types)
			{
				var spec = new COMDLG_FILTERSPEC { pszName = type.Name, pszSpec = "*" + type.Extension };
				Marshal.StructureToPtr(spec, filter + initialized * size, false);
				initialized++;
			}
			dialog.SetFileTypes((uint)types.Length, filter);
			dialog.SetDefaultExtension(types[0].Extension.TrimStart('.'));
			dialog.SetFileName(suggestedName);
			if (TryCreateShellItem(initialDir, out folder) && folder != null) dialog.SetFolder(folder);
			int status = dialog.Show(ownerHwnd);
			if (status == Cancelled) return null;
			Marshal.ThrowExceptionForHR(status);
			dialog.GetResult(out result);
			return result == null ? null : GetFileSystemPath(result);
		}
		finally
		{
			if (result != null) Marshal.ReleaseComObject(result);
			if (folder != null) Marshal.ReleaseComObject(folder);
			if (dialog != null) Marshal.ReleaseComObject(dialog);
			for (int i = 0; i < initialized; i++)
				Marshal.DestroyStructure<COMDLG_FILTERSPEC>(filter + i * size);
			if (filter != IntPtr.Zero) Marshal.FreeCoTaskMem(filter);
		}
	}

	private static IFileDialog CreateDialog(Guid classId) =>
		(IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(classId, throwOnError: true)!)!;

	private static bool TryCreateShellItem(string? path, out IShellItem? item)
	{
		item = null;
		if (string.IsNullOrWhiteSpace(path))
		{
			return false;
		}
		try
		{
			if (!Directory.Exists(path))
			{
				return false;
			}
		}
		catch
		{
			return false;
		}
		Guid riid = typeof(IShellItem).GUID;
		if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref riid, out item) < 0)
		{
			item = null;
			return false;
		}
		return true;
	}

	private static string? GetFileSystemPath(IShellItem item)
	{
		nint ppszName = IntPtr.Zero;
		try
		{
			item.GetDisplayName(2147844096u, out ppszName);
			return (ppszName == IntPtr.Zero) ? null : Marshal.PtrToStringUni(ppszName);
		}
		catch
		{
			return null;
		}
		finally
		{
			if (ppszName != IntPtr.Zero)
			{
				Marshal.FreeCoTaskMem(ppszName);
			}
		}
	}

	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string pszPath, nint pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
}
