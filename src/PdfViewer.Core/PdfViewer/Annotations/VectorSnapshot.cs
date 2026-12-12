using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PdfViewer.Annotations;

public static class VectorSnapshot
{
	public const int MaxPdfBytes = 50331648;
	private const int MaxPaperSearchObjects = 500_000;
	private const int MaxPaperSearchDepth = 32;

	public static byte[] RotatePage(byte[] bytes, int quarterTurns)
	{
		quarterTurns = (quarterTurns % 4 + 4) % 4;
		if (quarterTurns == 0)
		{
			return bytes;
		}
		using PdfDocument pdfDocument = new PdfDocument(bytes);
		(double Width, double Height) mediaBox = pdfDocument.GetMediaBox(0);
		double item = mediaBox.Width;
		double item2 = mediaBox.Height;
		double num = ((quarterTurns % 2 == 1) ? item2 : item);
		double num2 = ((quarterTurns % 2 == 1) ? item : item2);
		nint num3 = PdfiumNative.FPDF_CreateNewDocument();
		if (num3 == IntPtr.Zero)
		{
			throw new IOException("图章旋转创建失败。");
		}
		try
		{
			nint num4 = PdfiumNative.FPDFPage_New(num3, 0, num, num2);
			if (num4 == IntPtr.Zero)
			{
				throw new IOException("图章页面创建失败。");
			}
			try
			{
				AnnotSpec spec = new AnnotSpec
				{
					VectorPdf = bytes,
					VectorRotation = quarterTurns * 90,
					Pts = new List<PdfPoint>
					{
						new PdfPoint(0.0, 0.0),
						new PdfPoint(num, num2)
					}
				};
				nint num5 = CreateObject(num3, spec, num, num2);
				if (PdfiumNative.FPDFPage_InsertObject(num4, num5) == 0)
				{
					PdfiumNative.FPDFPageObj_Destroy(num5);
					throw new IOException("图章旋转导入失败。");
				}
				if (PdfiumNative.FPDFPage_GenerateContent(num4) == 0)
				{
					throw new IOException("图章旋转保存失败。");
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num4);
			}
			using MemoryStream memoryStream = new MemoryStream();
			if (!PdfiumSave.SaveTo(num3, memoryStream).ok || memoryStream.Length > 50331648)
			{
				throw new IOException("图章旋转资源保存失败。");
			}
			return memoryStream.ToArray();
		}
		finally
		{
			PdfiumNative.FPDF_CloseDocument(num3);
		}
	}

