using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PdfViewer;

public static class PageWatermark
{
	public static void Apply(PdfDocument document, int index, WatermarkOptions options, IReadOnlyList<IReadOnlyList<PdfPoint>>? outlines, double width, double height, byte[]? image = null, int imageWidth = 0, int imageHeight = 0, PdfDocument? backgroundSource = null, string decorationKind = "LYPDF_Watermark")
	{
		options.Validate();
		if (width <= 0.0 || height <= 0.0 || !double.IsFinite(width + height))
		{
			throw new ArgumentException("水印内容尺寸无效。");
		}
		(double, double) pageSize = document.GetPageSize(index);
		double pw = pageSize.Item1;
		double ph = pageSize.Item2;
		double num = (options.RelativeSize ? (pw * options.PageWidthPercent / 100.0 / width) : 1.0);
		width *= num;
		height *= num;
		List<(double, double)> list = WatermarkOptions.Centers(pw, ph, width, height, options);
		nint page;
		using (PdfDocument pdfDocument = ((options.BehindContent && backgroundSource == null) ? Snapshot(document) : null))
		{
			if (backgroundSource == null)
			{
				backgroundSource = pdfDocument;
			}
			page = document.OpenPage(index);
			if (page == IntPtr.Zero)
			{
				throw new IOException("无法载入水印页面。");
			}
			List<nint> list2 = new List<nint>();
			nint num2 = IntPtr.Zero;
			try
			{
				PdfPoint origin = Map(0.0, 0.0);
				PdfPoint ex = Map(1.0, 0.0);
				PdfPoint ey = Map(0.0, 1.0);
				if (options.BehindContent)
				{
					nint num3 = PdfiumNative.FPDF_NewXObjectFromPage(document.DocPtr, backgroundSource.DocPtr, index);
					if (num3 == IntPtr.Zero)
					{
						throw new IOException("无法保留底层水印的原始页面内容。");
					}
					try
					{
						num2 = PdfiumNative.FPDF_NewFormObjectFromXObject(num3);
					}
					finally
					{
						PdfiumNative.FPDF_CloseXObject(num3);
					}
					if (num2 == IntPtr.Zero)
					{
						throw new IOException("无法创建原始页面矢量 Form。");
					}
					PdfPoint pdfPoint = ToPage(0.0, ph);
					PdfPoint pdfPoint2 = ToPage(pw, ph);
					PdfPoint pdfPoint3 = ToPage(0.0, 0.0);
					PdfiumNative.FPDFPageObj_Transform(num2, (pdfPoint2.X - pdfPoint.X) / pw, (pdfPoint2.Y - pdfPoint.Y) / pw, (pdfPoint3.X - pdfPoint.X) / ph, (pdfPoint3.Y - pdfPoint.Y) / ph, pdfPoint.X, pdfPoint.Y);
					int num4 = PdfiumNative.FPDFPage_CountObjects(page);
					for (int i = 0; i < num4; i++)
					{
						list2.Add(PdfiumNative.FPDFPage_GetObject(page, i));
					}
					int num5 = 0;
					try
					{
						foreach (nint item in list2)
						{
							if (PdfiumNative.FPDFPage_RemoveObject(page, item) == 0)
							{
								throw new IOException("无法调整水印层次。");
							}
							num5++;
						}
					}
					catch
					{
						for (int j = 0; j < num5; j++)
						{
							PdfiumNative.FPDFPage_InsertObject(page, list2[j]);
						}
						list2.Clear();
						throw;
					}
					if (PdfiumNative.FPDFPage_GenerateContent(page) == 0)
					{
						throw new IOException("无法准备底层水印内容流。");
					}
					foreach (nint item2 in list2)
					{
						PdfiumNative.FPDFPageObj_Destroy(item2);
					}
					list2.Clear();
				}
				double num6 = options.Rotation * Math.PI / 180.0;
				double cos = Math.Cos(num6);
				double sin = Math.Sin(num6);
				foreach (var item3 in list)
				{
					(double X, double Y) center = item3;
					nint num7 = IntPtr.Zero;
					try
					{
						if (image == null)
						{
							if (outlines == null || outlines.Count == 0)
							{
								throw new ArgumentException("水印文字没有可绘制轮廓。");
							}
							num7 = PdfiumNative.FPDFPageObj_CreateNewPath(0f, 0f);
							if (num7 == IntPtr.Zero)
							{
								throw new IOException("创建矢量水印失败。");
							}
							foreach (IReadOnlyList<PdfPoint> outline in outlines)
							{
								if (outline.Count == 0)
								{
									continue;
								}
								PdfPoint pdfPoint4 = Transform(outline[0].X * num, outline[0].Y * num);
								PdfiumNative.FPDFPath_MoveTo(num7, (float)pdfPoint4.X, (float)pdfPoint4.Y);
								foreach (PdfPoint item4 in outline.Skip(1))
								{
									pdfPoint4 = Transform(item4.X * num, item4.Y * num);
									PdfiumNative.FPDFPath_LineTo(num7, (float)pdfPoint4.X, (float)pdfPoint4.Y);
								}
								PdfiumNative.FPDFPath_Close(num7);
							}
							PdfiumNative.FPDFPath_SetDrawMode(num7, 2, stroke: false);
						}
						else
						{
							if (imageWidth <= 0 || imageHeight <= 0 || image.Length != checked(imageWidth * imageHeight * 4))
							{
								throw new ArgumentException("水印图片像素无效。");
							}
							num7 = PdfiumNative.FPDFPageObj_NewImageObj(document.DocPtr);
							if (num7 == IntPtr.Zero)
							{
								throw new IOException("创建图片水印失败。");
							}
							GCHandle gCHandle = GCHandle.Alloc(image, GCHandleType.Pinned);
							nint num8 = IntPtr.Zero;
							try
							{
								num8 = PdfiumNative.FPDFBitmap_CreateEx(imageWidth, imageHeight, 4, gCHandle.AddrOfPinnedObject(), imageWidth * 4);
								if (num8 == IntPtr.Zero || PdfiumNative.FPDFImageObj_SetBitmap(page, 0, num7, num8) == 0)
								{
									throw new IOException("载入图片水印失败。");
								}
							}
							finally
							{
								if (num8 != IntPtr.Zero)
								{
									PdfiumNative.FPDFBitmap_Destroy(num8);
								}
								gCHandle.Free();
							}
							PdfPoint pdfPoint5 = Transform(0.0, height);
							PdfPoint pdfPoint6 = Transform(width, height);
							PdfPoint pdfPoint7 = Transform(0.0, 0.0);
							PdfiumNative.FPDFImageObj_SetMatrix(num7, pdfPoint6.X - pdfPoint5.X, pdfPoint6.Y - pdfPoint5.Y, pdfPoint7.X - pdfPoint5.X, pdfPoint7.Y - pdfPoint5.Y, pdfPoint5.X, pdfPoint5.Y);
						}
						if (PdfiumNative.FPDFPageObj_SetFillColor(num7, (options.Color >> 16) & 0xFF, (options.Color >> 8) & 0xFF, options.Color & 0xFF, (uint)Math.Round(options.Opacity * 255.0)) == 0)
						{
							throw new IOException("设置水印透明度失败。");
						}
						PageDecorationTags.Mark(num7, decorationKind);
						nint page_object = num7;
						num7 = IntPtr.Zero;
						if (PdfiumNative.FPDFPage_InsertObject(page, page_object) == 0)
						{
							throw new IOException("插入水印失败。");
						}
					}
					finally
					{
						if (num7 != IntPtr.Zero)
						{
							PdfiumNative.FPDFPageObj_Destroy(num7);
						}
					}
					PdfPoint Transform(double x, double y)
					{
						x -= width / 2.0;
						y -= height / 2.0;
						return ToPage(center.X + x * cos - y * sin, center.Y + x * sin + y * cos);
					}
				}
				if (num2 != IntPtr.Zero)
				{
					nint page_object2 = num2;
					num2 = IntPtr.Zero;
					if (PdfiumNative.FPDFPage_InsertObject(page, page_object2) == 0)
					{
						throw new IOException("恢复原始页面 Form 失败。");
					}
				}
				if (PdfiumNative.FPDFPage_GenerateContent(page) == 0)
				{
					throw new IOException("写入水印内容失败。");
				}
				PdfPoint ToPage(double x, double y)
				{
					return new PdfPoint(origin.X + (ex.X - origin.X) * x + (ey.X - origin.X) * y, origin.Y + (ex.Y - origin.Y) * x + (ey.Y - origin.Y) * y);
				}
			}
			finally
			{
				if (num2 != IntPtr.Zero)
				{
					PdfiumNative.FPDFPageObj_Destroy(num2);
				}
				foreach (nint item5 in list2)
				{
					PdfiumNative.FPDFPage_InsertObject(page, item5);
				}
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
		PdfPoint Map(double x, double y)
		{
			if (PdfiumNative.FPDF_DeviceToPage(page, 0, 0, 100000, 100000, 0, 0, 0, out var pageX, out var pageY) == 0 || PdfiumNative.FPDF_DeviceToPage(page, 0, 0, 100000, 100000, 0, 100000, 0, out var pageX2, out var pageY2) == 0 || PdfiumNative.FPDF_DeviceToPage(page, 0, 0, 100000, 100000, 0, 0, 100000, out var pageX3, out var pageY3) == 0)
			{
				throw new IOException("无法取得页面坐标变换。");
			}
			return new PdfPoint(pageX + (pageX2 - pageX) * x / pw + (pageX3 - pageX) * y / ph, pageY + (pageY2 - pageY) * x / pw + (pageY3 - pageY) * y / ph);
		}
	}

	public static PdfDocument Snapshot(PdfDocument document)
	{
		using MemoryStream memoryStream = new MemoryStream();
		if (!PdfiumSave.SaveTo(document.DocPtr, memoryStream).ok)
		{
			throw new IOException("无法建立水印内容快照。");
		}
		return new PdfDocument(memoryStream.ToArray(), document.FilePath);
	}
}
