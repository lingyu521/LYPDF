using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfViewer;

public static partial class PdfLinks
{
	private const int MaxUrlCodeUnits = MaxAddressBytes / sizeof(char);

	// Call through the PDFium gate. Text URLs stay separate from the editable PDF annotations.
	public static IReadOnlyList<PdfLinkAnnotation> ReadPageWithText(PdfDocument document, int pageIndex)
	{
		var annotations = ReadPage(document, pageIndex);
		var detected = ReadTextLinks(document, pageIndex);
		if (annotations.Count == 0)
		{
			return detected;
		}
		if (detected.Count == 0)
		{
			return annotations;
		}

		return annotations.Concat(detected.Where(link => !annotations.Any(annotation =>
			annotation.Target.Kind == PdfLinkKind.Uri &&
			TryUri(annotation.Target.Address, out var uri) && uri!.AbsoluteUri == link.Target.Address &&
			annotation.Contains(new PdfPoint(link.Area.X + link.Area.Width / 2, link.Area.Y + link.Area.Height / 2)))))
			.ToArray();
	}

	private static IReadOnlyList<PdfLinkAnnotation> ReadTextLinks(PdfDocument document, int pageIndex)
	{
		bool held = document.IsPageHandleHeld(pageIndex);
		nint page = held ? document.AcquirePage(pageIndex) : PdfiumNative.FPDF_LoadPage(document.DocPtr, pageIndex);
		if (page == 0)
		{
			return Array.Empty<PdfLinkAnnotation>();
		}
		nint text = 0;
		nint links = 0;
		try
		{
			if (!PdfiumNative.FPDF_GetPageBoundingBox(page, out var bounds))
			{
				return Array.Empty<PdfLinkAnnotation>();
			}
			text = PdfiumNative.FPDFText_LoadPage(page);
			links = text == 0 ? 0 : FPDFLink_LoadWebLinks(text);
			int count = links == 0 ? 0 : FPDFLink_CountWebLinks(links);
			if (count <= 0)
			{
				return Array.Empty<PdfLinkAnnotation>();
			}

			var result = new List<PdfLinkAnnotation>();
			int charCount = PdfiumNative.FPDFText_CountChars(text);
			var painted = new Dictionary<nint, bool>();
			for (int index = 0; index < count; index++)
			{
				int size = FPDFLink_GetURL(links, index, null, 0);
				if (size <= 1 || size > MaxUrlCodeUnits)
				{
					continue;
				}
				var buffer = new byte[size * sizeof(char)];
				if (FPDFLink_GetURL(links, index, buffer, size) != size ||
					!TryUri(Encoding.Unicode.GetString(buffer, 0, buffer.Length - sizeof(char)), out Uri? uri))
				{
					continue;
				}

				var visibleQuads = new List<PdfPoint[]>();
				double minX = double.PositiveInfinity;
				double minY = double.PositiveInfinity;
				double maxX = double.NegativeInfinity;
				double maxY = double.NegativeInfinity;
				if (FPDFLink_GetTextRange(links, index, out int start, out int length) != 0 &&
					start >= 0 && length > 0 && length <= MaxUrlCodeUnits && start <= charCount - length)
				{
					for (int glyph = start; glyph < start + length; glyph++)
					{
						if (PdfiumNative.FPDFText_GetCharBox(text, glyph, out double left, out double right,
							out double bottom, out double top) == 0)
						{
							continue;
						}
						double x0 = Math.Max(bounds.left, left) - bounds.left;
						double x1 = Math.Min(bounds.right, right) - bounds.left;
						double y0 = bounds.top - Math.Min(bounds.top, top);
						double y1 = bounds.top - Math.Max(bounds.bottom, bottom);
						if (!double.IsFinite(x0 + x1 + y0 + y1) || x0 >= x1 || y0 >= y1)
						{
							continue;
						}
						minX = Math.Min(minX, x0);
						minY = Math.Min(minY, y0);
						maxX = Math.Max(maxX, x1);
						maxY = Math.Max(maxY, y1);

						nint textObject = PdfiumNative.FPDFText_GetTextObject(text, glyph);
						if (!painted.TryGetValue(textObject, out bool isPainted))
						{
							isPainted = IsPaintedText(textObject);
							painted.Add(textObject, isPainted);
						}
						if (isPainted)
						{
							visibleQuads.Add([new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)]);
						}
					}
				}
				PdfRect area = minX < maxX && minY < maxY ? new(minX, minY, maxX - minX, maxY - minY) : default;
				result.Add(new(pageIndex, -1 - index, area, visibleQuads, new(PdfLinkKind.Uri, Address: uri!.AbsoluteUri),
					Visible: visibleQuads.Count != 0));
			}
			return result;
		}
		finally
		{
			if (links != 0)
			{
				FPDFLink_CloseWebLinks(links);
			}
			if (text != 0)
			{
				PdfiumNative.FPDFText_ClosePage(text);
			}
			if (!held)
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
	}

	private static bool IsPaintedText(nint textObject)
	{
		if (textObject == 0)
		{
			return false;
		}
		// Text rendering modes 3 and 7 paint nothing (invisible and clip-only).
		int mode = PdfiumNative.FPDFTextObj_GetTextRenderMode(textObject);
		bool fills = mode is 0 or 2 or 4 or 6;
		bool strokes = mode is 1 or 2 or 5 or 6;
		return (fills && PdfiumNative.FPDFPageObj_GetFillColor(textObject, out _, out _, out _, out uint fillAlpha) != 0 && fillAlpha > 0) ||
			(strokes && PdfiumNative.FPDFPageObj_GetStrokeColor(textObject, out _, out _, out _, out uint strokeAlpha) != 0 && strokeAlpha > 0);
	}

	[DllImport(Dll)]
	private static extern nint FPDFLink_LoadWebLinks(nint textPage);

	[DllImport(Dll)]
	private static extern int FPDFLink_CountWebLinks(nint links);

	[DllImport(Dll)]
	private static extern int FPDFLink_GetURL(nint links, int index, [Out] byte[]? buffer, int codeUnits);

	[DllImport(Dll)]
	private static extern int FPDFLink_GetTextRange(nint links, int index, out int start, out int length);

	[DllImport(Dll)]
	private static extern void FPDFLink_CloseWebLinks(nint links);
}
