using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PdfViewer;

public static class PdfEmbeddedImages
{
	private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
	{
		public static Matrix Identity => new Matrix(1.0, 0.0, 0.0, 1.0, 0.0, 0.0);

		public PdfPoint Map(double x, double y)
		{
			return new PdfPoint(A * x + C * y + E, B * x + D * y + F);
		}

		public Matrix Compose(PdfiumNative.FS_MATRIX m)
		{
			return new Matrix(A * (double)m.a + C * (double)m.b, B * (double)m.a + D * (double)m.b, A * (double)m.c + C * (double)m.d, B * (double)m.c + D * (double)m.d, A * (double)m.e + C * (double)m.f + E, B * (double)m.e + D * (double)m.f + F);
		}
	}

	private const int ScanLimit = 100000;

	public const long MaxDecodedBytes = 268435456L;

	public static IReadOnlyList<PdfEmbeddedImage> Read(PdfDocument document, int pageIndex)
	{
		if (document.HeldOriginalExceedsObjectLimit(pageIndex, ScanLimit))
			throw new IOException("Embedded image object scan limit exceeded.");
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to read embedded images.");
		}
		try
		{
			var bounds = PdfPageBox.ReadVisible(num);
			List<PdfEmbeddedImage> result = new List<PdfEmbeddedImage>();
			int visits = 0;
			int num2 = PdfiumNative.FPDFPage_CountObjects(num);
			if (num2 > ScanLimit)
			{
				throw new IOException("Embedded image object scan limit exceeded.");
			}
			for (int i = 0; i < num2; i++)
			{
				Visit(PdfiumNative.FPDFPage_GetObject(num, i), Matrix.Identity, new int[1] { i });
			}
			return result;
			void Visit(nint obj, Matrix parent, int[] path)
			{
				if (++visits > ScanLimit || path.Length > 32)
				{
					throw new IOException("Embedded image object scan limit exceeded.");
				}
				Matrix matrix2;
				if (obj != IntPtr.Zero && PdfiumNative.FPDFPageObj_GetIsActive(obj, out var active) != 0 && active != 0 && PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix) != 0)
				{
					matrix2 = parent.Compose(matrix);
					switch (PdfiumNative.FPDFPageObj_GetType(obj))
					{
					case 5:
					{
						int num3 = PdfiumNative.FPDFFormObj_CountObjects(obj);
						if (num3 < 0 || num3 > ScanLimit - visits)
						{
							throw new IOException("Embedded image object scan limit exceeded.");
						}
						for (int num4 = 0; num4 < num3; num4++)
						{
							nint obj2 = PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)num4);
							Matrix parent2 = matrix2;
							int num5 = 0;
							int[] array2 = new int[1 + path.Length];
							ReadOnlySpan<int> readOnlySpan = new ReadOnlySpan<int>(path);
							readOnlySpan.CopyTo(new Span<int>(array2).Slice(num5, readOnlySpan.Length));
							num5 += readOnlySpan.Length;
							array2[num5] = num4;
							Visit(obj2, parent2, array2);
						}
						break;
					}
					case 3:
					{
						if (PdfiumNative.FPDFImageObj_GetImagePixelSize(obj, out var width, out var height) != 0 && width != 0 && height != 0 && width <= int.MaxValue && height <= int.MaxValue)
						{
							PdfPoint[] array = new PdfPoint[4]
							{
								Convert(0.0, 0.0),
								Convert(1.0, 0.0),
								Convert(1.0, 1.0),
								Convert(0.0, 1.0)
							};
							if (array.All((PdfPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y)))
							{
								result.Add(new PdfEmbeddedImage(path, array, (int)width, (int)height));
							}
						}
						break;
					}
					}
				}
				PdfPoint Convert(double x, double y)
				{
					PdfPoint pdfPoint = matrix2.Map(x, y);
					return bounds.FromPdf(pdfPoint);
				}
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static (nint Image, List<nint> Forms) Resolve(nint page, PdfEmbeddedImage expected)
	{
		int num = expected.ObjectPath.Length;
		if ((num < 1 || num > 32))
		{
			throw new InvalidOperationException("The selected embedded image has changed.");
		}
		nint num2 = IntPtr.Zero;
		List<nint> list = new List<nint>();
		int[] objectPath = expected.ObjectPath;
		foreach (int num3 in objectPath)
		{
			int num4 = ((num2 == IntPtr.Zero) ? PdfiumNative.FPDFPage_CountObjects(page) : PdfiumNative.FPDFFormObj_CountObjects(num2));
			if (num3 < 0 || num3 >= num4)
			{
				throw new InvalidOperationException("The selected embedded image has changed.");
			}
			if (num2 != IntPtr.Zero)
			{
				if (PdfiumNative.FPDFPageObj_GetType(num2) != 5)
				{
					throw new InvalidOperationException("The selected embedded image has changed.");
				}
				list.Add(num2);
			}
			num2 = ((num2 == IntPtr.Zero) ? PdfiumNative.FPDFPage_GetObject(page, num3) : PdfiumNative.FPDFFormObj_GetObject(num2, (ulong)num3));
		}
		if (num2 == IntPtr.Zero || PdfiumNative.FPDFPageObj_GetType(num2) != 3 || PdfiumNative.FPDFImageObj_GetImagePixelSize(num2, out var width, out var height) == 0 || width != expected.PixelWidth || height != expected.PixelHeight)
		{
			throw new InvalidOperationException("The selected embedded image has changed.");
		}
		return (Image: num2, Forms: list);
	}

	public static PdfEmbeddedImagePixels ReadPixels(PdfDocument document, int pageIndex, PdfEmbeddedImage expected)
	{
		long num = (long)expected.PixelWidth * (long)expected.PixelHeight * 4;
		if (num <= 0 || num > 268435456)
		{
			throw new IOException("Embedded image exceeds the native-resolution decode budget.");
		}
		nint num2 = PdfiumNative.FPDF_CreateNewDocument();
		nint num3 = IntPtr.Zero;
		nint num4 = IntPtr.Zero;
		if (num2 == IntPtr.Zero)
		{
			throw new IOException("Unable to create a private image extraction page.");
		}
		try
		{
			if (PdfiumNative.FPDF_ImportPagesByIndex(num2, document.DocPtr, new int[1] { pageIndex }, 1u, 0) == 0)
			{
				throw new IOException("Unable to import the image extraction page.");
			}
			num3 = PdfiumNative.FPDF_LoadPage(num2, 0);
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("Unable to read embedded images.");
			}
			nint item = Resolve(num3, expected).Image;
			PdfiumNative.FS_MATRIX matrix = new PdfiumNative.FS_MATRIX
			{
				a = expected.PixelWidth,
				d = expected.PixelHeight
			};
			if (PdfiumNative.FPDFPageObj_SetMatrix(item, ref matrix) == 0)
			{
				throw new IOException("Unable to extract the image at its native resolution.");
			}
			num4 = PdfiumNative.FPDFImageObj_GetRenderedBitmap(num2, num3, item);
			if (num4 == IntPtr.Zero)
			{
				throw new IOException("Unable to decode the selected embedded image.");
			}
			int num5 = PdfiumNative.FPDFBitmap_GetWidth(num4);
			int num6 = PdfiumNative.FPDFBitmap_GetHeight(num4);
			int num7 = PdfiumNative.FPDFBitmap_GetStride(num4);
			int num8 = PdfiumNative.FPDFBitmap_GetFormat(num4);
			nint num9 = PdfiumNative.FPDFBitmap_GetBuffer(num4);
			if (num5 != expected.PixelWidth || num6 != expected.PixelHeight || num7 < (long)num5 * 4L || num8 != 4 || num9 == IntPtr.Zero)
			{
				throw new IOException("Unexpected native-resolution image dimensions or pixel format.");
			}
			byte[] array = new byte[(int)num];
			for (int i = 0; i < num6; i++)
			{
				Marshal.Copy(num9 + i * num7, array, i * num5 * 4, num5 * 4);
			}
			return new PdfEmbeddedImagePixels(num5, num6, array);
		}
		finally
		{
			if (num4 != IntPtr.Zero)
			{
				PdfiumNative.FPDFBitmap_Destroy(num4);
			}
			if (num3 != IntPtr.Zero)
			{
				PdfiumNative.FPDF_ClosePage(num3);
			}
			PdfiumNative.FPDF_CloseDocument(num2);
		}
	}

	public static void Delete(PdfDocument document, int pageIndex, PdfEmbeddedImage expected)
	{
		if (document.HasSignatures)
		{
			throw new SignedDocumentProtectedException();
		}
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to read embedded images.");
		}
		try
		{
			var (num2, list) = Resolve(num, expected);
			if (list.Count == 0)
			{
				if (PdfiumNative.FPDFPage_RemoveObject(num, num2) == 0)
				{
					throw new IOException("Unable to delete the selected embedded image.");
				}
				PdfiumNative.FPDFPageObj_Destroy(num2);
			}
			else
			{
				if (PdfiumNative.FPDFPageObj_SetIsActive(num2, 0) == 0)
				{
					throw new IOException("Unable to delete the selected embedded image.");
				}
				for (int num3 = list.Count - 1; num3 >= 0; num3--)
				{
					if (PdfLayers.FPDFLayer_RewriteFormIsolated(list[num3]) == 0)
					{
						throw new IOException("Unable to isolate the selected image container.");
					}
				}
			}
			if (PdfiumNative.FPDFPage_GenerateContent(num) == 0)
			{
				throw new IOException("Unable to write the image deletion.");
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
		document.InvalidatePageHandle();
	}
}
