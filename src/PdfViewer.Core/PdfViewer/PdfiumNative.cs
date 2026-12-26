using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PdfViewer;

public static class PdfiumNative
{
	internal struct FPDF_FORMFILLINFO
	{
		public int version;

		public nint Release;

		public nint FFI_Invalidate;

		public nint FFI_OutputSelectedRect;

		public nint FFI_SetCursor;

		public nint FFI_SetTimer;

		public nint FFI_KillTimer;

		public nint FFI_GetLocalTime;

		public nint FFI_OnChange;

		public nint FFI_GetPage;

		public nint FFI_GetCurrentPage;

		public nint FFI_GetRotation;

		public nint FFI_ExecuteNamedAction;

		public nint FFI_SetTextFieldFocus;

		public nint FFI_DoURIAction;

		public nint FFI_DoGoToAction;

		public nint m_pJsPlatform;

		public int xfa_disabled;

		public nint FFI_DisplayCaret;

		public nint FFI_GetCurrentPageIndex;

		public nint FFI_SetCurrentPage;

		public nint FFI_GotoURL;

		public nint FFI_GetPageViewRect;

		public nint FFI_PageEvent;

		public nint FFI_PopupMenu;

		public nint FFI_OpenFile;

		public nint FFI_EmailTo;

		public nint FFI_UploadTo;

		public nint FFI_GetPlatform;

		public nint FFI_GetLanguage;

		public nint FFI_DownloadFromURL;

		public nint FFI_PostRequestURL;

		public nint FFI_PutRequestURL;

		public nint FFI_OnFocusChange;

		public nint FFI_DoURIActionWithKeyboardModifier;
	}

	public struct FS_RECTF
	{
		public float left;

		public float top;

		public float right;

		public float bottom;
	}

	public struct FS_POINTF
	{
		public float x;

		public float y;
	}

	public struct FS_QUADPOINTSF
	{
		public float x1;

		public float y1;

		public float x2;

		public float y2;

		public float x3;

		public float y3;

		public float x4;

		public float y4;
	}

	public struct FPDF_FILEWRITE
	{
		public int version;

		public nint pfnWriteBlock;
	}

	public struct GlyphPath8
	{
		public nint Path;
	}

	public struct GlyphPath16
	{
		public nint Path;

		public nint Extra;
	}

	public struct FS_MATRIX
	{
		public float a;

		public float b;

		public float c;

		public float d;

		public float e;

		public float f;
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	public delegate int FPDFWriteBlock(nint fileWrite, nint data, uint size);

	private const string Dll = "pdfium";

	private static readonly byte[] GuardToken;

	public const int FPDFBitmap_Gray = 1;

	public const int FPDFBitmap_BGR = 2;

	public const int FPDFBitmap_BGRx = 3;

	public const int FPDFBitmap_BGRA = 4;

	public const int FPDF_RENDER_ANNOT = 1;

	public const int FPDF_RENDER_LCD = 2;

	public static int RenderFlags;

	public const int FPDF_ANNOT_TEXT = 1;

	public const int FPDF_ANNOT_FREETEXT = 3;

	public const int FPDF_ANNOT_LINE = 4;

	public const int FPDF_ANNOT_SQUARE = 5;

	public const int FPDF_ANNOT_CIRCLE = 6;

	public const int FPDF_ANNOT_POLYGON = 7;

	public const int FPDF_ANNOT_POLYLINE = 8;

	public const int FPDF_ANNOT_HIGHLIGHT = 9;

	public const int FPDF_ANNOT_UNDERLINE = 10;

	public const int FPDF_ANNOT_SQUIGGLY = 11;

	public const int FPDF_ANNOT_STRIKEOUT = 12;

	public const int FPDF_ANNOT_STAMP = 13;

	public const int FPDF_ANNOT_CARET = 14;

	public const int FPDF_ANNOT_INK = 15;

	public const int FPDFANNOT_COLORTYPE_Color = 0;

	public const int FPDFANNOT_COLORTYPE_InteriorColor = 1;

	public const int FPDF_ANNOT_APPEARANCEMODE_NORMAL = 0;

	public const int FPDF_ANNOT_APPEARANCEMODE_ROLLOVER = 1;

	public const int FPDF_ANNOT_APPEARANCEMODE_DOWN = 2;

	public const int FPDF_FILLMODE_None = 0;

	public const int FPDF_FILLMODE_Alternate = 1;

	public const int FPDF_FILLMODE_Winding = 2;

	public const int FPDF_LINECAP_Butt = 0;

	public const int FPDF_LINECAP_Round = 1;

	public const int FPDF_LINECAP_ProjectingSquare = 2;

	public const int FPDF_LINEJOIN_Miter = 0;

	public const int FPDF_LINEJOIN_Round = 1;

	public const int FPDF_LINEJOIN_Bevel = 2;

	public const uint FPDF_INCREMENTAL = 1u;

	public const uint FPDF_NO_INCREMENTAL = 2u;

	public const uint FPDF_REMOVE_SECURITY = 3u;

	public const int FPDF_FONT_TRUETYPE = 2;

	public const int FPDF_FONT_TYPE1 = 1;

	public const int FPDF_PAGEOBJ_UNKNOWN = 0;

