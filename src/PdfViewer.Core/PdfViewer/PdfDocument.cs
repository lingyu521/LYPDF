using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PdfViewer;

public sealed partial class PdfDocument : IPdfRenderer, IDisposable
{
	public class PdfBookmark : OutlineItem
	{
	}

	private struct NativeRenderIndexStats
	{
		public uint StructSize;

		public uint Version;

		public uint IndexUsed;

		public uint Built;

		public uint CacheHit;

		public uint FallbackReason;

		public ulong Revision;

		public ulong TotalObjects;

		public ulong CandidateObjects;

		public ulong BboxTests;

		public ulong RenderedObjects;

		public ulong NodesVisited;

		public ulong IndexBytes;

		public ulong LeafCount;

		public ulong SkippedObjects;

		public double BuildMs;

		public double QueryMs;
	}

	private nint _doc;

	private readonly double[] _pageW;

	private readonly double[] _pageH;

	private readonly int[] _pageRotate;

	private readonly string[] _pageLabels;

	private bool _disposed;

	private PdfInput? _input;
	private int _originalMaterializations;
	public bool UsesNativeMappedStreams { get; private set; }
	public bool UsesMappedInput => _input?.Mapped == true;
	public int OriginalMaterializations => Volatile.Read(ref _originalMaterializations);
	internal PdfInput LeaseInput() => Volatile.Read(ref _input)?.TryRetain()
		?? throw new ObjectDisposedException(nameof(PdfDocument));

	private string? _originalSha256;

	private const double BaseDpi = 96.0;

	private const double PtPerInch = 72.0;

	private nint _heldPage = IntPtr.Zero;

	private int _heldIndex = -1;

	private PdfDocument? _thinDisplayDocument;

	private bool _disableLineWeights;

	private PdfTextLayer? _heldTextLayer;

	private const int MaxBookmarkDepth = 128;

	private nint _formEnvironment;

	private nint _formInfo;

	private readonly Dictionary<nint, nint> _formPages = new Dictionary<nint, nint>();

	private static bool _renderIndexEntryPointMissing;
	private static bool _cancelableRenderIndexEntryPointMissing;

	private const int SignatureFormFieldType = 7;

	public int PageCount { get; }

	public int SignatureCount { get; }

	public bool HasSignatures => SignatureCount > 0;

	public bool AllowsEditRecovery { get; }

	public string FilePath { get; }

	internal int OriginalByteLength => _input?.Bytes.Length ?? 0;

	public byte[] RawBytes => GetOriginalBytes();

	public nint DocPtr => _doc;

	public bool IsDisposed => _doc == IntPtr.Zero;

	public bool DisableLineWeights
	{
		get
		{
			return _disableLineWeights;
		}
		set
		{
			if (_disableLineWeights != value)
			{
				ReleasePageCache();
				_thinDisplayDocument?.Dispose();
				_thinDisplayDocument = null;
				_disableLineWeights = value;
			}
		}
	}

	public int ContentVersion { get; private set; }

	internal nint ReadOnlyFormHandle => _formEnvironment;

	public byte[] GetOriginalBytes()
	{
		using var lease = Volatile.Read(ref _input)?.TryRetain();
		if (lease == null) return Array.Empty<byte>();
		Interlocked.Increment(ref _originalMaterializations);
		return lease.Bytes.Span.ToArray();
	}

	public string GetOriginalSha256()
	{
		using var lease = LeaseInput();
		return _originalSha256 ??= lease.Digest ?? Convert.ToHexString(SHA256.HashData(lease.Bytes.Span));
	}

