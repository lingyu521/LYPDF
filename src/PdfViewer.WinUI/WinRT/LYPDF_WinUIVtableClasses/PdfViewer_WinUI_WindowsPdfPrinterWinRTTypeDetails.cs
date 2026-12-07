using System.Runtime.InteropServices;
using ABI.System;

namespace WinRT.LYPDF_WinUIVtableClasses;

internal sealed class PdfViewer_WinUI_WindowsPdfPrinterWinRTTypeDetails : IWinRTExposedTypeDetails
{
	public ComWrappers.ComInterfaceEntry[] GetExposedInterfaces()
	{
		return new ComWrappers.ComInterfaceEntry[1]
		{
			new ComWrappers.ComInterfaceEntry
			{
				IID = IDisposableMethods.IID,
				Vtable = IDisposableMethods.AbiToProjectionVftablePtr
			}
		};
	}
}