	public const int FPDF_PAGEOBJ_TEXT = 1;

	public const int FPDF_PAGEOBJ_PATH = 2;

	public const int FPDF_PAGEOBJ_IMAGE = 3;

	public const int FPDF_PAGEOBJ_SHADING = 4;

	public const int FPDF_PAGEOBJ_FORM = 5;

	public const int FPDF_SEGMENT_LINETO = 0;

	public const int FPDF_SEGMENT_BEZIERTO = 1;

	public const int FPDF_SEGMENT_MOVETO = 2;

	static PdfiumNative()
	{
		GuardToken = new byte[23]
		{
			76, 89, 80, 68, 70, 45, 69, 78, 71, 73,
			78, 69, 45, 50, 48, 50, 54, 45, 71, 85,
			65, 82, 68
		};
		RenderFlags = 2;
		NativeLibrary.SetDllImportResolver(typeof(PdfiumNative).Assembly, Resolve);
	}

	private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
	{
		if (name != "pdfium" && name != "pdfium.dll" && name != "LYpdfium")
		{
			return IntPtr.Zero;
		}
		string enginePath = Path.Combine(AppContext.BaseDirectory, "LYpdfium.dll");
		if (File.Exists(enginePath))
		{
			return NativeLibrary.Load(enginePath, assembly, path);
		}
		if (NativeLibrary.TryLoad(name, assembly, path, out var handle))
		{
			return handle;
		}
		if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "pdfium.dll"), assembly, null, out handle))
		{
			return handle;
		}
		return IntPtr.Zero;
	}

	public static string ProbeBackend()
	{
		try
		{
			string baseDirectory = AppContext.BaseDirectory;
			string text = Path.Combine(baseDirectory, "LYpdfium.dll");
			if (!File.Exists(text))
			{
				text = Path.Combine(baseDirectory, "pdfium.dll");
			}
			string text2 = Path.Combine(baseDirectory, "skia.dll");
			if (!File.Exists(text))
			{
				return "not-found";
			}
			bool flag = HasSkiaSymbols(text);
			bool flag2 = HasSkiaSymbols(text2);
			bool flag3 = ((ReadOnlySpan<byte>)File.ReadAllBytes(text).AsSpan()).IndexOf("skia.dll"u8) >= 0;
			if (flag | flag2 | flag3)
			{
				long length = new FileInfo(text).Length;
				long num = (flag2 ? new FileInfo(text2).Length : 0);
				return (num > 0) ? $"Skia|pdfium={length}+skia={num} bytes" : $"Skia|{length} bytes";
			}
			return $"AGG|{new FileInfo(text).Length} bytes";
		}
		catch (Exception ex)
		{
			return "probe-error|" + ex.GetType().Name;
		}
		static bool HasSkiaSymbols(string path)
		{
			if (!File.Exists(path))
			{
				return false;
			}
			byte[] array = File.ReadAllBytes(path);
			if (((ReadOnlySpan<byte>)array.AsSpan()).IndexOf("SkRasterPipeline"u8) < 0 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOf("SkCanvas"u8) < 0 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOf("CFX_SkiaDeviceDriver"u8) < 0)
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).IndexOf("GrDirectContext"u8) >= 0;
			}
			return true;
		}
	}

	[DllImport("pdfium", EntryPoint = "FPDF_InitLibrary")]
	private static extern void FPDF_InitLibrary_Native();

	[DllImport("pdfium", EntryPoint = "LYpdfium_GetVersion")]
	private static extern nint LYpdfium_GetVersion_Native();

	[DllImport("pdfium", EntryPoint = "LYpdfium_GetUpstreamRevision")]
	private static extern nint LYpdfium_GetUpstreamRevision_Native();

	public static string EngineIdentity()
	{
		try
		{
			return "LYpdfium " + (Marshal.PtrToStringAnsi(LYpdfium_GetVersion_Native()) ?? "unknown");
		}
		catch (EntryPointNotFoundException)
		{
			return "LYPDF legacy PDFium";
		}
	}

	public static string? EngineUpstreamRevision()
	{
		try
		{
			return Marshal.PtrToStringAnsi(LYpdfium_GetUpstreamRevision_Native());
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	[DllImport("pdfium")]
	public static extern void FPDF_RenderPage(nint dc, nint page, int x, int y, int width, int height, int rotation, int flags);

	[DllImport("pdfium")]
	public static extern void FPDF_DestroyLibrary();

	[DllImport("pdfium")]
	private static extern int LYPDF_GuardInit([In] byte[] token, int tokenLen);

	public static void FPDF_InitLibrary()
	{
		FPDF_InitLibrary_Native();
		try
		{
			LYPDF_GuardInit(GuardToken, GuardToken.Length);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	[DllImport("pdfium")]
	public static extern uint FPDF_GetLastError();

	[DllImport("pdfium")]
	public static extern nint FPDF_LoadDocument([MarshalAs(UnmanagedType.LPStr)] string path, [MarshalAs(UnmanagedType.LPStr)] string? password);

	[DllImport("pdfium")]
	internal static extern ulong FPDF_LYEstimatePageBytes(nint page);

	[DllImport("pdfium")]
	internal static extern nint FPDF_LYLoadMappedDocument(Microsoft.Win32.SafeHandles.SafeFileHandle file,
		int size, nint password);

	[DllImport("pdfium")]
	public static extern nint FPDF_LoadMemDocument(nint data, uint size, nint password);

	[DllImport("pdfium")]
	public static extern void FPDF_CloseDocument(nint doc);

	[DllImport("pdfium")]
	public static extern int FPDF_GetPageCount(nint doc);

	[DllImport("pdfium")]
	public static extern int FPDF_GetSecurityHandlerRevision(nint doc);

	[DllImport("pdfium")]
	public static extern uint FPDF_GetDocPermissions(nint document);

	[DllImport("pdfium")]
	public static extern uint FPDF_GetDocUserPermissions(nint document);

	internal static bool CanModifyPageContent(nint document) => (FPDF_GetDocPermissions(document) & (1u << 3)) != 0;

#if DEBUG
	[DllImport("pdfium")]
	public static extern int FPDFDoc_RemoveSignaturesFromEditCopy(nint document);
#endif

	[DllImport("pdfium")]
	public static extern int FPDF_GetSignatureCount(nint document);

	[DllImport("pdfium")]
	public static extern nint FPDF_GetSignatureObject(nint document, int index);

	[DllImport("pdfium")]
	internal static extern int FPDF_GetLypdfSignatureObjects(nint document, [Out] nint[] objects, int capacity);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetContents(nint signature, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetByteRange(nint signature, [Out] int[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetSubFilter(nint signature, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetReason(nint signature, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetTime(nint signature, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern uint FPDFSignatureObj_GetDocMDPPermission(nint signature);

	[DllImport("pdfium")]
	public static extern int FPDF_GetFormType(nint document);

	[DllImport("pdfium")]
	public static extern nint FPDFDOC_InitFormFillEnvironment(nint document, nint formInfo);

	[DllImport("pdfium")]
	public static extern void FPDFDOC_ExitFormFillEnvironment(nint formHandle);

	[DllImport("pdfium")]
	public static extern void FORM_OnAfterLoadPage(nint page, nint formHandle);

	[DllImport("pdfium")]
	public static extern void FORM_OnBeforeClosePage(nint page, nint formHandle);

	[DllImport("pdfium")]
	public static extern void FPDF_FFLDraw(nint formHandle, nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

	[DllImport("pdfium")]
	public static extern int FPDF_GetPageSizeByIndex(nint doc, int index, out double width, out double height);

	[DllImport("pdfium")]
	public static extern int FPDFPage_GetRotation(nint page);

	[DllImport("pdfium")]
	public static extern void FPDFPage_SetRotation(nint page, int rotate);

	[DllImport("pdfium")]
	public static extern int FPDF_ImportPages(nint dest_doc, nint src_doc, [MarshalAs(UnmanagedType.LPStr)] string pageRange, int index);

	[DllImport("pdfium")]
	public static extern int FPDF_MovePages(nint document, int[] pageIndices, uint pageIndicesLength, int destinationPageIndex);

	[DllImport("pdfium")]
	public static extern void FPDFPage_SetMediaBox(nint page, float left, float bottom, float right, float top);

	[DllImport("pdfium")]
	public static extern void FPDFPage_SetCropBox(nint page, float left, float bottom, float right, float top);

	[DllImport("pdfium")]
	public static extern int FPDFPage_TransFormWithClip(nint page, ref FS_MATRIX matrix, ref FS_RECTF clip);

	[DllImport("pdfium")]
	public static extern int FPDFPage_RemoveObject(nint page, nint pageObject);

	[DllImport("pdfium")]
	public static extern int FPDFXObject_SetTransparencyGroup(nint xobject);

	[DllImport("pdfium")]
	public static extern int FPDFXObject_ApplyInkTint(nint xobject, uint red, uint green, uint blue);

	[DllImport("pdfium")]
	public static extern bool FPDFPage_GetMediaBox(nint page, out float left, out float bottom, out float right, out float top);

	[DllImport("pdfium")]
	public static extern bool FPDFPage_GetCropBox(nint page, out float left, out float bottom, out float right, out float top);

	[DllImport("pdfium")]
	public static extern bool FPDF_GetPageBoundingBox(nint page, out FS_RECTF rect);

	[DllImport("pdfium")]
	public static extern nint FPDF_LoadPage(nint doc, int index);

	[DllImport("pdfium")]
	public static extern nint FPDF_LoadPageMetadata(nint doc, int index);

	[DllImport("pdfium")]
	public static extern double FPDF_GetPageWidth(nint page);

	[DllImport("pdfium")]
	public static extern double FPDF_GetPageHeight(nint page);

	[DllImport("pdfium")]
	public static extern int FPDF_PageToDevice(nint page, int x, int y, int width, int height, int rotation, double pageX, double pageY, out int deviceX, out int deviceY);

	[DllImport("pdfium")]
	public static extern int FPDF_DeviceToPage(nint page, int x, int y, int width, int height, int rotation, int deviceX, int deviceY, out double pageX, out double pageY);

	[DllImport("pdfium")]
	public static extern void FPDF_ClosePage(nint page);

	[DllImport("pdfium")]
	public static extern nint FPDF_CreateNewDocument();

	[DllImport("pdfium")]
	public static extern nint FPDFPage_New(nint doc, int page_index, double width, double height);

	[DllImport("pdfium")]
	public static extern void FPDFPage_Delete(nint doc, int page_index);

	[DllImport("pdfium")]
	public static extern nint FPDFBitmap_CreateEx(int width, int height, int format, nint first_scan, int stride);

	[DllImport("pdfium")]
	public static extern nint FPDFBitmap_GetBuffer(nint bitmap);

	[DllImport("pdfium")]
	public static extern int FPDFBitmap_GetWidth(nint bitmap);

	[DllImport("pdfium")]
	public static extern int FPDFBitmap_GetHeight(nint bitmap);

	[DllImport("pdfium")]
	public static extern int FPDFBitmap_GetStride(nint bitmap);

	[DllImport("pdfium")]
	public static extern int FPDFBitmap_GetFormat(nint bitmap);

	[DllImport("pdfium")]
	public static extern void FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);

	[DllImport("pdfium")]
	public static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int start_x, int start_y, int size_x, int size_y, int rotate, int flags);

	[StructLayout(LayoutKind.Sequential)]
	internal struct ProgressiveRenderPause
	{
		internal int Version;
		internal nint Callback;
		internal nint User;
	}

	[DllImport("pdfium")]
	internal static extern int FPDF_RenderPageBitmap_Start(nint bitmap, nint page, int startX, int startY, int width, int height, int rotation, int flags, ref ProgressiveRenderPause pause);

	[DllImport("pdfium")]
	internal static extern int FPDF_RenderPage_Continue(nint page, ref ProgressiveRenderPause pause);

	[DllImport("pdfium")]
	internal static extern void FPDF_RenderPage_Close(nint page);

	[DllImport("pdfium")]
	public static extern void FPDF_RenderPageBitmapWithMatrix(nint bitmap, nint page, ref FS_MATRIX matrix, ref FS_RECTF clipping, int flags);

	[DllImport("pdfium")]
	public static extern void FPDFBitmap_Destroy(nint bitmap);

	[DllImport("pdfium")]
	public static extern nint FPDFText_LoadPage(nint page);

	[DllImport("pdfium")]
	public static extern void FPDFText_ClosePage(nint text_page);

	[DllImport("pdfium")]
	public static extern int FPDFText_CountChars(nint text_page);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetText(nint text_page, int start, int count, [Out] byte[] buffer);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetCharBox(nint text_page, int index, out double left, out double right, out double bottom, out double top);

	[DllImport("pdfium")]
	public static extern nint FPDFText_FindStart(nint text_page, [MarshalAs(UnmanagedType.LPWStr)] string findwhat, uint flags, int start_index);

	[DllImport("pdfium")]
	public static extern int FPDFText_FindNext(nint handle);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetSchResultIndex(nint handle);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetSchCount(nint handle);

	[DllImport("pdfium")]
	public static extern void FPDFText_FindClose(nint handle);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetCharIndexAtPos(nint text_page, double x, double y, double xTolerance, double yTolerance);

	[DllImport("pdfium")]
	public static extern uint FPDFText_GetUnicode(nint text_page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFText_HasUnicodeMapError(nint text_page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFText_IsGenerated(nint text_page, int index);

	[DllImport("pdfium")]
	public static extern float FPDFText_GetCharAngle(nint text_page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFText_CountRects(nint text_page, int start_index, int count);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetRect(nint text_page, int rect_index, out double left, out double top, out double right, out double bottom);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetCharOrigin(nint text_page, int index, out double x, out double y);

	[DllImport("pdfium")]
	public static extern nint FPDFText_GetTextObject(nint text_page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFText_GetMatrix(nint text_page, int index, out FS_MATRIX matrix);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);

	[DllImport("pdfium")]
	public static extern uint FPDFBookmark_GetTitle(nint bookmark, nint buffer, uint buflen);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_GetDest(nint document, nint bookmark);

	[DllImport("pdfium")]
	public static extern int FPDFDest_GetDestPageIndex(nint document, nint dest);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_OpenPayloadContext(nint document);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_CanMapPageOnlyTree(nint document);

	[DllImport("pdfium")]
	public static extern void FPDFBookmark_ClosePayloadContext(nint context);

	[DllImport("pdfium")]
	public static extern uint FPDFBookmark_ExportPayload(nint context, nint bookmark, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium", CharSet = CharSet.Unicode)]
	public static extern nint FPDFBookmark_CreateFromPayload(nint document, byte[]? buffer, uint length, [MarshalAs(UnmanagedType.LPWStr)] string title, int page);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_CommitTree(nint document, nint[] bookmarks, int[] parents, int[] expanded, int count, nint rootPayload);

	[DllImport("pdfium")]
	public static extern uint FPDFBookmark_ExportRootPayload(nint context, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_CreateRootFromPayload(nint document, byte[] buffer, uint length);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_GetStyleFlags(nint bookmark);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_GetSafeColor(nint bookmark, out float r, out float g, out float b);

	[DllImport("pdfium")]
	public static extern int FPDFDest_GetNullableParameter(nint destination, int index, out float value);

	[DllImport("pdfium")]
	public static extern uint FPDFBookmark_GetPayloadText(nint bookmark, int field, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_GetCount(nint bookmark);

	[DllImport("pdfium")]
	public static extern int FPDFBookmark_GetColor(nint bookmark, out float r, out float g, out float b);

	[DllImport("pdfium")]
	public static extern nint FPDFBookmark_GetAction(nint bookmark);

	[DllImport("pdfium")]
	public static extern nint FPDFAction_GetDest(nint document, nint action);

	[DllImport("pdfium")]
	public static extern uint FPDFDest_GetView(nint destination, out uint count, [Out] float[] parameters);

	[DllImport("pdfium")]
	public static extern int FPDFDest_GetLocationInPage(nint destination, out int hasX, out int hasY, out int hasZoom, out float x, out float y, out float zoom);

	[DllImport("pdfium")]
	public static extern uint FPDF_GetPageLabel(nint document, int page_index, nint buffer, uint buflen);

	[DllImport("pdfium")]
	public static extern uint FPDF_GetMetaText(nint document, [MarshalAs(UnmanagedType.LPStr)] string tag, nint buffer, uint bufferLength);

	[DllImport("pdfium")]
	public static extern nint FPDFPage_CreateAnnot(nint page, int subtype);

	[DllImport("pdfium")]
	public static extern int FPDFPage_GetAnnotCount(nint page);

	[DllImport("pdfium")]
	public static extern nint FPDFPage_GetAnnot(nint page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFPage_RemoveAnnot(nint page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetSubtype(nint annot);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetRect(nint annot, out FS_RECTF rect);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetRect(nint annot, ref FS_RECTF rect);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetColor(nint annot, int type, out uint r, out uint g, out uint b, out uint a);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetColor(nint annot, int type, uint r, uint g, uint b, uint a);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetBorder(nint annot, float horiz_radius, float vert_radius, float width);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetCloudyBorder(nint annot, float intensity, float strokeWidth, float rectangleInset);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetCloudyBorderIntensity(nint annot, out float intensity);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetLypdfAppearanceDigest(nint annot, [Out] byte[] digest, nuint size);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetLypdfMarkupStyle(nint annot, out NativeMarkupStyle style);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfMarkupBorder(nint annot, float width, [In] float[] dashes,
		nuint dashCount, float fillOpacity);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfShapeInset(nint annot, float left, float top, float right, float bottom);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfCircleArc(nint annot, float start, float end, float rotation, float inset);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetLypdfCircleArcFormBox(nint annot, out FS_RECTF box);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfCircleArcForm(nint annot, in FS_RECTF box, in FS_MATRIX matrix);

	[DllImport("pdfium")]
	internal static extern nuint FPDFAnnot_GetLypdfCurveHandles(nint annot, [Out] float[]? values, nuint capacity);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfCurveHandles(nint annot, [In] float[] values, nuint count);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfHatchInfo(nint annot,
		[MarshalAs(UnmanagedType.LPStr)] string name, [MarshalAs(UnmanagedType.LPStr)] string cell,
		float width, float height, float scale, uint color, float opacity, int multiply);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetLypdfHatchInfo(nint annot, out NativeSharedHatchInfo info);

	[DllImport("pdfium")]
	internal static extern uint FPDFAnnot_GetLypdfHatchData(nint annot, [Out] byte[]? buffer, uint capacity, out int flate);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_CopyLypdfHatchTile(nint from, nint to, int keepAppearance);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfLineEnds(nint annot, in FS_POINTF start, in FS_POINTF end,
		[MarshalAs(UnmanagedType.LPStr)] string startStyle, [MarshalAs(UnmanagedType.LPStr)] string endStyle,
		float startScale, float endScale);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_TranslateLypdfStyledLine(nint annotation, float dx, float dy);

	[DllImport("pdfium", EntryPoint = "FPDFAnnot_SetLypdfStyledLineEndpoints")]
	internal static extern int FPDFAnnot_ProbeLypdfStyledLineEndpoints(nint annotation, nint start, nint end);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfStyledLineEndpoints(nint annotation, in FS_POINTF start, in FS_POINTF end);

	[DllImport("pdfium", EntryPoint = "FPDFAnnot_SetLypdfStyledPolylineVertices")]
	internal static extern int FPDFAnnot_ProbeLypdfStyledPolylineVertices(nint annotation, nint vertices, nuint count);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfStyledPolylineVertices(nint annotation, [In] FS_POINTF[] vertices, nuint count);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfStyledLineAppearance(nint annotation, float width, int red, int green, int blue);

	[DllImport("pdfium")]
	internal static extern float FPDFAnnot_GetLypdfRevuTextScale(nint annotation);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_MatchesLypdfTextLinePattern(nint annotation,
		[MarshalAs(UnmanagedType.LPWStr)] string label, [MarshalAs(UnmanagedType.LPStr)] string family,
		float em, float spacing, int dashed);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfTextLinePattern(nint annotation,
		[MarshalAs(UnmanagedType.LPWStr)] string label, [MarshalAs(UnmanagedType.LPStr)] string family,
		float em, float spacing, int dashed, [MarshalAs(UnmanagedType.LPStr)] string glyphOps, float width, float height);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfFreeTextLayout(nint annot, in FS_RECTF insets, int alignment,
		[In] FS_POINTF[] leader, nuint pointCount, [MarshalAs(UnmanagedType.LPStr)] string ending,
		float endingScale, float rotation, [In] FS_RECTF[]? formBox, [In] FS_MATRIX[]? matrix);

	[DllImport("pdfium")]
	internal static extern nuint FPDFAnnot_GetLypdfAnnotationNumbers(nint annotation,
		[MarshalAs(UnmanagedType.LPStr)] string dictionary, [MarshalAs(UnmanagedType.LPStr)] string key,
		[Out] float[] values, nuint capacity);

	[DllImport("pdfium")]
	internal static extern nuint FPDFAnnot_GetLypdfAnnotationLineEndings(nint annotation,
		[Out] int[] values, nuint capacity);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_StageLypdfCloudPart(nint parent, nint part);

	[DllImport("pdfium")]
	internal static extern int FPDFPage_SyncLypdfCloudParts(nint page);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetLypdfMarkupColors(nint annot,
		[MarshalAs(UnmanagedType.LPStr)] string operators, uint stroke, uint fill);

	[StructLayout(LayoutKind.Sequential)]
	internal struct NativeMarkupStyle
	{
		internal uint Stroke;
		internal uint Fill;
		internal float Width;
		internal float StrokeOpacity;
		internal float FillOpacity;
		internal int LineStyle;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct NativeSharedHatchInfo
	{
		internal FS_RECTF Shape;
		internal uint Color;
		internal float TileWidth;
		internal float TileHeight;
		internal float Scale;
		internal int Multiply;
	}

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetLine(nint annot, out FS_POINTF start, out FS_POINTF end);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_AppendObject(nint annot, nint pageobj);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetObjectCount(nint annot);

	[DllImport("pdfium")]
	public static extern nint FPDFAnnot_GetObject(nint annot, int index);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetAP(nint annot, int appearance_mode, [MarshalAs(UnmanagedType.LPWStr)] string ap_stream);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetAPPattern(nint annot, int appearance_mode, [MarshalAs(UnmanagedType.LPWStr)] string ap_stream, [MarshalAs(UnmanagedType.LPStr)] string cell_ops, float tile_w, float tile_h, [MarshalAs(UnmanagedType.LPStr)] string blend_mode, float fill_alpha, [MarshalAs(UnmanagedType.LPStr)] string pattern_name, float pattern_r, float pattern_g, float pattern_b, float stroke_r, float stroke_g, float stroke_b);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetAttachmentPoints(nint annot, int quad_index, ref FS_QUADPOINTSF quad);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_AppendAttachmentPoints(nint annot, ref FS_QUADPOINTSF quad_points);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_CountAttachmentPoints(nint annot);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetAttachmentPoints(nint annot, int quad_index, ref FS_QUADPOINTSF quad_points);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetStringValue(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPWStr)] string value);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_LinkReplies(nint page);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_CommitReplacement(nint page, int originalIndex);

	[DllImport("pdfium")]
	internal static extern int FPDFPage_SetAnnotationOrder(nint page, [In] int[] order, nuint count);

	[DllImport("pdfium")]
	internal static extern int FPDFPage_SetLypdfDraftGroup(nint page, [In] int[] slots, nuint count);

	[DllImport("pdfium")]
	internal static extern int FPDFPage_GetAnnotIndex(nint page, nint annot);

	[DllImport("pdfium")]
	internal static extern nint FPDFAnnot_GetLinkedAnnot(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetPackedAssetInfo(nint annot, int slot, out uint objectNumber,
		out uint originalBytes, out uint packedBytes);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_ReadPackedAsset(nint annot, int slot, [Out] byte[] buffer, uint bytes);

	[DllImport("pdfium")]
	internal static extern uint FPDFAnnot_WritePackedAsset(nint annot, int slot, uint resource,
		[In] byte[]? buffer, uint packedBytes, uint originalBytes);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_SetAssociatedPackedForm(nint annot, uint objectNumber);

	[DllImport("pdfium")]
	internal static extern uint FPDFAnnot_GetAssociatedPackedForm(nint annot);

	[DllImport("pdfium")]
	internal static extern uint FPDFXObject_GetAnnotationResourceNumber(nint resource);

	[DllImport("pdfium")]
	internal static extern nint FPDFXObject_OpenAnnotationResource(nint document, uint resourceNumber);

	[DllImport("pdfium")]
	public static extern uint FPDFAnnot_GetStringValue(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key, nint buffer, uint buflen);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetFlags(nint annot, int flags);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetFlags(nint annot);

	[DllImport("pdfium")]
	internal static extern uint FPDFAnnot_GetAP(nint annot, int mode, nint result, uint bytes);

	[DllImport("pdfium")]
	internal static extern int FPDFAnnot_GetBorder(nint annot, out float horizontalRadius, out float verticalRadius, out float width);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_HasKey(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_AddInkStroke(nint annot, float[] points, nuint count);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetInkListCount(nint annot);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_GetInkListPath(nint annot, int index, [Out] float[] points, int count);

	[DllImport("pdfium")]
	public static extern ulong FPDFAnnot_GetVertices(nint annot, [In][Out] FS_POINTF[] buffer, ulong length);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetVertices(nint annot, [In] FS_POINTF[] points, ulong count);

	[DllImport("pdfium")]
	public static extern int FPDFAnnot_SetBlendMode(nint annot, [MarshalAs(UnmanagedType.LPStr)] string blend_mode);

	[DllImport("pdfium")]
	public static extern int FPDFPage_Flatten(nint page, int nFlag);

	[DllImport("pdfium")]
	public static extern void FPDFPage_CloseAnnot(nint annot);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_CreateNewPath(float x, float y);

	[DllImport("pdfium")]
	public static extern int FPDFPath_MoveTo(nint path, float x, float y);

	[DllImport("pdfium")]
	public static extern int FPDFPath_LineTo(nint path, float x, float y);

	[DllImport("pdfium")]
	public static extern int FPDFPath_BezierTo(nint path, float x1, float y1, float x2, float y2, float x3, float y3);

	[DllImport("pdfium")]
	public static extern int FPDFPath_Close(nint path);

	[DllImport("pdfium")]
	public static extern int FPDFPath_SetDrawMode(nint path, int fillmode, [MarshalAs(UnmanagedType.Bool)] bool stroke);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetFillColor(nint obj, uint r, uint g, uint b, uint a);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetStrokeColor(nint obj, uint r, uint g, uint b, uint a);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetBlendMode(nint page_object, [MarshalAs(UnmanagedType.LPStr)] string blend_mode);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_HasTransparency(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPage_InsertObjectAtIndex(nint page, nint page_object, nuint index);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetStrokeWidth(nint obj, float width);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetLineJoin(nint obj, int line_join);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetLineCap(nint obj, int line_cap);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetDashArray(nint obj, float[] dash_array, nuint dash_count, float phase);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_NewImageObj(nint document);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_NewPatternFill(nint document, int shape_type, [In] FS_POINTF[] points, int points_count, [MarshalAs(UnmanagedType.LPStr)] string draw_ops, float fill_alpha);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_NewTilingPatternFill(nint document, int shape_type, [In] FS_POINTF[] points, int points_count, [MarshalAs(UnmanagedType.LPStr)] string cell_ops, float tile_w, float tile_h, float fill_alpha, [MarshalAs(UnmanagedType.LPStr)] string blend_mode);

	[DllImport("pdfium")]
	public static extern int FPDFPage_EraseContent(nint page, [In] FS_POINTF[] points, int points_count);

	[DllImport("pdfium")]
	public static extern nint FPDFPage_SnapshotObjects(nint page, [In] FS_POINTF[] points, int points_count, float offset_x, float offset_y);

	[DllImport("pdfium")]
	public static extern nint FPDF_NewXObjectFromPage(nint dest_doc, nint src_doc, int src_page_index);

	[DllImport("pdfium")]
	public static extern void FPDF_CloseXObject(nint xobject);

	[DllImport("pdfium")]
	public static extern nint FPDF_NewFormObjectFromXObject(nint xobject);

	[DllImport("pdfium")]
	public static extern int FPDFImageObj_SetBitmap(nint pages, int count, nint image_object, nint bitmap);

	[DllImport("pdfium")]
	public static extern int FPDFImageObj_SetMatrix(nint image_object, double a, double b, double c, double d, double e, double f);

	[DllImport("pdfium")]
	public static extern void FPDFPageObj_Transform(nint obj, double a, double b, double c, double d, double e, double f);

	[DllImport("pdfium")]
	public static extern void FPDFPageObj_TransformClipPath(nint obj, double a, double b, double c, double d, double e, double f);

	[DllImport("pdfium")]
	public static extern void FPDFPageObj_Destroy(nint obj);

	[DllImport("pdfium")]
	public static extern int FPDFPage_InsertObject(nint page, nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPage_GenerateContent(nint page);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_CreateNewRect(float x, float y, float w, float h);

	[DllImport("pdfium")]
	public static extern nint FPDFText_LoadStandardFont(nint document, [MarshalAs(UnmanagedType.LPStr)] string font);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_CreateTextObj(nint document, nint font, float font_size);

	[DllImport("pdfium")]
	public static extern int FPDFText_SetText(nint text_object, [MarshalAs(UnmanagedType.LPWStr)] string text);

	[DllImport("pdfium")]
	public static extern nint FPDFText_LoadFont(nint document, byte[] data, uint size, int font_type, int is_cid);

	[DllImport("pdfium")]
	public static extern void FPDFFont_Close(nint font);

	[DllImport("pdfium")]
	public static extern int FPDFFont_GetGlyphWidth(nint font, uint glyph, float font_size, out float width);

	[DllImport("pdfium")]
	public static extern int FPDFFont_GetFontData(nint font, [Out] byte[]? buffer, nuint length, out nuint required);

	[DllImport("pdfium", EntryPoint = "FPDFFont_GetGlyphPath")]
	public static extern int FPDFFont_GetGlyphPath_Raw(nint font, uint glyph, float font_size, nint glyph_pathPtr);

	[DllImport("pdfium", EntryPoint = "FPDFGlyphPath_CountGlyphSegments")]
	public static extern ulong GlyphSegCount8(GlyphPath8 glyph_path);

	[DllImport("pdfium", EntryPoint = "FPDFGlyphPath_CountGlyphSegments")]
	public static extern ulong GlyphSegCount16(GlyphPath16 glyph_path);

	[DllImport("pdfium", EntryPoint = "FPDFFont_GetGlyphPath")]
	public static extern int FPDFFont_GetGlyphPath16(nint font, uint glyph, float font_size, ref GlyphPath16 glyph_path);

	[DllImport("pdfium", EntryPoint = "FPDFGlyphPath_GetGlyphPathSegment")]
	public static extern nint GlyphSegGet16(ref GlyphPath16 glyph_path, ulong index);

	[DllImport("pdfium")]
	public static extern int FPDFFormObj_CountObjects(nint form_object);

	[DllImport("pdfium")]
	public static extern nint FPDFFormObj_GetObject(nint form_object, ulong index);

	[DllImport("pdfium")]
	public static extern int FPDFFormObj_GenerateContent(nint form_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetType(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetMatrix(nint page_object, out FS_MATRIX matrix);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetBounds(nint page_object, out float left, out float bottom, out float right, out float top);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetRotatedBounds(nint page_object, out FS_QUADPOINTSF quad_points);

	[DllImport("pdfium")]
	public static extern int FPDFPage_CountObjects(nint page);

	[DllImport("pdfium")]
	public static extern nint FPDFPage_GetObject(nint page, int index);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetMatrix(nint page_object, ref FS_MATRIX matrix);

	[DllImport("pdfium")]
	public static extern int FPDFPath_CountSegments(nint path);

	[DllImport("pdfium")]
	public static extern nint FPDFPath_GetPathSegment(nint path, int index);

	[DllImport("pdfium")]
	public static extern int FPDFPath_GetDrawMode(nint path, out int fillmode, out int stroke);

	[DllImport("pdfium")]
	public static extern int FPDFPathSegment_GetPoint(nint segment, out float x, out float y);

	[DllImport("pdfium")]
	public static extern int FPDFPathSegment_GetType(nint segment);

	[DllImport("pdfium")]
	public static extern int FPDFPathSegment_GetClose(nint segment);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetFillColor(nint page_object, out uint r, out uint g, out uint b, out uint a);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetStrokeColor(nint page_object, out uint r, out uint g, out uint b, out uint a);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetStrokeWidth(nint page_object, out float width);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetLineJoin(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetLineCap(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetDashPhase(nint page_object, out float phase);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetDashCount(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetDashArray(nint page_object, [Out] float[] dash_array, ulong dash_count);

	[DllImport("pdfium")]
	public static extern nint FPDFImageObj_GetBitmap(nint image_object);

	[DllImport("pdfium")]
	public static extern int FPDF_ImportPagesByIndex(nint destination, nint source, int[] pages, uint count, int index);

	[DllImport("pdfium")]
	public static extern int FPDFImageObj_GetImagePixelSize(nint image_object, out uint width, out uint height);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_GetIsActive(nint page_object, out int active);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_SetIsActive(nint page_object, int active);

	[DllImport("pdfium")]
	public static extern ulong FPDFImageObj_GetImageDataRaw(nint image_object, [Out] byte[]? buffer, ulong length);

	[DllImport("pdfium")]
	public static extern nint FPDFImageObj_GetRenderedBitmap(nint document, nint page, nint image_object);

	[DllImport("pdfium")]
	public static extern ulong FPDFTextObj_GetText(nint text_object, nint text_page, [Out] ushort[] buffer, ulong length);

	[DllImport("pdfium")]
	public static extern int FPDFTextObj_GetFontSize(nint text_object, out float size);

	[DllImport("pdfium")]
	public static extern int FPDFTextObj_SetFontSize(nint text_object, float size);

	[DllImport("pdfium")]
	public static extern int FPDFTextObj_SetEmbeddedFont(nint text_object, nint font);

	[DllImport("pdfium")]
	public static extern nuint FPDFFont_GetBaseFontName(nint font, [Out] byte[]? buffer, nuint length);

	[DllImport("pdfium")]
	public static extern nuint FPDFFont_GetFamilyName(nint font, [Out] byte[]? buffer, nuint length);

	[DllImport("pdfium")]
	public static extern nint FPDFTextObj_GetFont(nint text_object);

	[DllImport("pdfium")]
	public static extern int FPDFTextObj_GetTextRenderMode(nint text_object);

	[DllImport("pdfium")]
	public static extern int FPDFPageObj_CountMarks(nint page_object);

	[DllImport("pdfium")]
	public static extern nint FPDFPageObj_GetClipPath(nint page_object);

	[DllImport("pdfium")]
	public static extern int FPDFClipPath_CountPaths(nint clip_path);

	[DllImport("pdfium")]
	public static extern int FPDFClipPath_CountPathSegments(nint clip_path, int path_index);

	[DllImport("pdfium")]
	public static extern nint FPDFClipPath_GetPathSegment(nint clip_path, int path_index, int segment_index);

	[DllImport("pdfium")]
	public static extern int FPDF_SaveAsCopy(nint document, nint fileWrite, uint flags);
}
