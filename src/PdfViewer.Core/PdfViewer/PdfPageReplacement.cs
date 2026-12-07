using System;
using System.IO;
using System.Linq;
using PdfViewer.Annotations;

namespace PdfViewer;

public static class PdfPageReplacement
{
	// The target is a private editable snapshot. Call under the PDFium gate.
	public static byte[] Replace(PdfDocument target, PdfAssemblyInput source, int[] targetPages)
	{
		int originalCount = target.PageCount;
		if (targetPages.Length == 0 || targetPages.Length != source.Pages.Length ||
			targetPages.Distinct().Count() != targetPages.Length ||
			targetPages.Any(page => page < 0 || page >= originalCount))
		{
			throw new ArgumentException("Target and source page lists must have the same length and unique targets.");
		}

		var oldPages = targetPages.Select(index => InspectPage(target.DocPtr, index)).ToArray();
		target.ReleasePageCache();
		if (source.Pages.Distinct().Count() == source.Pages.Length)
		{
			PdfAssemblyLayers.Import(target.DocPtr, source, originalCount, mergeSameNames: false);
		}
		else
		{
			// Repeated inputs need independent annotation object graphs.
			for (int i = 0; i < source.Pages.Length; i++)
			{
				PdfAssemblyLayers.Import(target.DocPtr, source with { Pages = [source.Pages[i]] },
					originalCount + i, mergeSameNames: false);
			}
		}

		int[] importedCounts = new int[targetPages.Length];
		for (int i = 0; i < targetPages.Length; i++)
		{
			nint imported = LoadMetadata(target.DocPtr, originalCount + i);
			try
			{
				importedCounts[i] = PdfiumNative.FPDFPage_GetAnnotCount(imported);
				AnnotPdfReader.RenewImportedIds(imported);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(imported);
			}
		}

		// Retain the target page dictionary/object number, including its references
		// from existing bookmarks and links. Source content has already been
		// imported into this same object graph with its optional content catalog.
		byte[] patched = PdfPageInheritance.AdoptImportedPages(Save(target.DocPtr), originalCount, targetPages);
		using PdfDocument result = new PdfDocument(patched, target.FilePath);
		for (int i = 0; i < targetPages.Length; i++)
		{
			nint page = LoadMetadata(result.DocPtr, targetPages[i]);
			try
			{
				var before = oldPages[i];
				if (PdfiumNative.FPDFPage_GetAnnotCount(page) != before.Count + importedCounts[i])
				{
					throw new IOException("替换后批注数量校验失败。");
				}
				if (before.Count == 0)
				{
					continue;
				}
				var after = PageFrame(page);
				for (int j = 0; j < before.Count; j++)
				{
					nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, j);
					try
					{
						if (annotation == IntPtr.Zero)
						{
							throw new IOException("替换后批注对象校验失败。");
						}
						if (PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) != 0 &&
							WouldClipExistingAnnotation(rect, before.Crop, after.Crop))
						{
							throw new IOException("来源页的可见范围会裁掉原页批注，请使用相同页框的来源页。");
						}
						double yOffset = after.Height - before.Height;
						if (yOffset != 0)
						{
							// Native annotation geometry is in PDF coordinates.
							// LYPDF also stores a Y-down copy referenced to the media height.
							AnnotPdfReader.TranslateAnnotationMetadata(annotation, yOffset);
						}
					}
					finally
					{
						if (annotation != IntPtr.Zero)
						{
							PdfiumNative.FPDFPage_CloseAnnot(annotation);
						}
					}
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
		result.ReleasePageCache();
		for (int i = targetPages.Length - 1; i >= 0; i--)
		{
			PdfiumNative.FPDFPage_Delete(result.DocPtr, originalCount + i);
		}
		if (PdfiumNative.FPDF_GetPageCount(result.DocPtr) != originalCount)
		{
			throw new IOException("替换后的页数校验失败。");
		}
		return Save(result.DocPtr);
	}

	private static (int Count, double Height, PdfiumNative.FS_RECTF Crop) InspectPage(nint doc, int index)
	{
		nint page = LoadMetadata(doc, index);
		try
		{
			int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
			if (count == 0)
			{
				return (0, 0, default);
			}
			var (height, crop) = PageFrame(page);
			return (count, height, crop);
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	private static bool WouldClipExistingAnnotation(PdfiumNative.FS_RECTF annotation,
		PdfiumNative.FS_RECTF oldCrop, PdfiumNative.FS_RECTF newCrop)
	{
		const float tolerance = 0.01f;
		float left = Math.Max(annotation.left, oldCrop.left);
		float right = Math.Min(annotation.right, oldCrop.right);
		float bottom = Math.Max(annotation.bottom, oldCrop.bottom);
		float top = Math.Min(annotation.top, oldCrop.top);
		return left <= right && bottom <= top && (left < newCrop.left - tolerance ||
			right > newCrop.right + tolerance || bottom < newCrop.bottom - tolerance || top > newCrop.top + tolerance);
	}

	private static (double Height, PdfiumNative.FS_RECTF Crop) PageFrame(nint page)
	{
		if (!PdfiumNative.FPDF_GetPageBoundingBox(page, out var crop) ||
			!PdfiumNative.FPDFPage_GetMediaBox(page, out _, out float bottom, out _, out float top) ||
			!float.IsFinite(top - bottom) || top <= bottom)
		{
			throw new IOException("无法校验批注所在页面的页框。");
		}
		return (top - bottom, crop);
	}

	private static nint LoadMetadata(nint document, int index)
	{
		nint page = PdfiumNative.FPDF_LoadPageMetadata(document, index);
		return page == IntPtr.Zero ? throw new IOException("无法读取待替换页面。") : page;
	}

	private static byte[] Save(nint document)
	{
		using MemoryStream stream = new();
		if (!PdfiumSave.SaveTo(document, stream).ok)
		{
			throw new IOException("无法生成替换页面快照。");
		}
		return stream.ToArray();
	}
}