	/// <summary>Reopen the original immutable source with an independent handle and input lease. Caller holds PdfiumGate.</summary>
	public PdfDocument CreateOriginalSnapshot(string path)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		return new PdfDocument(LeaseInput(), path, IntPtr.Zero);
	}

	/// <summary>Serialize and reopen an independent editable copy. Caller holds PdfiumGate.</summary>
	public PdfDocument CreateSavedSnapshot(string path, string failureMessage)
	{
		using var saved = SavePageSnapshot(failureMessage);
		return new PdfDocument(saved.Retain(), path, IntPtr.Zero);
	}

	/// <summary>Full serialization under PdfiumGate, with no growing document-sized buffer.</summary>
	public byte[] SerializeSnapshot(string failureMessage)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		using var output = new PdfSnapshotStream();
		if (!PdfiumSave.SaveTo(_doc, output).ok)
			throw new IOException(failureMessage);
		return output.Finish();
	}

	/// <summary>Copy the exact original file to the staging stream without another file-sized allocation.</summary>
	public void WriteOriginalTo(Stream destination) => CopyOriginal(destination, false);

	/// <summary>Hash the same immutable chunks we stage, without a second read of the mapping.</summary>
	public string WriteOriginalWithDigest(Stream destination) => CopyOriginal(destination, true)!;

	private string? CopyOriginal(Stream destination, bool digest)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		using var lease = LeaseInput();
		string? known = _originalSha256 ?? lease.Digest;
		using var hash = digest && known == null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
		ReadOnlySpan<byte> bytes = lease.Bytes.Span;
		while (!bytes.IsEmpty)
		{
			int count = Math.Min(1024 * 1024, bytes.Length);
			hash?.AppendData(bytes[..count]);
			destination.Write(bytes[..count]);
			bytes = bytes[count..];
		}
		return hash == null ? known : _originalSha256 ??= Convert.ToHexString(hash.GetHashAndReset());
	}

	public PdfDocument(string path)
		: this(PdfInput.FromFile(path), path, IntPtr.Zero)
	{
	}

	public PdfDocument(byte[] bytes, string path = "") : this(bytes, path, IntPtr.Zero)
	{
	}

	internal PdfDocument(byte[] bytes, string path, nint password) : this(bytes, path, password, takeOwnership: false)
	{
	}

	private PdfDocument(byte[] bytes, string path, nint password, bool takeOwnership)
		: this(new PdfInput(takeOwnership ? bytes : (byte[])bytes.Clone()), path, password) { }

	private PdfDocument(PdfInput input, string path, nint password)
	{
		FilePath = path;
		_input = input;
		try
		{
			_doc = input.OpenDocument(password, out bool nativeStreams);
			UsesNativeMappedStreams = nativeStreams;
			if (_doc == IntPtr.Zero)
			{
				uint num = PdfiumNative.FPDF_GetLastError();
				string value = num switch
				{
					2u => "文件未找到", 
					3u => "PDF 格式无效/损坏", 
					4u => "需要密码", 
					5u => "不支持的加密方式", 
					_ => "未知错误", 
				};
				throw new InvalidOperationException($"无法打开 PDF 文件（PDFium 错误码 {num}：{value}）。");
			}
			PageCount = PdfiumNative.FPDF_GetPageCount(_doc);
			SignatureCount = PdfSignatureProtection.CountSignedSignatures(_doc);
			try { AllowsEditRecovery = !HasSignatures && PdfiumNative.FPDF_GetSecurityHandlerRevision(_doc) == -1; }
			catch (EntryPointNotFoundException) { }
			PdfSignatureProtection.Register(_doc, SignatureCount);
			if (PageCount <= 0)
			{
				throw new InvalidOperationException("该 PDF 文件中没有可渲染的页面。");
			}
			InitializeReadOnlyFormRendering();
			_pageW = new double[PageCount];
			_pageH = new double[PageCount];
			_mediaBoxes = new PdfPageBox[PageCount];
			_visibleBoxes = new PdfPageBox[PageCount];
			_pageRotate = new int[PageCount];
			_pageLabels = new string[PageCount];
			bool inheritedPaper = false;
			for (int i = 0; i < PageCount; i++)
			{
				_pageLabels[i] = ReadPageLabelNative(i);
				nint num2 = PdfiumNative.FPDF_LoadPageMetadata(_doc, i);
				if (num2 == IntPtr.Zero)
					continue;
				try
				{
					_pageW[i] = PdfiumNative.FPDF_GetPageWidth(num2);
					_pageH[i] = PdfiumNative.FPDF_GetPageHeight(num2);
					_mediaBoxes[i] = PdfPageBox.ReadDirectMedia(num2);
					inheritedPaper |= !_mediaBoxes[i].IsValid;
					if (PdfPageBox.TryReadVisible(num2, out var bounds))
						_visibleBoxes[i] = PdfPageBox.FromNative(bounds);
					_pageRotate[i] = PdfiumNative.FPDFPage_GetRotation(num2) & 3;
				}
				finally { ReleasePage(num2); }
			}
			_needsPageTree = inheritedPaper || input.NeedsTree;
			if (_needsPageTree)
				_sourceGeometry = Cad.CadPdfPageUnits.TryReadSourceGeometry(input.Bytes, PageCount);
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	public (double Width, double Height) GetPageSize(int index)
	{
		return (Width: _pageW[index], Height: _pageH[index]);
	}

	public (double Width, double Height) GetMediaBox(int index)
	{
		var box = KnownMediaBox(index);
		if (!box.IsValid)
			box = _visibleBoxes[index];
		return (box.Width, box.Height);
	}

	public int GetPageRotation(int index)
	{
		return _pageRotate[index];
	}

	public void SetPageRotation(int index, int rotateIndex)
	{
		if (_doc == IntPtr.Zero)
		{
			return;
		}
		ReleasePageCache();
		_thinDisplayDocument?.Dispose();
		_thinDisplayDocument = null;
		nint num = PdfiumNative.FPDF_LoadPage(_doc, index);
		if (num != IntPtr.Zero)
		{
			try
			{
				PdfiumNative.FPDFPage_SetRotation(num, rotateIndex);
				_pageRotate[index] = PdfiumNative.FPDFPage_GetRotation(num) & 3;
			}
			finally
			{
				ReleasePage(num);
			}
			ContentVersion++;
			PdfiumNative.FPDF_GetPageSizeByIndex(_doc, index, out _pageW[index], out _pageH[index]);
		}
	}

	public bool InsertBlankPage(int index, double widthPt, double heightPt)
	{
		if (_doc == IntPtr.Zero)
		{
			return false;
		}
		ReleasePageCache();
		nint num = PdfiumNative.FPDFPage_New(_doc, index, widthPt, heightPt);
		if (num == IntPtr.Zero)
		{
			return false;
		}
		ReleasePage(num);
		_sourcePageOrderChanged = true;
		return true;
	}

	public bool DeletePage(int index)
	{
		if (_doc == IntPtr.Zero)
		{
			return false;
		}
		int num = PdfiumNative.FPDF_GetPageCount(_doc);
		if (index < 0 || index >= num)
		{
			return false;
		}
		ReleasePageCache();
		PdfiumNative.FPDFPage_Delete(_doc, index);
		bool removed = PdfiumNative.FPDF_GetPageCount(_doc) == num - 1;
		_sourcePageOrderChanged |= removed;
		return removed;
	}

	private (int W, int H) ComputeFullPageGeom(int index, double zoom, int rotation)
	{
		double num = _pageW[index];
		double num2 = _pageH[index];
		bool flag = rotation % 360 / 90 % 2 == 1;
		double num3 = (flag ? num2 : num);
		double num4 = (flag ? num : num2);
		double num5 = 96.0 * zoom;
		int num6 = Math.Max(1, (int)Math.Ceiling(num3 / 72.0 * num5));
		int num7 = Math.Max(1, (int)Math.Ceiling(num4 / 72.0 * num5));
		if (num6 > 8192 || num7 > 8192)
		{
			double num8 = Math.Min(8192.0 / (double)num6, 8192.0 / (double)num7);
			num6 = Math.Max(1, (int)((double)num6 * num8));
			num7 = Math.Max(1, (int)((double)num7 * num8));
		}
		return (W: num6, H: num7);
	}

	public RenderedBitmap Render(int index, double zoom, int rotation)
	{
		return RenderFullPage(index, zoom, rotation, reusePage: false);
	}

	public RenderedBitmap RenderCachedPage(int index, double zoom, int rotation, bool showExternalAnnotations = false)
	{
		return RenderFullPage(index, zoom, rotation, reusePage: true, showExternalAnnotations);
	}

	private RenderedBitmap RenderFullPage(int index, double zoom, int rotation, bool reusePage, bool showExternalAnnotations = false)
	{
		(int W, int H) tuple = ComputeFullPageGeom(index, zoom, rotation);
		int item = tuple.W;
		int item2 = tuple.H;
		bool flag = reusePage || _disableLineWeights;
		nint num = (flag ? AcquireRenderPage(index, showExternalAnnotations) : PdfiumNative.FPDF_LoadPage(_doc, index));
		if (num == IntPtr.Zero)
		{
			return default;
		}
		try
		{
			using var annotationMask = BeginReaderAnnotationRender(index, ref num, showExternalAnnotations, out int flags);
			nint num2 = PdfiumNative.FPDFBitmap_CreateEx(item, item2, 4, IntPtr.Zero, 0);
			if (num2 == IntPtr.Zero)
			{
				return default;
			}
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(num2, 0, 0, item, item2, uint.MaxValue);
				PdfiumNative.FPDF_RenderPageBitmap(num2, num, 0, 0, item, item2, rotation / 90, flags);
				DrawFormFields(num, num2, 0, 0, item, item2, rotation / 90, PdfiumNative.RenderFlags);
				nint source = PdfiumNative.FPDFBitmap_GetBuffer(num2);
				byte[] array = new byte[item * item2 * 4];
				Marshal.Copy(source, array, 0, array.Length);
				return new RenderedBitmap(item, item2, 96.0, 96.0, array);
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(num2);
			}
		}
		finally
		{
			if (!flag)
			{
				ReleasePage(num);
			}
		}
	}

	public byte[]? RenderInk(int index, double zoom, int rotation, out int outW, out int outH, bool useDisplay = false)
	{
		outW = 0;
		outH = 0;
		(int W, int H) tuple = ComputeFullPageGeom(index, zoom, rotation);
		int item = tuple.W;
		int item2 = tuple.H;
		bool flag = useDisplay && _disableLineWeights;
		nint num = (flag ? AcquirePage(index) : PdfiumNative.FPDF_LoadPage(_doc, index));
		if (num == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			nint num2 = PdfiumNative.FPDFBitmap_CreateEx(item, item2, 1, IntPtr.Zero, 0);
			if (num2 == IntPtr.Zero)
			{
				return null;
			}
			int num3;
			byte[] array;
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(num2, 0, 0, item, item2, uint.MaxValue);
				PdfiumNative.FPDF_RenderPageBitmap(num2, num, 0, 0, item, item2, rotation / 90, PdfiumNative.RenderFlags);
				DrawFormFields(num, num2, 0, 0, item, item2, rotation / 90, PdfiumNative.RenderFlags);
				nint source = PdfiumNative.FPDFBitmap_GetBuffer(num2);
				num3 = PdfiumNative.FPDFBitmap_GetStride(num2);
				array = new byte[checked(num3 * item2)];
				Marshal.Copy(source, array, 0, array.Length);
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(num2);
			}
			byte[] array2 = new byte[item * item2];
			for (int i = 0; i < item2; i++)
			{
				int num4 = i * num3;
				int num5 = i * item;
				for (int j = 0; j < item; j++)
				{
					array2[num5 + j] = (byte)(255 - array[num4 + j]);
				}
			}
			outW = item;
			outH = item2;
			return array2;
		}
		finally
		{
			if (!flag)
			{
				ReleasePage(num);
			}
		}
	}

	/// <summary>Check the annotation array without interpreting drawing streams. Caller holds PdfiumGate.</summary>
	public bool HasWidgetOnPage(int index)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentOutOfRangeException.ThrowIfNegative(index);
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PageCount);
		nint page = PdfiumNative.FPDF_LoadPageMetadata(_doc, index);
		if (page == 0)
			throw new IOException("Unable to inspect page metadata.");
		try
		{
			int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
			if (count < 0)
				throw new IOException("Unable to read page annotations.");
			for (int i = 0; i < count; i++)
			{
				nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, i);
				// Deleted annotations can leave a null or dangling reference. It has no
				// dictionary and cannot be a widget. Keep checking the remaining entries.
				if (annotation == 0)
					continue;
				try
				{
					const int widget = 20;
					if (PdfiumNative.FPDFAnnot_GetSubtype(annotation) == widget)
						return true;
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
			}
			return false;
		}
		finally { PdfiumNative.FPDF_ClosePage(page); }
	}

	// Under PdfiumGate only. Never lend the page handle to the caller.
	// CanKeepRecentPage excludes modified sources, forms and display copies.
	internal bool HeldOriginalExceedsObjectLimit(int index, int limit) =>
		CanKeepRecentPage && _doc != 0 && _heldPage != 0 && _heldIndex == index &&
		(uint)index < (uint)PageCount && PdfiumNative.FPDFPage_CountObjects(_heldPage) > limit;

	public nint OpenPage(int index)
	{
		return PdfiumNative.FPDF_LoadPage(_doc, index);
	}

	public void ClosePage(nint page)
	{
		if (page != IntPtr.Zero)
		{
			ReleasePage(page);
		}
	}

	public nint AcquirePage(int index) => AcquirePage(index, default);

	[DllImport("pdfium", EntryPoint = "FPDF_LYLoadPageCancelable")]
	private static extern nint LoadCancelablePage(nint document, int index, ref NativeRenderPause pause);

	private static bool _missingPageCancellation;

	private nint LoadRenderPage(nint doc, int index, CancellationToken token, Func<bool>? yield = null)
	{
		if (token.IsCancellationRequested) return 0;
		if ((token.CanBeCanceled || yield != null) && !_missingPageCancellation && !_disableLineWeights &&
			_formEnvironment == 0 && !HasSignatures && PdfiumNative.FPDF_GetFormType(doc) == 0)
		{
			var handle = GCHandle.Alloc(yield == null ? (object)token : yield);
			try
			{
				var pause = new NativeRenderPause
				{
					Version = 1,
					Callback = Marshal.GetFunctionPointerForDelegate(yield == null ? RenderPauseCallback : PreviewPauseCallback),
					User = GCHandle.ToIntPtr(handle)
				};
				return LoadCancelablePage(doc, index, ref pause);
			}
			catch (EntryPointNotFoundException) { _missingPageCancellation = true; }
			finally { handle.Free(); }
		}
		return token.IsCancellationRequested ? 0 : PdfiumNative.FPDF_LoadPage(doc, index);
	}

	// The pause callback runs synchronously inside PDFium. Only inspect
	// scheduling state here, never re-enter the engine or propagate exceptions.
	private static readonly CheckRenderPause PreviewPauseCallback = static (ref NativeRenderPause pause) =>
	{
		try { return ((Func<bool>)GCHandle.FromIntPtr(pause.User).Target!)() ? 1 : 0; }
		catch { return 1; }
	};

	public nint AcquirePreviewPage(int index, Func<bool> shouldYield) =>
		shouldYield() ? 0 : AcquirePage(index, default, shouldYield);

	private nint AcquirePage(int index, CancellationToken cancellation, Func<bool>? yield = null)
	{
		if (_doc == IntPtr.Zero)
		{
			return IntPtr.Zero;
		}
		if (_heldPage != IntPtr.Zero && _heldIndex == index)
		{
			return _heldPage;
		}
		if (_heldPage != 0 && CanKeepRecentPage && (uint)index < (uint)PageCount)
		{
			if (SwitchReaderPage(index)) return _heldPage;
		}
		else if (_heldPage != 0 || _readerDisplay?._heldIndex != index)
			ReleasePageCacheCore(navigation: true);
		nint doc = _doc;
		if (_disableLineWeights)
		{
			if (_thinDisplayDocument == null)
			{
				if (HasSignatures)
				{
					_thinDisplayDocument = CreateOriginalSnapshot("");
				}
				else
				{
					_thinDisplayDocument = CreateSavedSnapshot("", "无法准备忽略线宽预览。");
				}
			}
			doc = _thinDisplayDocument.DocPtr;
		}
		nint num = LoadRenderPage(doc, index, cancellation, yield);
		if (num != 0 && cancellation.IsCancellationRequested)
		{
			PdfiumNative.FPDF_ClosePage(num);
			num = 0;
		}
		if (num == IntPtr.Zero)
		{
			ForgetRecentPage();
			return IntPtr.Zero;
		}
		if (_disableLineWeights)
		{
			for (int i = 0; i < PdfiumNative.FPDFPage_CountObjects(num); i++)
			{
				Thin(PdfiumNative.FPDFPage_GetObject(num, i), 0);
			}
		}
		_heldPage = num;
		_heldIndex = index;
		return num;
		static void Thin(nint obj, int depth)
		{
			if (depth <= 32)
			{
				switch (PdfiumNative.FPDFPageObj_GetType(obj))
				{
				case 2:
					PdfiumNative.FPDFPageObj_SetStrokeWidth(obj, 0f);
					break;
				case 5:
				{
					for (ulong num2 = 0uL; num2 < (ulong)PdfiumNative.FPDFFormObj_CountObjects(obj); num2++)
					{
						Thin(PdfiumNative.FPDFFormObj_GetObject(obj, num2), depth + 1);
					}
					break;
				}
				}
			}
		}
	}

	public bool IsPageHandleHeld(int index)
	{
		if (_heldPage != IntPtr.Zero)
		{
			return _heldIndex == index;
		}
		return false;
	}

	public void InvalidatePageHandle()
	{
		ReleasePageCache();
		_thinDisplayDocument?.Dispose();
		_thinDisplayDocument = null;
		ContentVersion++;
	}

	public void ReleasePageCache() => ReleasePageCacheCore(navigation: false);

	private void ReleasePageCacheCore(bool navigation)
	{
		ForgetRecentPage(navigation);
		ReleaseReaderDisplay();
		ReleaseTextLayerCache();
		if (_heldPage != IntPtr.Zero)
		{
			ReleasePage(_heldPage);
			_heldPage = IntPtr.Zero;
		}
		_heldIndex = -1;
	}

	private void ReleaseTextLayerCache()
	{
		_heldTextLayer?.Dispose();
		_heldTextLayer = null;
	}

	public PdfTextLayer? AcquireTextLayer(int index)
	{
		if (_doc == IntPtr.Zero)
		{
			return null;
		}
		if (_heldTextLayer != null && _heldTextLayer.PageIndex == index && _heldTextLayer.IsValid)
		{
			return _heldTextLayer;
		}
		ReleaseTextLayerCache();
		nint num = AcquirePage(index);
		if (num == IntPtr.Zero)
		{
			return null;
		}
		double item = GetMediaBox(index).Height;
		_heldTextLayer = PdfTextLayer.Load(num, index, item);
		return _heldTextLayer;
	}

	public RenderedBitmap RenderRegion(int index, double dpi, double srcX, double srcY, double srcW, double srcH, bool transparentBackground = false)
	{
		nint num = AcquirePage(index);
		if (num == IntPtr.Zero)
		{
			return default;
		}
		return RenderRegionOnPage(index, num, dpi, srcX, srcY, srcW, srcH, transparentBackground);
	}

	public byte[]? RenderRegionInk(int index, double dpi, double srcX, double srcY, double srcW, double srcH, out int outW, out int outH, bool useDisplay = false)
	{
		outW = 0;
		outH = 0;
		bool flag = useDisplay && _disableLineWeights;
		nint num = (flag ? AcquirePage(index) : PdfiumNative.FPDF_LoadPage(_doc, index));
		if (num == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			return RenderRegionInkOnPage(index, num, dpi, srcX, srcY, srcW, srcH, out outW, out outH);
		}
		finally
		{
			if (!flag)
			{
				ReleasePage(num);
			}
		}
	}

	public byte[]? RenderRegionInkWithMatrix(int index, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH, out int outW, out int outH, bool useDisplay = false)
	{
		outW = 0;
		outH = 0;
		bool flag = useDisplay && _disableLineWeights;
		nint num = (flag ? AcquirePage(index) : PdfiumNative.FPDF_LoadPage(_doc, index));
		if (num == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			return RenderRegionInkWithMatrixOnPage(index, num, dpi, viewRotation, dpiScale, dipX, dipY, dipW, dipH, out outW, out outH);
		}
		finally
		{
			if (!flag)
			{
				ReleasePage(num);
			}
		}
	}

	public void RenderRegions(int index, double dpi, IReadOnlyList<(double SrcX, double SrcY, double SrcW, double SrcH)> regions, Func<int, RenderedBitmap, bool> onRendered, bool transparentBackground = false, Action<double>? onLoaded = null, bool showExternalAnnotations = false)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		nint num = AcquireRenderPage(index, showExternalAnnotations);
		stopwatch.Stop();
		onLoaded?.Invoke(stopwatch.Elapsed.TotalMilliseconds);
		if (num == IntPtr.Zero)
		{
			return;
		}
		using var annotationMask = BeginReaderAnnotationRender(index, ref num, showExternalAnnotations, out int flags);
		for (int i = 0; i < regions.Count; i++)
		{
			(double, double, double, double) tuple = regions[i];
			RenderedBitmap arg = RenderRegionOnPageCore(index, num, dpi, tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, transparentBackground, flags);
			if (arg.Pixels != null && arg.Width > 0 && arg.Height > 0 && !onRendered(i, arg))
			{
				break;
			}
		}
	}

	public RenderedBitmap RenderRegionWithMatrix(int index, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH)
	{
		nint num = AcquirePage(index);
		if (num == IntPtr.Zero)
		{
			return default;
		}
		return RenderRegionWithMatrixOnPage(index, num, dpi, viewRotation, dpiScale, dipX, dipY, dipW, dipH);
	}

	public void RenderRegionsWithMatrix(int index, double dpi, int viewRotation, double dpiScale, IReadOnlyList<(double DipX, double DipY, double DipW, double DipH)> regions, Func<int, RenderedBitmap, bool> onRendered, Action<double>? onLoaded = null, bool showExternalAnnotations = false)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		nint num = AcquireRenderPage(index, showExternalAnnotations);
		stopwatch.Stop();
		onLoaded?.Invoke(stopwatch.Elapsed.TotalMilliseconds);
		if (num == IntPtr.Zero)
		{
			return;
		}
		using var annotationMask = BeginReaderAnnotationRender(index, ref num, showExternalAnnotations, out int flags);
		for (int i = 0; i < regions.Count; i++)
		{
			(double, double, double, double) tuple = regions[i];
			RenderedBitmap arg = RenderRegionWithMatrixOnPageCore(index, num, dpi, viewRotation, dpiScale,
				tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, flags, indexed: false, null);
			if (arg.Pixels != null && arg.Width > 0 && arg.Height > 0 && !onRendered(i, arg))
			{
				break;
			}
		}
	}

	private bool ComputeTileMatrixGeom(int index, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH, out int tileW, out int tileH, out PdfiumNative.FS_MATRIX matrix, out PdfiumNative.FS_RECTF clip)
	{
		tileW = 0;
		tileH = 0;
		matrix = default;
		clip = default;
		if (!IsFinite(dipX, dipY, dipW, dipH, dpi, dpiScale) || dipW <= 0.0 || dipH <= 0.0 || dpiScale <= 0.0)
		{
			return false;
		}
		double num = _pageW[index];
		double num2 = _pageH[index];
		double num3 = dpi / 72.0;
		float a;
		float b;
		float c;
		float d;
		float num4;
		float num5;
		switch ((viewRotation % 360 + 360) % 360)
		{
		case 90:
			a = 0f;
			b = (float)num3;
			c = 0f - (float)num3;
			d = 0f;
			num4 = (float)(num3 * num2);
			num5 = 0f;
			break;
		case 180:
			a = 0f - (float)num3;
			b = 0f;
			c = 0f;
			d = 0f - (float)num3;
			num4 = (float)(num3 * num);
			num5 = (float)(num3 * num2);
			break;
		case 270:
			a = 0f;
			b = 0f - (float)num3;
			c = (float)num3;
			d = 0f;
			num4 = 0f;
			num5 = (float)(num3 * num);
			break;
		default:
			a = (float)num3;
			b = 0f;
			c = 0f;
			d = (float)num3;
			num4 = 0f;
			num5 = 0f;
			break;
		}
		double num6 = dipX * dpiScale;
		double num7 = dipY * dpiScale;
		tileW = Math.Max(1, (int)Math.Ceiling(dipW * dpiScale));
		tileH = Math.Max(1, (int)Math.Ceiling(dipH * dpiScale));
		matrix = new PdfiumNative.FS_MATRIX
		{
			a = a,
			b = b,
			c = c,
			d = d,
			e = num4 - (float)num6,
			f = num5 - (float)num7
		};
		clip = new PdfiumNative.FS_RECTF
		{
			left = 0f,
			top = 0f,
			right = tileW,
			bottom = tileH
		};
		if (!IsFinite(tileW, tileH, matrix.e, matrix.f) || tileW <= 0 || tileH <= 0)
		{
			return false;
		}
		return true;
	}

	public RenderedBitmap RenderRegionWithMatrixOnPage(int index, nint page, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH)
	{
		return RenderRegionWithMatrixOnPageCore(index, page, dpi, viewRotation, dpiScale, dipX, dipY, dipW, dipH,
			PdfiumNative.RenderFlags, indexed: false, null);
	}

	private RenderedBitmap RenderRegionWithMatrixOnPageCore(int index, nint page, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH, int flags, bool indexed, Action<PdfRenderIndexStatistics>? onStatistics, CancellationToken cancellationToken = default, double reviewAngle = 0)
	{
		if (!ComputeTileMatrixGeom(index, dpi, viewRotation, dpiScale, dipX, dipY, dipW, dipH, out var tileW, out var tileH, out var matrix, out var clip))
		{
			return default;
		}
		if (reviewAngle != 0)
		{
			// The review origin is already the transformed top-left corner.
			var (sin,cos) = Math.SinCos(reviewAngle);
			matrix.a = matrix.d = (float)(cos * dpi / 72);
			matrix.b = (float)(sin * dpi / 72);
			matrix.c = -matrix.b;
		}
		nint num = PdfiumNative.FPDFBitmap_CreateEx(tileW, tileH, 4, IntPtr.Zero, 0);
		if (num == IntPtr.Zero)
		{
			return default;
		}
		try
		{
			PdfiumNative.FPDFBitmap_FillRect(num, 0, 0, tileW, tileH, uint.MaxValue);
			if (indexed)
			{
				if (!RenderBitmapWithSpatialIndex(num, page, ref matrix, ref clip, flags, onStatistics, cancellationToken))
				{
					return default;
				}
			}
			else
			{
				PdfiumNative.FPDF_RenderPageBitmapWithMatrix(num, page, ref matrix, ref clip, flags);
			}
			if (reviewAngle == 0)
				DrawFormFieldsWithMatrix(index, page, num, dpi, viewRotation, dpiScale, dipX, dipY, PdfiumNative.RenderFlags);
			else if (_formEnvironment != IntPtr.Zero)
			{
				// FFL accepts quarter turns only. Its origin is the bounding box
				// corner, whereas the review matrix maps the original page corner.
				int turn = (int)Math.Round(reviewAngle/(Math.PI/2));
				if (Math.Abs(reviewAngle-turn*(Math.PI/2)) < 1e-9)
				{
					double w = _pageW[index]*dpi/72, h = _pageH[index]*dpi/72;
					int quarter = (turn+4)%4;
					DrawFormFieldsWithMatrix(index,page,num,dpi,quarter*90,1,
						dipX+(quarter==1?h:quarter==2?w:0),dipY+(quarter==2?h:quarter==3?w:0),PdfiumNative.RenderFlags);
				}
			}
			nint source = PdfiumNative.FPDFBitmap_GetBuffer(num);
			byte[] array = new byte[tileW * tileH * 4];
			Marshal.Copy(source, array, 0, array.Length);
			return new RenderedBitmap(tileW, tileH, dpi, dpi, array);
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
	}

	public byte[]? RenderRegionInkWithMatrixOnPage(int index, nint page, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, double dipW, double dipH, out int outW, out int outH)
	{
		outW = 0;
		outH = 0;
		if (!ComputeTileMatrixGeom(index, dpi, viewRotation, dpiScale, dipX, dipY, dipW, dipH, out var tileW, out var tileH, out var matrix, out var clip))
		{
			return null;
		}
		nint num = PdfiumNative.FPDFBitmap_CreateEx(tileW, tileH, 1, IntPtr.Zero, 0);
		if (num == IntPtr.Zero)
		{
			return null;
		}
		int num2;
		byte[] array;
		try
		{
			PdfiumNative.FPDFBitmap_FillRect(num, 0, 0, tileW, tileH, uint.MaxValue);
			PdfiumNative.FPDF_RenderPageBitmapWithMatrix(num, page, ref matrix, ref clip, PdfiumNative.RenderFlags);
			DrawFormFieldsWithMatrix(index, page, num, dpi, viewRotation, dpiScale, dipX, dipY, PdfiumNative.RenderFlags);
			nint source = PdfiumNative.FPDFBitmap_GetBuffer(num);
			num2 = PdfiumNative.FPDFBitmap_GetStride(num);
			array = new byte[checked(num2 * tileH)];
			Marshal.Copy(source, array, 0, array.Length);
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
		byte[] array2 = new byte[tileW * tileH];
		for (int i = 0; i < tileH; i++)
		{
			int num3 = i * num2;
			int num4 = i * tileW;
			for (int j = 0; j < tileW; j++)
			{
				array2[num4 + j] = (byte)(255 - array[num3 + j]);
			}
		}
		outW = tileW;
		outH = tileH;
		return array2;
	}

	private bool ComputeRegionGeom(int index, double dpi, double srcX, double srcY, double srcW, double srcH, out int w, out int h, out int pageWpx, out int pageHpx, out int startX, out int startY, out double effDpi)
	{
		w = 0;
		h = 0;
		pageWpx = 0;
		pageHpx = 0;
		startX = 0;
		startY = 0;
		effDpi = dpi;
		if (!IsFinite(srcX, srcY, srcW, srcH, dpi) || srcW <= 0.0 || srcH <= 0.0 || srcX < 0.0 - _pageW[index] || srcY < 0.0 - _pageH[index] || srcX > _pageW[index] || srcY > _pageH[index])
		{
			return false;
		}
		w = Math.Max(1, (int)Math.Ceiling(srcW / 72.0 * dpi));
		h = Math.Max(1, (int)Math.Ceiling(srcH / 72.0 * dpi));
		effDpi = dpi;
		if (w > 8192 || h > 8192)
		{
			double num = Math.Min(8192.0 / (double)w, 8192.0 / (double)h);
			w = (int)((double)w * num);
			h = (int)((double)h * num);
			effDpi *= num;
		}
		pageWpx = (int)Math.Ceiling(_pageW[index] / 72.0 * effDpi);
		pageHpx = (int)Math.Ceiling(_pageH[index] / 72.0 * effDpi);
		startX = -(int)(srcX / 72.0 * effDpi);
		startY = (int)((srcY + srcH - _pageH[index]) / 72.0 * effDpi);
		if (!IsFinite(w, h, pageWpx, pageHpx, startX, startY) || w <= 0 || h <= 0 || pageWpx <= 0 || pageHpx <= 0 || Math.Abs(startX) > 16777216 || Math.Abs(startY) > 16777216)
		{
			return false;
		}
		return true;
	}

	public RenderedBitmap RenderRegionOnPage(int index, nint page, double dpi, double srcX, double srcY, double srcW, double srcH, bool transparentBackground = false)
		=> RenderRegionOnPageCore(index, page, dpi, srcX, srcY, srcW, srcH, transparentBackground, PdfiumNative.RenderFlags);

	private RenderedBitmap RenderRegionOnPageCore(int index, nint page, double dpi, double srcX, double srcY, double srcW, double srcH, bool transparentBackground, int flags)
	{
		if (!ComputeRegionGeom(index, dpi, srcX, srcY, srcW, srcH, out var w, out var h, out var pageWpx, out var pageHpx, out var startX, out var startY, out var effDpi))
		{
			return default;
		}
		nint num = PdfiumNative.FPDFBitmap_CreateEx(w, h, 4, IntPtr.Zero, 0);
		if (num == IntPtr.Zero)
		{
			return default;
		}
		try
		{
			PdfiumNative.FPDFBitmap_FillRect(num, 0, 0, w, h, (!transparentBackground) ? uint.MaxValue : 0u);
			PdfiumNative.FPDF_RenderPageBitmap(num, page, startX, startY, pageWpx, pageHpx, 0, flags);
			DrawFormFields(page, num, startX, startY, pageWpx, pageHpx, 0, PdfiumNative.RenderFlags);
			nint source = PdfiumNative.FPDFBitmap_GetBuffer(num);
			byte[] array = new byte[w * h * 4];
			Marshal.Copy(source, array, 0, array.Length);
			return new RenderedBitmap(w, h, effDpi, effDpi, array);
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
	}

	public byte[]? RenderRegionInkOnPage(int index, nint page, double dpi, double srcX, double srcY, double srcW, double srcH, out int outW, out int outH)
	{
		outW = 0;
		outH = 0;
		if (!ComputeRegionGeom(index, dpi, srcX, srcY, srcW, srcH, out var w, out var h, out var pageWpx, out var pageHpx, out var startX, out var startY, out var _))
		{
			return null;
		}
		nint num = PdfiumNative.FPDFBitmap_CreateEx(w, h, 1, IntPtr.Zero, 0);
		if (num == IntPtr.Zero)
		{
			return null;
		}
		int num2;
		byte[] array;
		try
		{
			PdfiumNative.FPDFBitmap_FillRect(num, 0, 0, w, h, uint.MaxValue);
			PdfiumNative.FPDF_RenderPageBitmap(num, page, startX, startY, pageWpx, pageHpx, 0, PdfiumNative.RenderFlags);
			DrawFormFields(page, num, startX, startY, pageWpx, pageHpx, 0, PdfiumNative.RenderFlags);
			nint source = PdfiumNative.FPDFBitmap_GetBuffer(num);
			num2 = PdfiumNative.FPDFBitmap_GetStride(num);
			array = new byte[checked(num2 * h)];
			Marshal.Copy(source, array, 0, array.Length);
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
		byte[] array2 = new byte[w * h];
		for (int i = 0; i < h; i++)
		{
			int num3 = i * num2;
			int num4 = i * w;
			for (int j = 0; j < w; j++)
			{
				array2[num4 + j] = (byte)(255 - array[num3 + j]);
			}
		}
		outW = w;
		outH = h;
		return array2;
	}

	private static bool IsFinite(params double[] vals)
	{
		foreach (double d in vals)
		{
			if (double.IsNaN(d) || double.IsInfinity(d))
			{
				return false;
			}
		}
		return true;
	}

	public RenderedBitmap RenderThumbnail(int index, int maxWidth = 130) =>
		RenderThumbnail(index, maxWidth, null, showAnnotations: true);

	public RenderedBitmap RenderThumbnail(int index, int maxWidth, bool showAnnotations) =>
		RenderThumbnail(index, maxWidth, null, showAnnotations);

	// The page load itself is synchronous. A foreground request can interrupt
	// the subsequent preview raster without publishing a partial thumbnail.
	public RenderedBitmap RenderThumbnailInteractive(int index, int maxWidth, Func<bool> shouldYield, bool showAnnotations = true) =>
		RenderThumbnail(index, maxWidth, shouldYield, showAnnotations);

	private RenderedBitmap RenderThumbnail(int index, int maxWidth, Func<bool>? shouldYield, bool showAnnotations)
	{
		if (shouldYield?.Invoke() == true)
			return default;
		double pageWidth = _pageW[index];
		double pageHeight = _pageH[index];
		int height = Math.Max(1, (int)Math.Round(maxWidth * pageHeight / pageWidth));
		double pixelsPerPoint = maxWidth / (pageWidth / 72.0);
		if (showAnnotations && shouldYield != null && TryRenderDenseThumbnail(index, maxWidth, height, shouldYield, out var thumbnail))
			return thumbnail == null ? default : new RenderedBitmap(maxWidth, height, pixelsPerPoint, pixelsPerPoint, thumbnail);
		nint page = LoadRenderPage(_doc, index, default, shouldYield);
		if (page == IntPtr.Zero)
		{
			return default;
		}
		try
		{
			if (shouldYield != null)
			{
				if (shouldYield())
					return default;
				byte[]? pixels = RasterExport.RenderInteractivePreview(this, page, maxWidth, height, 0, shouldYield, showAnnotations);
				return pixels == null ? default : new RenderedBitmap(maxWidth, height, pixelsPerPoint, pixelsPerPoint, pixels);
			}

			nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(maxWidth, height, 4, IntPtr.Zero, 0);
			if (bitmap == IntPtr.Zero)
			{
				return default;
			}
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, maxWidth, height, uint.MaxValue);
				PdfiumNative.FPDF_RenderPageBitmap(bitmap, page, 0, 0, maxWidth, height, 0, PdfiumNative.RenderFlags | (showAnnotations ? PdfiumNative.FPDF_RENDER_ANNOT : 0));
				DrawFormFields(page, bitmap, 0, 0, maxWidth, height, 0, PdfiumNative.RenderFlags);
				nint source = PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
				byte[] pixels = new byte[maxWidth * height * 4];
				Marshal.Copy(source, pixels, 0, pixels.Length);
				return new RenderedBitmap(maxWidth, height, pixelsPerPoint, pixelsPerPoint, pixels);
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(bitmap);
			}
		}
		finally
		{
			ReleasePage(page);
		}
	}

	public string GetText(int index)
	{
		nint page = PdfiumNative.FPDF_LoadPage(_doc, index);
		nint text_page = PdfiumNative.FPDFText_LoadPage(page);
		try
		{
			int num = PdfiumNative.FPDFText_CountChars(text_page);
			if (num <= 0)
			{
				return string.Empty;
			}
			byte[] array = new byte[(num + 1) * 2];
			int num2 = PdfiumNative.FPDFText_GetText(text_page, 0, num, array);
			return Encoding.Unicode.GetString(array, 0, num2 * 2);
		}
		finally
		{
			PdfiumNative.FPDFText_ClosePage(text_page);
			ReleasePage(page);
		}
	}

	public IReadOnlyList<PdfRect> GetRangeRects(int index, int start, int length, double zoom, int rotation)
	{
		List<PdfRect> list = new List<PdfRect>();
		double num = 96.0 * zoom / 72.0;
		double item = GetMediaBox(index).Height;
		nint page = PdfiumNative.FPDF_LoadPage(_doc, index);
		nint text_page = PdfiumNative.FPDFText_LoadPage(page);
		try
		{
			int num2 = PdfiumNative.FPDFText_CountChars(text_page);
			for (int i = start; i < start + length; i++)
			{
				if (i >= 0 && i < num2)
				{
					PdfiumNative.FPDFText_GetCharBox(text_page, i, out var left, out var right, out var bottom, out var top);
					double val = left * num;
					double val2 = right * num;
					double val3 = (item - top) * num;
					double val4 = (item - bottom) * num;
					double num3 = Math.Min(val, val2);
					double num4 = Math.Max(val, val2);
					double num5 = Math.Min(val3, val4);
					double num6 = Math.Max(val3, val4);
					list.Add(new PdfRect(num3, num5, num4 - num3, num6 - num5));
				}
			}
			return list;
		}
		finally
		{
			PdfiumNative.FPDFText_ClosePage(text_page);
			ReleasePage(page);
		}
	}

	public IReadOnlyList<(int Page, int Index, int Length)> Find(string term)
	{
		List<(int, int, int)> list = new List<(int, int, int)>();
		if (string.IsNullOrEmpty(term))
		{
			return list;
		}
		for (int i = 0; i < PageCount; i++)
		{
			nint page = PdfiumNative.FPDF_LoadPage(_doc, i);
			nint text_page = PdfiumNative.FPDFText_LoadPage(page);
			try
			{
				nint handle = PdfiumNative.FPDFText_FindStart(text_page, term, 0u, 0);
				while (PdfiumNative.FPDFText_FindNext(handle) != 0)
				{
					int item = PdfiumNative.FPDFText_GetSchResultIndex(handle);
					int item2 = PdfiumNative.FPDFText_GetSchCount(handle);
					list.Add((i, item, item2));
				}
				PdfiumNative.FPDFText_FindClose(handle);
			}
			finally
			{
				PdfiumNative.FPDFText_ClosePage(text_page);
				ReleasePage(page);
			}
		}
		return list;
	}

	public List<PdfBookmark> GetBookmarksTree()
	{
		List<PdfBookmark> list = new List<PdfBookmark>();
		if (_doc == IntPtr.Zero)
		{
			return list;
		}
		nint num = PdfiumNative.FPDFBookmark_GetFirstChild(_doc, IntPtr.Zero);
		if (num == IntPtr.Zero)
		{
			return list;
		}
		nint context = PdfiumNative.FPDFBookmark_OpenPayloadContext(_doc);
		if (context == IntPtr.Zero)
		{
			throw new IOException("文档共享对象图过大或无效，无法安全载入可编辑书签。");
		}
		try
		{
			HashSet<nint> visited = new HashSet<nint>();
			long payloadBytes = 0L;
			BookmarkRootPayload rootPayload = BookmarkObjects.ReadRootMetadata(context);
			payloadBytes = rootPayload.Data.Length;
			foreach (OutlineItem item in ReadLevel(num, 0))
			{
				list.Add((PdfBookmark)item);
			}
			return list;
			List<OutlineItem> ReadLevel(nint bm, int depth)
			{
				List<OutlineItem> list2 = new List<OutlineItem>();
				while (bm != IntPtr.Zero)
				{
					if (depth > 128 || visited.Count >= 10000 || !visited.Add(bm))
					{
						throw new IOException("书签树含循环、超深层级或超过 10000 项，已停止读取。");
					}
					PdfBookmark pdfBookmark = new PdfBookmark
					{
						Title = GetBookmarkTitle(bm),
						RootPayload = rootPayload
					};
					BookmarkObjects.ReadMetadata(_doc, context, bm, pdfBookmark);
					payloadBytes += pdfBookmark.Payload.Data.Length;
					if (payloadBytes > 67108864)
					{
						throw new IOException("书签对象数据总量超过 64 MiB，已停止载入可编辑书签。");
					}
					pdfBookmark.Children = ReadLevel(PdfiumNative.FPDFBookmark_GetFirstChild(_doc, bm), depth + 1);
					list2.Add(pdfBookmark);
					bm = PdfiumNative.FPDFBookmark_GetNextSibling(_doc, bm);
				}
				return list2;
			}
		}
		finally
		{
			PdfiumNative.FPDFBookmark_ClosePayloadContext(context);
		}
	}

	private static string GetBookmarkTitle(nint bookmark)
	{
		uint num = PdfiumNative.FPDFBookmark_GetTitle(bookmark, IntPtr.Zero, 0u);
		if (num <= 2)
		{
			return "";
		}
		if (num > 1048576 || num % 2 != 0)
		{
			throw new IOException("书签标题长度无效或超过 1 MiB。");
		}
		byte[] array = new byte[num];
		GCHandle gCHandle = GCHandle.Alloc(array, GCHandleType.Pinned);
		try
		{
			if (PdfiumNative.FPDFBookmark_GetTitle(bookmark, gCHandle.AddrOfPinnedObject(), num) != num)
			{
				throw new IOException("书签标题读取不完整。");
			}
		}
		finally
		{
			gCHandle.Free();
		}
		return Encoding.Unicode.GetString(array, 0, (int)(num - 2));
	}

	private static void DiagSafe(string tag, string msg)
	{
		try
		{
			File.AppendAllText(Path.Combine(Path.GetTempPath(), "LYPDF_diag.log"), $"[{DateTime.Now:HH:mm:ss}] {tag}: {msg}\n");
		}
		catch
		{
		}
	}

	public string GetPageLabel(int index)
	{
		if (_doc == IntPtr.Zero || index < 0 || index >= _pageLabels.Length)
		{
			return "";
		}
		return _pageLabels[index];
	}

	private string ReadPageLabelNative(int index)
	{
		if (_doc == IntPtr.Zero)
		{
			return "";
		}
		uint num = PdfiumNative.FPDF_GetPageLabel(_doc, index, IntPtr.Zero, 0u);
		if (num <= 2 || num > 67108864)
		{
			return "";
		}
		byte[] array = new byte[num];
		GCHandle gCHandle = GCHandle.Alloc(array, GCHandleType.Pinned);
		try
		{
			PdfiumNative.FPDF_GetPageLabel(_doc, index, gCHandle.AddrOfPinnedObject(), (uint)array.Length);
		}
		finally
		{
			gCHandle.Free();
		}
		int num2 = (int)(num / 2 - 1);
		if (num2 < 0)
		{
			num2 = 0;
		}
		return Encoding.Unicode.GetString(array, 0, num2 * 2);
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			ReleasePageCache();
			if (_doc != IntPtr.Zero)
			{
				_thinDisplayDocument?.Dispose();
				_thinDisplayDocument = null;
				DisposeFormRendering();
				PdfSignatureProtection.Unregister(_doc);
				PdfiumNative.FPDF_CloseDocument(_doc);
				GC.KeepAlive(Interlocked.Exchange(ref _textStreamRead, null));
				_doc = IntPtr.Zero;
			}
			UsesNativeMappedStreams = false;
			Interlocked.Exchange(ref _input, null)?.Dispose();
		}
	}

	private void InitializeReadOnlyFormRendering()
	{
		// Assembled drawings can retain signed widgets without /AcroForm.
		// The read-only page view then paints their own /AP, just as for registered fields.
		if (HasSignatures || PdfiumNative.FPDF_GetFormType(_doc) != 0)
		{
			PdfiumNative.FPDF_FORMFILLINFO structure = new PdfiumNative.FPDF_FORMFILLINFO
			{
				version = 2,
				xfa_disabled = 1
			};
			_formInfo = Marshal.AllocHGlobal(Marshal.SizeOf<PdfiumNative.FPDF_FORMFILLINFO>());
			Marshal.StructureToPtr(structure, _formInfo, fDeleteOld: false);
			_formEnvironment = PdfiumNative.FPDFDOC_InitFormFillEnvironment(_doc, _formInfo);
			if (_formEnvironment == IntPtr.Zero)
			{
				Marshal.FreeHGlobal(_formInfo);
				_formInfo = IntPtr.Zero;
			}
		}
	}

	public void DrawFormFields(nint page, nint bitmap, int startX, int startY, int width, int height, int rotationQuarterTurns, int flags)
	{
		if (_doc == IntPtr.Zero || page == IntPtr.Zero || bitmap == IntPtr.Zero || width <= 0 || height <= 0)
		{
			return;
		}
		if (!_formPages.TryGetValue(page, out var value))
		{
			value = ((page == _heldPage && _thinDisplayDocument != null) ? _thinDisplayDocument._formEnvironment : _formEnvironment);
			if (value == IntPtr.Zero)
			{
				return;
			}
			PdfiumNative.FORM_OnAfterLoadPage(page, value);
			_formPages.Add(page, value);
		}
		List<(nint, int)> list = new List<(nint, int)>();
		try
		{
			bool flag = (flags & 0x800) != 0;
			int num = PdfiumNative.FPDFPage_GetAnnotCount(page);
			for (int i = 0; i < num; i++)
			{
				nint num2 = PdfiumNative.FPDFPage_GetAnnot(page, i);
				if (num2 == IntPtr.Zero)
				{
					continue;
				}
				bool flag2 = false;
				try
				{
					if (PdfiumNative.FPDFAnnot_GetSubtype(num2) != 20)
					{
						continue;
					}
					int num3 = PdfiumNative.FPDFAnnot_GetFlags(num2);
					int num4;
					if ((num3 & 3) != 0 || (flag ? ((num3 & 4) == 0) : ((num3 & 0x20) != 0)))
					{
						num4 = num3 | 2;
					}
					else
					{
						num4 = (flag ? (num3 & -33) : num3);
					}
					if (num4 != num3)
					{
						if (PdfiumNative.FPDFAnnot_SetFlags(num2, num4) == 0)
						{
							throw new IOException("Cannot apply temporary PDF form visibility for rendering.");
						}
						list.Add((num2, num3));
						flag2 = true;
					}
				}
				finally
				{
					if (!flag2)
					{
						PdfiumNative.FPDFPage_CloseAnnot(num2);
					}
				}
			}
			PdfiumNative.FPDF_FFLDraw(value, bitmap, page, startX, startY, width, height, (rotationQuarterTurns % 4 + 4) % 4, flags & -2);
		}
		finally
		{
			bool flag3 = false;
			foreach (var item in list)
			{
				try
				{
					if (PdfiumNative.FPDFAnnot_SetFlags(item.Item1, item.Item2) == 0)
					{
						flag3 = true;
					}
				}
				finally
				{
					PdfiumNative.FPDFPage_CloseAnnot(item.Item1);
				}
			}
			if (flag3)
			{
				throw new IOException("Cannot restore temporary PDF form visibility after rendering.");
			}
		}
	}

	private void DrawFormFieldsWithMatrix(int index, nint page, nint bitmap, double dpi, int viewRotation, double dpiScale, double dipX, double dipY, int flags)
	{
		int num = (viewRotation % 360 + 360) % 360;
		if (num % 90 != 0)
		{
			num = 0;
		}
		bool flag = ((num == 90 || num == 270));
		bool flag2 = flag;
		double num2 = (flag2 ? _pageH[index] : _pageW[index]) * dpi / 72.0;
		double num3 = (flag2 ? _pageW[index] : _pageH[index]) * dpi / 72.0;
		if (double.IsFinite(num2) && double.IsFinite(num3) && !(num2 <= 0.0) && !(num3 <= 0.0) && !(num2 > 2147483647.0) && !(num3 > 2147483647.0))
		{
			int width = Math.Max(1, (int)Math.Round(num2));
			int height = Math.Max(1, (int)Math.Round(num3));
			DrawFormFields(page, bitmap, (int)Math.Round((0.0 - dipX) * dpiScale), (int)Math.Round((0.0 - dipY) * dpiScale), width, height, num / 90, flags);
		}
	}

	private void ReleasePage(nint page)
	{
		if (page != IntPtr.Zero)
		{
			if (_formPages.Remove(page, out var value))
			{
				PdfiumNative.FORM_OnBeforeClosePage(page, value);
			}
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	private void DisposeFormRendering()
	{
		foreach (KeyValuePair<nint, nint> formPage in _formPages)
		{
			PdfiumNative.FORM_OnBeforeClosePage(formPage.Key, formPage.Value);
		}
		_formPages.Clear();
		if (_formEnvironment != IntPtr.Zero)
		{
			PdfiumNative.FPDFDOC_ExitFormFillEnvironment(_formEnvironment);
			_formEnvironment = IntPtr.Zero;
		}
		if (_formInfo != IntPtr.Zero)
		{
			Marshal.FreeHGlobal(_formInfo);
			_formInfo = IntPtr.Zero;
		}
	}

	[DllImport("pdfium", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FPDF_RenderPageBitmapWithMatrixIndexed")]
	private static extern int RenderWithSpatialIndex(nint bitmap, nint page, ref PdfiumNative.FS_MATRIX matrix, ref PdfiumNative.FS_RECTF clipping, int flags, ulong revision, ref NativeRenderIndexStats statistics);

	[StructLayout(LayoutKind.Sequential)]
	private struct NativeRenderPause
	{
		public int Version;
		public nint Callback;
		public nint User;
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int CheckRenderPause(ref NativeRenderPause pause);

	private static readonly CheckRenderPause RenderPauseCallback = static (ref NativeRenderPause pause) =>
		((CancellationToken)GCHandle.FromIntPtr(pause.User).Target!).IsCancellationRequested ? 1 : 0;

	[DllImport("pdfium", EntryPoint = "FPDF_RenderPageBitmapWithMatrixIndexedCancelable")]
	private static extern int RenderWithCancelableSpatialIndex(nint bitmap, nint page, ref PdfiumNative.FS_MATRIX matrix, ref PdfiumNative.FS_RECTF clipping, int flags, ulong revision, ref NativeRenderIndexStats statistics, ref NativeRenderPause pause);

	private static int? TryRenderWithCancelableSpatialIndex(nint bitmap, nint page, ref PdfiumNative.FS_MATRIX matrix, ref PdfiumNative.FS_RECTF clipping, int flags, ulong revision, ref NativeRenderIndexStats statistics, CancellationToken cancellationToken)
	{
		if (!cancellationToken.CanBeCanceled || _cancelableRenderIndexEntryPointMissing)
		{
			return null;
		}
		var handle = GCHandle.Alloc(cancellationToken);
		try
		{
			var pause = new NativeRenderPause
			{
				Version = 1,
				Callback = Marshal.GetFunctionPointerForDelegate(RenderPauseCallback),
				User = GCHandle.ToIntPtr(handle)
			};
			return RenderWithCancelableSpatialIndex(bitmap, page, ref matrix, ref clipping, flags, revision, ref statistics, ref pause);
		}
		catch (EntryPointNotFoundException)
		{
			_cancelableRenderIndexEntryPointMissing = true;
			return null;
		}
		finally
		{
			handle.Free();
		}
	}

	public void RenderRegionsWithMatrixIndexed(int index, double dpi, int viewRotation, double dpiScale, IReadOnlyList<(double DipX, double DipY, double DipW, double DipH)> regions, Func<int, RenderedBitmap, bool> onRendered, Action<PdfRenderIndexStatistics>? onStatistics = null)
	{
		RenderRegionsWithMatrixIndexed(index, dpi, viewRotation, dpiScale, regions, onRendered, onStatistics, default);
	}

	public void RenderRegionsWithMatrixIndexed(int index, double dpi, int viewRotation, double dpiScale, IReadOnlyList<(double DipX, double DipY, double DipW, double DipH)> regions, Func<int, RenderedBitmap, bool> onRendered, Action<PdfRenderIndexStatistics>? onStatistics, CancellationToken cancellationToken, bool showExternalAnnotations = false)
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		if (cancellationToken.IsCancellationRequested)
		{
			return;
		}
		nint num = AcquireRenderPage(index, showExternalAnnotations, cancellationToken);
		if (num == IntPtr.Zero || cancellationToken.IsCancellationRequested)
		{
			return;
		}
		using var annotationMask = BeginReaderAnnotationRender(index, ref num, showExternalAnnotations, out int flags);
		for (int i = 0; i < regions.Count && !cancellationToken.IsCancellationRequested; i++)
		{
			(double, double, double, double) tuple = regions[i];
			RenderedBitmap arg = RenderRegionWithMatrixOnPageCore(index, num, dpi, viewRotation, dpiScale,
				tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, flags, indexed: true, onStatistics, cancellationToken);
			if (!cancellationToken.IsCancellationRequested && arg.Pixels != null && arg.Width > 0 && arg.Height > 0 && !onRendered(i, arg))
			{
				break;
			}
		}
	}

	private bool RenderBitmapWithSpatialIndex(nint bitmap, nint page, ref PdfiumNative.FS_MATRIX matrix, ref PdfiumNative.FS_RECTF clipping, int flags, Action<PdfRenderIndexStatistics>? onStatistics, CancellationToken cancellationToken)
	{
		ulong num = (uint)ContentVersion;
		if (cancellationToken.IsCancellationRequested)
		{
			return false;
		}
		if (!_renderIndexEntryPointMissing)
		{
			if (Marshal.SizeOf<NativeRenderIndexStats>() != 112)
			{
				throw new InvalidOperationException("Native render index statistics layout differs.");
			}
			NativeRenderIndexStats statistics = new NativeRenderIndexStats
			{
				StructSize = 112u,
				Version = 1u
			};
			int? num2 = null;
			try
			{
				num2 = TryRenderWithCancelableSpatialIndex(bitmap, page, ref matrix, ref clipping, flags, num, ref statistics, cancellationToken)
					?? RenderWithSpatialIndex(bitmap, page, ref matrix, ref clipping, flags, num, ref statistics);
			}
			catch (EntryPointNotFoundException)
			{
				_renderIndexEntryPointMissing = true;
			}
			if (num2.HasValue)
			{
				if (num2.Value == 2 || cancellationToken.IsCancellationRequested)
				{
					return false;
				}
				if (num2.Value != 1)
				{
					throw new InvalidOperationException("Native render index request was rejected.");
				}
				if (statistics.StructSize != 112 || statistics.Version != 1 || statistics.Revision != num || statistics.IndexUsed > 1 || statistics.Built > 1 || statistics.CacheHit > 1 || statistics.FallbackReason > 11 || statistics.CandidateObjects > statistics.TotalObjects || statistics.SkippedObjects > statistics.TotalObjects || (statistics.IndexUsed == 1 && statistics.CandidateObjects + statistics.SkippedObjects != statistics.TotalObjects) || statistics.IndexBytes > 16777216 || !double.IsFinite(statistics.BuildMs) || !double.IsFinite(statistics.QueryMs) || statistics.BuildMs < 0.0 || statistics.QueryMs < 0.0)
				{
					throw new InvalidOperationException("Invalid native render index statistics.");
				}
				onStatistics?.Invoke(new PdfRenderIndexStatistics(NativeApiAvailable: true, statistics.IndexUsed != 0, statistics.Built != 0, statistics.CacheHit != 0, statistics.FallbackReason, statistics.Revision, statistics.TotalObjects, statistics.CandidateObjects, statistics.BboxTests, statistics.RenderedObjects, statistics.NodesVisited, statistics.IndexBytes, statistics.LeafCount, statistics.SkippedObjects, statistics.BuildMs, statistics.QueryMs));
				return true;
			}
		}
		PdfiumNative.FPDF_RenderPageBitmapWithMatrix(bitmap, page, ref matrix, ref clipping, flags);
		if (cancellationToken.IsCancellationRequested)
		{
			return false;
		}
		onStatistics?.Invoke(new PdfRenderIndexStatistics(NativeApiAvailable: false, IndexUsed: false, Built: false, CacheHit: false, 100u, num, 0uL, 0uL, 0uL, 0uL, 0uL, 0uL, 0uL, 0uL, 0.0, 0.0));
		return true;
	}

	[DllImport("pdfium", EntryPoint = "FPDFAnnot_GetFormFieldType")]
	private static extern int SignatureFieldType(nint form, nint annotation);

	[DllImport("pdfium", EntryPoint = "FPDFAnnot_GetFormFieldName")]
	private static extern uint SignatureFieldName(nint form, nint annotation, [Out] byte[]? buffer, uint length);

	[DllImport("pdfium", EntryPoint = "FPDFAnnot_GetFlags")]
	private static extern int SignatureAnnotationFlags(nint annotation);

	public PdfSignatureInventory ReadSignatureInventory()
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		if (SignatureCount > 256)
		{
			throw new PdfSignatureReadBudgetException();
		}
		List<PdfSignatureData> list = new List<PdfSignatureData>();
		long capturedBytes = 0L;
		// The caller holds PdfiumGate throughout. Borrowed handles never leave this read.
		var signatures = new nint[256];
		int num = PdfiumNative.FPDF_GetLypdfSignatureObjects(DocPtr, signatures, signatures.Length);
		if (num < 0)
			throw new InvalidDataException("Cannot enumerate certificate signatures.");
		if (num > signatures.Length)
			throw new PdfSignatureReadBudgetException();
		if (num != SignatureCount)
			throw new InvalidDataException("Certificate signature inventory changed.");
		for (int i = 0; i < num; i++)
		{
			nint signature = signatures[i];
			if (signature == IntPtr.Zero)
			{
				throw new InvalidDataException("Cannot read a certificate signature dictionary.");
			}
			uint num2 = PdfiumNative.FPDFSignatureObj_GetByteRange(signature, null, 0u);
			uint num3 = PdfiumNative.FPDFSignatureObj_GetContents(signature, null, 0u);
			if (num2 != 0 || num3 != 0)
			{
				if (num2 > 1024)
				{
					throw new InvalidDataException("Certificate signature ByteRange is too large.");
				}
				int[] array = new int[num2];
				if (num2 != 0 && PdfiumNative.FPDFSignatureObj_GetByteRange(signature, array, num2) != num2)
				{
					throw new InvalidDataException("Cannot read certificate signature ByteRange.");
				}
				list.Add(new PdfSignatureData(list.Count, Read((byte[]? b, uint n) => PdfiumNative.FPDFSignatureObj_GetContents(signature, b, n), 16777216), array, Encoding.ASCII.GetString(Read((byte[]? b, uint n) => PdfiumNative.FPDFSignatureObj_GetSubFilter(signature, b, n))).TrimEnd('\0'), Encoding.Unicode.GetString(Read((byte[]? b, uint n) => PdfiumNative.FPDFSignatureObj_GetReason(signature, b, n))).TrimEnd('\0'), Encoding.ASCII.GetString(Read((byte[]? b, uint n) => PdfiumNative.FPDFSignatureObj_GetTime(signature, b, n))).TrimEnd('\0'), PdfiumNative.FPDFSignatureObj_GetDocMDPPermission(signature)));
			}
		}
		List<PdfSignatureWidget> list2 = new List<PdfSignatureWidget>();
		if (ReadOnlyFormHandle != IntPtr.Zero)
		{
			for (int num4 = 0; num4 < PageCount; num4++)
			{
				nint num5 = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, num4);
				if (num5 == IntPtr.Zero)
				{
					continue;
				}
				try
				{
					if (!PdfPageBox.TryReadVisible(num5, out var bounds))
						continue;
					var (left, top) = (bounds.left, bounds.top);
					int num6 = PdfiumNative.FPDFPage_GetAnnotCount(num5);
					for (int num7 = 0; num7 < num6; num7++)
					{
						nint num8 = PdfiumNative.FPDFPage_GetAnnot(num5, num7);
						if (num8 == IntPtr.Zero)
						{
							continue;
						}
						try
						{
							if (PdfiumNative.FPDFAnnot_GetSubtype(num8) != 20 || SignatureFieldType(ReadOnlyFormHandle, num8) != 7)
							{
								continue;
							}
							uint num9 = SignatureFieldName(ReadOnlyFormHandle, num8, null, 0u);
							string fieldName = "";
							if (num9 != 0 && num9 <= 131072)
							{
								Reserve(num9);
								byte[] array2 = new byte[num9];
								if (SignatureFieldName(ReadOnlyFormHandle, num8, array2, num9) == num9)
								{
									fieldName = Encoding.Unicode.GetString(array2).TrimEnd('\0');
								}
							}
							if (PdfiumNative.FPDFAnnot_GetRect(num8, out var rect) != 0)
							{
								list2.Add(new PdfSignatureWidget(num4, num7, fieldName, rect.left - left, top - rect.top, rect.right - left, top - rect.bottom, (SignatureAnnotationFlags(num8) & 0x23) != 0));
							}
						}
						finally
						{
							PdfiumNative.FPDFPage_CloseAnnot(num8);
						}
					}
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(num5);
				}
			}
		}
		return new PdfSignatureInventory(list, list2);
		byte[] Read(Func<byte[]?, uint, uint> getter, int limit = 131072)
		{
			uint num10 = getter(null, 0u);
			if (num10 == 0)
			{
				return Array.Empty<byte>();
			}
			if (num10 > limit)
			{
				throw new PdfSignatureReadBudgetException();
			}
			Reserve(num10);
			byte[] array3 = new byte[num10];
			if (getter(array3, num10) != num10)
			{
				throw new InvalidDataException("Cannot read certificate signature metadata.");
			}
			return array3;
		}
		void Reserve(uint size)
		{
			capturedBytes += size;
			if (capturedBytes > 67108864)
			{
				throw new PdfSignatureReadBudgetException();
			}
		}
	}
}