	public static byte[] FromImage(byte[] pixels, int width, int height, double widthPt, double heightPt)
	{
		if (width <= 0 || height <= 0 || (long)width * (long)height > 4194304 || (long)width * (long)height * 4 != pixels.Length)
		{
			throw new ArgumentException("图章图片无效。");
		}
		nint num = PdfiumNative.FPDF_CreateNewDocument();
		if (num == IntPtr.Zero)
		{
			throw new IOException("图片图章创建失败。");
		}
		try
		{
			nint num2 = PdfiumNative.FPDFPage_New(num, 0, widthPt, heightPt);
			if (num2 == IntPtr.Zero)
			{
				throw new IOException("图片页面创建失败。");
			}
			try
			{
				nint num3 = PdfiumNative.FPDFBitmap_CreateEx(width, height, 4, IntPtr.Zero, width * 4);
				if (num3 == IntPtr.Zero)
				{
					throw new IOException("图片缓冲创建失败。");
				}
				try
				{
					Marshal.Copy(pixels, 0, PdfiumNative.FPDFBitmap_GetBuffer(num3), pixels.Length);
					nint num4 = PdfiumNative.FPDFPageObj_NewImageObj(num);
					if (num4 == IntPtr.Zero)
					{
						throw new IOException("图片对象创建失败。");
					}
					if (PdfiumNative.FPDFImageObj_SetBitmap(num2, 0, num4, num3) == 0)
					{
						PdfiumNative.FPDFPageObj_Destroy(num4);
						throw new IOException("图片数据写入失败。");
					}
					PdfiumNative.FPDFImageObj_SetMatrix(num4, widthPt, 0.0, 0.0, heightPt, 0.0, 0.0);
					if (PdfiumNative.FPDFPage_InsertObject(num2, num4) == 0)
					{
						PdfiumNative.FPDFPageObj_Destroy(num4);
						throw new IOException("图片对象插入失败。");
					}
					if (PdfiumNative.FPDFPage_GenerateContent(num2) == 0)
					{
						throw new IOException("图片页面生成失败。");
					}
				}
				finally
				{
					PdfiumNative.FPDFBitmap_Destroy(num3);
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
			using MemoryStream memoryStream = new MemoryStream();
			if (!PdfiumSave.SaveTo(num, memoryStream).ok || memoryStream.Length > 50331648)
			{
				throw new IOException("图章图片资源过大或保存失败。");
			}
			return memoryStream.ToArray();
		}
		finally
		{
			PdfiumNative.FPDF_CloseDocument(num);
		}
	}

	public static byte[] Capture(PdfDocument source, int pageIndex, PdfRect region)
	{
		if (region.Width <= 0.0 || region.Height <= 0.0)
		{
			throw new ArgumentException("快照范围无效。");
		}
		nint num = PdfiumNative.FPDF_CreateNewDocument();
		if (num == IntPtr.Zero)
		{
			throw new IOException("无法创建矢量快照。");
		}
		try
		{
			if (PdfiumNative.FPDF_ImportPages(num, source.DocPtr, (pageIndex + 1).ToString(CultureInfo.InvariantCulture), 0) == 0)
			{
				throw new IOException("快照页面导入失败。");
			}
			nint num2 = PdfiumNative.FPDF_LoadPage(num, 0);
			if (num2 == IntPtr.Zero)
			{
				throw new IOException("快照页面载入失败。");
			}
			try
			{
				if (!PdfiumNative.FPDFPage_GetMediaBox(num2, out var left, out var _, out var _, out var top))
				{
					throw new IOException("快照页面尺寸无效。");
				}
				PdfRect region2 = new PdfRect((double)left + region.X, (double)top - region.Y - region.Height, region.Width, region.Height);
				if (ClearPaperBackground(num2, region2) && PdfiumNative.FPDFPage_GenerateContent(num2) == 0)
				{
					throw new IOException("快照背景更新失败。");
				}
				int flattenResult = PdfiumNative.FPDFPage_GetAnnotCount(num2) > 0
					? PdfiumNative.FPDFPage_Flatten(num2, 0) : 2;
				if (flattenResult == 0)
				{
					throw new IOException("快照批注合成失败。");
				}
				if (flattenResult == 1 && ClearPaperBackground(num2, region2) && PdfiumNative.FPDFPage_GenerateContent(num2) == 0)
				{
					throw new IOException("快照透明背景合成失败。");
				}
				PdfiumNative.FPDFPage_SetRotation(num2, 0);
				PdfiumNative.FS_MATRIX matrix = new PdfiumNative.FS_MATRIX
				{
					a = 1f,
					d = 1f,
					e = (float)((double)(0f - left) - region.X),
					f = (float)((double)(0f - top) + region.Y + region.Height)
				};
				PdfiumNative.FS_RECTF clip = new PdfiumNative.FS_RECTF
				{
					left = 0f,
					bottom = 0f,
					right = (float)region.Width,
					top = (float)region.Height
				};
				if (PdfiumNative.FPDFPage_TransFormWithClip(num2, ref matrix, ref clip) == 0)
				{
					throw new IOException("快照裁剪失败。");
				}
				PdfiumNative.FPDFPage_SetMediaBox(num2, 0f, 0f, (float)region.Width, (float)region.Height);
				PdfiumNative.FPDFPage_SetCropBox(num2, 0f, 0f, (float)region.Width, (float)region.Height);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
			nint num3 = PdfiumNative.FPDF_CreateNewDocument();
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("无法创建矢量快照。");
			}
			try
			{
				if (PdfiumNative.FPDF_ImportPages(num3, num, "1", 0) == 0)
				{
					throw new IOException("快照页面导入失败。");
				}
				using MemoryStream memoryStream = new MemoryStream();
				if (!PdfiumSave.SaveTo(num3, memoryStream).ok)
				{
					throw new IOException("快照资源保存失败。");
				}
				if (memoryStream.Length > 50331648)
				{
					throw new IOException("快照资源超过 48 MiB，所用字体或图像资源过大，请减少内容。");
				}
				return memoryStream.ToArray();
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num3);
			}
		}
		finally
		{
			PdfiumNative.FPDF_CloseDocument(num);
		}
	}

	private static bool IsRectangle(nint obj)
	{
		int num = PdfiumNative.FPDFPath_CountSegments(obj);
		if ((uint)(num - 4) > 1u)
		{
			return false;
		}
		List<(float, float)> list = new List<(float, float)>();
		for (int i = 0; i < num; i++)
		{
			nint segment = PdfiumNative.FPDFPath_GetPathSegment(obj, i);
			if (PdfiumNative.FPDFPathSegment_GetType(segment) != ((i == 0) ? 2 : 0) || PdfiumNative.FPDFPathSegment_GetPoint(segment, out var x, out var y) == 0)
			{
				return false;
			}
			list.Add((x, y));
		}
		if (num == 5)
		{
			(float, float) tuple = list[0];
			(float, float) tuple2 = list[4];
			if (tuple.Item1 != tuple2.Item1 || tuple.Item2 != tuple2.Item2)
			{
				return false;
			}
		}
		if (PdfiumNative.FPDFPathSegment_GetClose(PdfiumNative.FPDFPath_GetPathSegment(obj, num - 1)) == 0)
		{
			return false;
		}
		for (int j = 0; j < 4; j++)
		{
			(float, float) tuple3 = list[j];
			(float, float) tuple4 = list[(j + 1) % 4];
			if (tuple3.Item1 == tuple4.Item1 == (tuple3.Item2 == tuple4.Item2))
			{
				return false;
			}
		}
		if (list.Take(4).Select(((float X, float Y) p) => p.X).Distinct()
			.Count() == 2)
		{
			return list.Take(4).Select(((float X, float Y) p) => p.Y).Distinct()
				.Count() == 2;
		}
		return false;
	}

	private static bool ClearPaperBackground(nint page, PdfRect region)
	{
		int count = PdfiumNative.FPDFPage_CountObjects(page);
		if (count > MaxPaperSearchObjects)
			return false;
		// Paper transparency is optional. Leave the copied page intact when we
		// cannot complete the scan, so the actual vector crop can still proceed.
		var paths = new List<nint>();
		var forms = new List<nint>();
		int visited = 0;
		bool exceededBudget = false;
		for (int i = 0; i < count && !exceededBudget; i++)
		{
			Visit(PdfiumNative.FPDFPage_GetObject(page, i), static p => p, 0);
		}
		if (exceededBudget)
			return false;
		foreach (nint path in paths)
			if (PdfiumNative.FPDFPageObj_SetFillColor(path, 255, 255, 255, 0) == 0)
				throw new IOException("快照背景透明化失败。");
		foreach (nint form in forms)
			if (PdfiumNative.FPDFFormObj_GenerateContent(form) == 0)
				throw new IOException("快照 Form 背景更新失败。");
		return paths.Count > 0;

		void Visit(nint obj, Func<PdfPoint, PdfPoint> parent, int depth)
		{
			if (++visited > MaxPaperSearchObjects || depth > MaxPaperSearchDepth)
			{
				exceededBudget = true;
				return;
			}
			List<PdfPoint> polygon;
			switch (PdfiumNative.FPDFPageObj_GetType(obj))
			{
			case 5:
			{
				if (PdfiumNative.FPDFPageObj_GetMatrix(obj, out var m) == 0)
				{
					return;
				}
				int before = paths.Count;
				int children = PdfiumNative.FPDFFormObj_CountObjects(obj);
				if (children > MaxPaperSearchObjects - visited)
				{
					exceededBudget = true;
					return;
				}
				PdfPoint Transform(PdfPoint p) => parent(new(
					m.a * p.X + m.c * p.Y + m.e, m.b * p.X + m.d * p.Y + m.f));
				for (int k = 0; k < children && !exceededBudget; k++)
					Visit(PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)k), Transform, depth + 1);
				if (paths.Count != before)
					forms.Add(obj);
				return;
			}
			case 2:
			{
				if (PdfiumNative.FPDFPath_GetDrawMode(obj, out var fillmode, out var stroke) != 0 && fillmode != 0 && stroke == 0 && PdfiumNative.FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) != 0 && r == 255 && g == 255 && b == 255 && a == 255 && IsRectangle(obj) && PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix) != 0)
				{
					polygon = new List<PdfPoint>();
					for (int j = 0; j < 4; j++)
					{
						PdfiumNative.FPDFPathSegment_GetPoint(PdfiumNative.FPDFPath_GetPathSegment(obj, j), out var x, out var y);
						polygon.Add(parent(new PdfPoint(matrix.a * x + matrix.c * y + matrix.e, matrix.b * x + matrix.d * y + matrix.f)));
					}
					if (!new PdfPoint[4]
					{
						new PdfPoint(region.X, region.Y),
						new PdfPoint(region.X + region.Width, region.Y),
						new PdfPoint(region.X, region.Y + region.Height),
						new PdfPoint(region.X + region.Width, region.Y + region.Height)
					}.All(Contains))
					{
						return;
					}
					paths.Add(obj);
				}
				return;
			}
			default:
				return;
			}
			bool Contains(PdfPoint p)
			{
				int num3 = 0;
				for (int l = 0; l < 4; l++)
				{
					PdfPoint pdfPoint = polygon[l];
					PdfPoint pdfPoint2 = polygon[(l + 1) % 4];
					double value = (pdfPoint2.X - pdfPoint.X) * (p.Y - pdfPoint.Y) - (pdfPoint2.Y - pdfPoint.Y) * (p.X - pdfPoint.X);
					if (!(Math.Abs(value) <= 0.1))
					{
						int num4 = Math.Sign(value);
						if (num3 != 0 && num4 != num3)
						{
							return false;
						}
						num3 = num4;
					}
				}
				return num3 != 0;
			}
		}
	}

	public static nint CreateObject(nint destination, AnnotSpec spec, double pw, double ph, int rotation = 0) =>
		CreateObject(destination, spec, pw, ph, rotation, null, null);

	internal static nint CreateObject(nint destination, AnnotSpec spec, double pw, double ph, int rotation,
		AnnotationAssetStorage.WriteSession? assets, AnnotationAssetStorage.WriteSession.FormKey? key,
		Func<byte[]>? vectorSource = null)
	{
		if (spec.Pts.Count < 2)
		{
			throw new ArgumentException("快照缺少矢量资源。");
		}
		PdfiumNative.FS_RECTF fS_RECTF = PdfContentOps.PtsToPdfRect(spec.Pts[0], spec.Pts[1], pw, ph, rotation);
		nint num = IntPtr.Zero;
		try
		{
			double item, item2;
			if (key is { } resourceKey && assets != null && assets.TryGetForm(resourceKey, out var form))
			{
				num = PdfiumNative.FPDFXObject_OpenAnnotationResource(destination, form.Number);
				if (num == IntPtr.Zero)
					throw new IOException("快照共享矢量资源载入失败。");
				(item, item2) = (form.Width, form.Height);
			}
			else
			{
				byte[]? bytes = vectorSource == null ? spec.VectorPdf : vectorSource();
				if (bytes == null || bytes.Length > 50331648)
					throw new ArgumentException("快照缺少矢量资源。");
				using var pdf = new PdfDocument(bytes);
				if (pdf.PageCount != 1)
					throw new IOException("快照资源必须只有一页。");
				(item, item2) = pdf.GetPageSize(0);
				num = PdfiumNative.FPDF_NewXObjectFromPage(destination, pdf.DocPtr, 0);
				if (num == IntPtr.Zero)
					throw new IOException("快照矢量资源导入失败。");
				if (spec.FillOpacity < 1.0 && PdfiumNative.FPDFXObject_SetTransparencyGroup(num) == 0)
					throw new IOException("图章透明组设置失败。");
				if (assets != null && key is { } rememberKey)
				{
					uint number = PdfiumNative.FPDFXObject_GetAnnotationResourceNumber(num);
					if (number != 0)
						assets.RememberForm(rememberKey, new(number, item, item2));
				}
			}
			nint num2 = PdfiumNative.FPDF_NewFormObjectFromXObject(num);
			if (num2 == IntPtr.Zero)
			{
				throw new IOException("快照矢量对象创建失败。");
			}
			double num3 = (0.0 - spec.VectorRotation) * Math.PI / 180.0;
			double num4 = Math.Cos(num3);
			double num5 = Math.Sin(num3);
			double num6 = Math.Abs(item * num4) + Math.Abs(item2 * num5);
			double num7 = Math.Abs(item * num5) + Math.Abs(item2 * num4);
			double num8 = (double)(fS_RECTF.right - fS_RECTF.left) / num6;
			double num9 = (double)(fS_RECTF.top - fS_RECTF.bottom) / num7;
			double aa = num4 * num8;
			double bb = num5 * num9;
			double cc = (0.0 - num5) * num8;
			double dd = num4 * num9;
			(double, double)[] source = new (double, double)[4]
			{
				(0.0, 0.0),
				(item, 0.0),
				(0.0, item2),
				(item, item2)
			};
			double num10 = source.Min(((double X, double Y) p) => aa * p.X + cc * p.Y);
			double num11 = source.Min(((double X, double Y) p) => bb * p.X + dd * p.Y);
			PdfiumNative.FPDFPageObj_Transform(num2, aa, bb, cc, dd, (double)fS_RECTF.left - num10, (double)fS_RECTF.bottom - num11);
			uint a = (uint)Math.Round(Math.Clamp(spec.FillOpacity, 0.0, 1.0) * 255.0);
			if (PdfiumNative.FPDFPageObj_SetFillColor(num2, 0u, 0u, 0u, a) == 0 || PdfiumNative.FPDFPageObj_SetStrokeColor(num2, 0u, 0u, 0u, a) == 0)
			{
				PdfiumNative.FPDFPageObj_Destroy(num2);
				throw new IOException("图章透明度设置失败。");
			}
			return num2;
		}
		finally
		{
			if (num != IntPtr.Zero)
				PdfiumNative.FPDF_CloseXObject(num);
		}
	}
}
