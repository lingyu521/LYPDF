using System;
using System.IO;
using System.Threading;

namespace PdfViewer;

public sealed class RasterRenderSource : IDisposable
{
	public PdfDocument Source { get; }

	public PdfDocument Document { get; }

	public bool IncludeLineWeights { get; }

	public RasterRenderSource(PdfDocument source, bool includeLineWeights = true)
	{
		Source = source;
		IncludeLineWeights = includeLineWeights;
		if (includeLineWeights)
		{
			Document = source;
			return;
		}
		using MemoryStream memoryStream = new MemoryStream();
		if (!PdfiumSave.SaveTo(source.DocPtr, memoryStream).ok)
		{
			throw new IOException("RASTER_LINE_WEIGHT_COPY_FAILED");
		}
		Document = new PdfDocument(memoryStream.ToArray());
	}

	public nint OpenPage(int index, CancellationToken cancellation = default(CancellationToken))
	{
		cancellation.ThrowIfCancellationRequested();
		nint num = Document.OpenPage(index);
		if (num == IntPtr.Zero || IncludeLineWeights)
		{
			return num;
		}
		try
		{
			if (PdfiumNative.FPDFPage_GetAnnotCount(num) > 0)
			{
				if (PdfiumNative.FPDFPage_Flatten(num, 0) != 1)
				{
					throw new IOException("RASTER_LINE_WEIGHT_COPY_FAILED");
				}
				Document.ClosePage(num);
				num = Document.OpenPage(index);
				if (num == IntPtr.Zero)
				{
					throw new IOException("RASTER_LINE_WEIGHT_COPY_FAILED");
				}
			}
			for (int i = 0; i < PdfiumNative.FPDFPage_CountObjects(num); i++)
			{
				Thin(PdfiumNative.FPDFPage_GetObject(num, i), 0);
			}
			return num;
		}
		catch
		{
			Document.ClosePage(num);
			throw;
		}
		void Thin(nint num2, int depth)
		{
			cancellation.ThrowIfCancellationRequested();
			if (depth > 64)
			{
				throw new IOException("RASTER_LINE_WEIGHT_COPY_FAILED");
			}
			switch (PdfiumNative.FPDFPageObj_GetType(num2))
			{
			case 2:
				if (PdfiumNative.FPDFPageObj_SetStrokeWidth(num2, 0f) == 0)
				{
					throw new IOException("RASTER_LINE_WEIGHT_COPY_FAILED");
				}
				break;
			case 5:
			{
				for (uint num3 = 0u; num3 < PdfiumNative.FPDFFormObj_CountObjects(num2); num3++)
				{
					Thin(PdfiumNative.FPDFFormObj_GetObject(num2, num3), depth + 1);
				}
				break;
			}
			}
		}
	}

	public void Dispose()
	{
		if (!IncludeLineWeights)
		{
			Document.Dispose();
		}
	}
}
