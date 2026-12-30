// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PdfViewer;

public sealed partial class PdfDocument
{
	// A preview borrows the immutable snapshot already owned by this document.
	// PDFium sees a virtual incremental section. No write to the snapshot, no
	// additional full-size managed array or mapping. The normal save path still
	// produces a complete, independently reopenable document for history.
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int ReadTextStreamBlock(nint state, uint offset, nint buffer, uint size);

	[StructLayout(LayoutKind.Sequential)]
	private struct TextStreamAccess
	{
		internal uint Length;
		internal nint GetBlock;
		internal nint State;
	}

	[DllImport("pdfium", EntryPoint = "FPDF_LoadCustomDocument")]
	private static extern nint LoadTextStreamDocument(ref TextStreamAccess access, nint password);

	private ReadTextStreamBlock? _textStreamRead;

	internal unsafe void InstallTextRevision(byte[] suffix, bool previewOnly, Action<nint> validate)
	{
		if (!CanShareHistoryInput || _input == null || _textStreamRead != null || HasSignatures ||
			_formEnvironment != 0 || PdfiumNative.FPDF_GetFormType(_doc) != 0 || suffix.Length == 0)
			throw new IOException("LYPDF_EDIT_UNSAFE_REWRITE");

		var original = _input.Bytes;
		int length = checked(original.Length + suffix.Length);
		ReadTextStreamBlock? read = null;
		nint candidate;
		if (!previewOnly && (UsesMappedInput || length >= PdfInput.MapThreshold))
		{
			// m1 can retain slices of a mapped stream while saving. Its custom
			// reader instead materializes many native streams during a full save.
			// Build one private input at edit time, never bypass subsequent edits
			// by reconstructing a snapshot from old bytes at save time.
			using var file = PdfInput.TemporaryEdit((ulong)length);
			original.WriteTo(file);
			file.Write(suffix);
			file.Flush();
			if (file.Length != length) throw new IOException("LYPDF_EDIT_UNSAFE_REWRITE");
			// The native view owns its mapping independently of the file handle.
			candidate = PdfiumNative.FPDF_LYLoadMappedDocument(file.SafeFileHandle, length, 0);
		}
		else
		{
			read = Read;
			var access = new TextStreamAccess
			{
				Length = (uint)length, GetBlock = Marshal.GetFunctionPointerForDelegate(read)
			};
			candidate = LoadTextStreamDocument(ref access, 0);
		}
		if (candidate == 0) throw new IOException("LYPDF_EDIT_UNSAFE_REWRITE");
		try
		{
			if (PdfiumNative.FPDF_GetPageCount(candidate) != PageCount ||
				PdfiumNative.FPDF_GetFormType(candidate) != 0 ||
				PdfiumNative.FPDF_GetSecurityHandlerRevision(candidate) != -1 ||
				!PdfiumNative.CanModifyPageContent(candidate) ||
				PdfSignatureProtection.CountSignedSignatures(candidate) != 0)
				throw new IOException("LYPDF_EDIT_UNSAFE_REWRITE");
			validate(candidate);

			InvalidatePageHandle();
			PdfSignatureProtection.Register(candidate, 0);
			PdfSignatureProtection.Unregister(_doc);
			PdfiumNative.FPDF_CloseDocument(_doc);
			_textStreamRead = read;
			_doc = candidate;
			candidate = 0;
			UsesNativeMappedStreams = read == null;
		}
		finally
		{
			if (candidate != 0) PdfiumNative.FPDF_CloseDocument(candidate);
			GC.KeepAlive(read);
		}

		int Read(nint _, uint offset, nint buffer, uint size)
		{
			// Never allow a managed exception to escape this native callback.
			if (buffer == 0 || size == 0 || (ulong)offset + size > (ulong)length) return 0;
			try
			{
				var target = new Span<byte>((void*)buffer, (int)size);
				int fromInput = Math.Clamp(original.Length - (int)offset, 0, target.Length);
				if (fromInput > 0) original.Span.Slice((int)offset, fromInput).CopyTo(target);
				if (fromInput < target.Length)
					suffix.AsSpan((int)offset + fromInput - original.Length, target.Length - fromInput).CopyTo(target[fromInput..]);
				return 1;
			}
			catch { return 0; }
		}
	}
}
