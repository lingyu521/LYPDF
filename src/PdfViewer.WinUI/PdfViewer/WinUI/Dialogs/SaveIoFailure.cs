// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.ComponentModel;
using System.IO;

namespace PdfViewer.WinUI.Dialogs;

internal enum SaveIoFailure
{
	Unknown,
	AccessDenied,
	InUse,
	NoSpace,
	Unavailable,
	Interrupted
}

internal static class SaveIoErrors
{
	// Keep a missing file distinct from an offline folder. File.Exists returns false for both.
	internal static int Code(Exception error)
	{
		for (Exception? current = error; current != null; current = current.InnerException)
		{
			if (current is Win32Exception native)
				return native.NativeErrorCode;
			if ((uint)current.HResult >> 16 == 0x8007)
				return current.HResult & 0xffff;
		}
		return 0;
	}

	internal static SaveIoFailure Classify(Exception error) => Code(error) switch
	{
		5 or 19 => SaveIoFailure.AccessDenied,
		32 or 33 => SaveIoFailure.InUse,
		39 or 112 or 1295 => SaveIoFailure.NoSpace,
		3 or 15 or 21 or 53 or 67 or 1201 or 1203 or 1222 or 2250 => SaveIoFailure.Unavailable,
		54 or 55 or 58 or 59 or 64 or 121 or 995 or 1117 or 1167 or 1231 or 1232 or 1236
			or 10050 or 10051 or 10052 or 10053 or 10054 or 10060 or 10065 => SaveIoFailure.Interrupted,
		_ => SaveIoFailure.Unknown
	};

	internal static bool MayHaveLostAcknowledgement(Exception error) =>
		Classify(error) is SaveIoFailure.Unavailable or SaveIoFailure.Interrupted;
}
