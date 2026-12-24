#if DEBUG
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

public static class PdfUnsignedEditCopy
{
	public static bool RequiresPermissionPassword(PdfDocument source) => !CanModifyPageContent(source.DocPtr);

	// The caller holds PdfiumGate. The original is never passed to the native mutation.
	public static byte[] Create(byte[] original, string permissionPassword, CancellationToken token)
	{
		const string passwordError = "PDF 权限密码缺失或不正确。";
		token.ThrowIfCancellationRequested();
		if (permissionPassword.Contains('\0'))
			throw new UnauthorizedAccessException(passwordError);

		nint password = permissionPassword.Length == 0 ? 0 : Marshal.StringToCoTaskMemUTF8(permissionPassword);
		var pinned = GCHandle.Alloc(original, GCHandleType.Pinned);
		try
		{
			var working = FPDF_LoadMemDocument(pinned.AddrOfPinnedObject(), (uint)original.Length, password);
			if (working == 0)
			{
				if (FPDF_GetLastError() == 4)
					throw new UnauthorizedAccessException(passwordError);
				throw new IOException("无法读取已签名原件。");
			}
			try
			{
				if (!CanModifyPageContent(working))
					throw new UnauthorizedAccessException(passwordError);

				int pages = FPDF_GetPageCount(working);
				int security = FPDF_GetSecurityHandlerRevision(working);
				uint permissions = FPDF_GetDocUserPermissions(working);
				if (pages <= 0 || PdfSignatureProtection.CountSignedSignatures(working) == 0 ||
					FPDFDoc_RemoveSignaturesFromEditCopy(working) == 0)
					throw new IOException("无法安全移除这份 PDF 的证书签名及签章外观。");

				token.ThrowIfCancellationRequested();
				using var buffer = new MemoryStream();
				if (!PdfiumSave.SaveTo(working, buffer).ok)
					throw new IOException("无法写入未签名副本。");

				token.ThrowIfCancellationRequested();
				var bytes = buffer.ToArray();
				// The original could be opened normally in LYPDF. Verify that
				// the copy can still be reopened in the same way.
				using var reopened = new PdfDocument(bytes);
				if (reopened.SignatureCount != 0 || reopened.PageCount != pages ||
					FPDF_GetSecurityHandlerRevision(reopened.DocPtr) != security ||
					FPDF_GetDocUserPermissions(reopened.DocPtr) != permissions)
					throw new IOException("副本的签名、页数或 PDF 权限校验失败。");
				return bytes;
			}
			finally
			{
				FPDF_CloseDocument(working);
			}
		}
		finally
		{
			pinned.Free();
			if (password != 0)
				Marshal.ZeroFreeCoTaskMemUTF8(password);
		}
	}
}
#endif
