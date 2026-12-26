using System;
using System.Threading;
using PdfViewer.Cad;

namespace PdfViewer;

public sealed partial class PdfDocument
{
	private Lazy<VectorPlotDpi.Page?[]?>? _sourcePlotPages;
	private volatile bool _sourcePageOrderChanged;

	/// <summary>Infers the source plotter DPI for a physical page from its original content stream.</summary>
	/// <remarks>This uses an immutable input lease and can run outside the PDFium gate.</remarks>
	public int? GetSourceVectorDpi(int page)
	{
		using var input = Volatile.Read(ref _input)?.TryRetain();
		if ((uint)page >= (uint)PageCount || _sourcePageOrderChanged || input == null)
			return null;
		var source = input.Bytes;
		VectorPlotDpi.Page?[]? pages = LazyInitializer.EnsureInitialized(ref _sourcePlotPages,
			() => new Lazy<VectorPlotDpi.Page?[]?>(() => CadPdfPageUnits.ReadVectorPlotPages(source, PageCount))).Value;
		return pages?[page]?.ReadDpi(source);
	}
}
