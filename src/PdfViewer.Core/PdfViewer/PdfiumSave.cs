using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PdfViewer;

public static class PdfiumSave
{
	private sealed class Unbind : IDisposable
	{
		private readonly Stream? _prev;

		private readonly Exception? _previousError;

		private int _done;

		public Unbind(Stream? prev, Exception? previousError)
		{
			_prev = prev;
			_previousError = previousError;
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _done, 1) == 0)
			{
				t_stream = _prev;
				t_writeError = _previousError;
			}
		}
	}

	[ThreadStatic]
	private static Stream? t_stream;

	[ThreadStatic]
	private static Exception? t_writeError;

	private static readonly PdfiumNative.FPDFWriteBlock s_writeBlock = WriteBlockImpl;

	private static unsafe int WriteBlockImpl(nint fileWrite, nint data, uint size)
	{
		Stream stream = t_stream;
		if (stream == null)
		{
			return 0;
		}
		if (t_writeError != null)
		{
			return 0;
		}
		try
		{
			// PDFium owns the block only until this synchronous callback returns.
			// Never store the address or forward it to an asynchronous writer.
			if (data == IntPtr.Zero && size != 0)
				throw new IOException("PDFium returned an invalid output block.");
			stream.Write(new ReadOnlySpan<byte>((void*)data, checked((int)size)));
			return 1;
		}
		catch (Exception ex)
		{
			t_writeError = ex;
			return 0;
		}
	}

	public static (bool ok, long bytes) SaveTo(nint docPtr, Stream fs)
	{
		if (docPtr == IntPtr.Zero)
		{
			return (ok: false, bytes: 0L);
		}
		PdfSignatureProtection.RequireUnsignedForRewrite(docPtr);
		Stream stream = t_stream;
		Exception ex = t_writeError;
		t_stream = fs;
		t_writeError = null;
		try
		{
			PdfiumNative.FPDF_FILEWRITE structure = new PdfiumNative.FPDF_FILEWRITE
			{
				version = 1,
				pfnWriteBlock = Marshal.GetFunctionPointerForDelegate(s_writeBlock)
			};
			nint num = Marshal.AllocHGlobal(Marshal.SizeOf<PdfiumNative.FPDF_FILEWRITE>());
			try
			{
				Marshal.StructureToPtr(structure, num, fDeleteOld: false);
				PdfiumNative.FPDF_GetMetaText(docPtr, "Title", IntPtr.Zero, 0u);
				if (PdfiumNative.FPDF_SaveAsCopy(docPtr, num, 2u) == 0 || t_writeError != null)
				{
					return (ok: false, bytes: 0L);
				}
				try
				{
					fs.Flush();
					return (ok: true, bytes: fs.Length);
				}
				catch (IOException)
				{
					return (ok: false, bytes: 0L);
				}
				catch (UnauthorizedAccessException)
				{
					return (ok: false, bytes: 0L);
				}
			}
			finally
			{
				Marshal.FreeHGlobal(num);
			}
		}
		finally
		{
			t_stream = stream;
			t_writeError = ex;
		}
	}

	public static IDisposable BindForTest(Stream fs)
	{
		Stream? prev = t_stream;
		Exception previousError = t_writeError;
		t_writeError = null;
		t_stream = fs;
		return new Unbind(prev, previousError);
	}

	public static int WriteCurrentForTest(byte[] data)
	{
		GCHandle gCHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
		try
		{
			return WriteBlockImpl(IntPtr.Zero, gCHandle.AddrOfPinnedObject(), (uint)data.Length);
		}
		finally
		{
			gCHandle.Free();
		}
	}

	public static Stream? CurrentStreamForTest()
	{
		return t_stream;
	}
}
