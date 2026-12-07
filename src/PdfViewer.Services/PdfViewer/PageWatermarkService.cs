using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PdfViewer.Services.Annotations;

namespace PdfViewer;

public static class PageWatermarkService
{
	public static void Apply(PdfDocument document, IReadOnlyList<int> pages, WatermarkOptions options, string? imagePath, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null, string decorationKind = "LYPDF_Watermark")
	{
		options.Validate();
		if (options.BehindContent && PdfLayers.Read(document).Count > 0)
		{
			throw new ArgumentException("含 PDF 图层的文件请使用上层水印；底层 Form 封装目前不能保留原图层关联，已停止操作。");
		}
		byte[] array = null;
		int num = 0;
		int num2 = 0;
		if (!string.IsNullOrEmpty(imagePath))
		{
			using Bitmap bitmap = new Bitmap(imagePath);
			num = bitmap.Width;
			num2 = bitmap.Height;
			if ((long)num * (long)num2 > 40000000)
			{
				throw new ArgumentException("水印图片超过四千万像素，请先缩小图片。");
			}
			using Bitmap bitmap2 = new Bitmap(num, num2, PixelFormat.Format32bppArgb);
			using (Graphics graphics = Graphics.FromImage(bitmap2))
			{
				graphics.Clear(Color.Transparent);
				graphics.DrawImage(bitmap, 0, 0, num, num2);
			}
			BitmapData bitmapData = bitmap2.LockBits(new Rectangle(0, 0, num, num2), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
			try
			{
				array = new byte[checked(num * num2 * 4)];
				for (int i = 0; i < num2; i++)
				{
					Marshal.Copy(bitmapData.Scan0 + i * bitmapData.Stride, array, i * num * 4, num * 4);
				}
			}
			finally
			{
				bitmap2.UnlockBits(bitmapData);
			}
		}
		int num3 = 0;
		progress?.Invoke(0, pages.Count);
		using PdfDocument backgroundSource = (options.BehindContent ? PageWatermark.Snapshot(document) : null);
		foreach (int page in pages)
		{
			cancellation.ThrowIfCancellationRequested();
			if (page < 0 || page >= document.PageCount)
			{
				throw new ArgumentOutOfRangeException("pages");
			}
			if (array != null)
			{
				PageWatermark.Apply(document, page, options, null, options.ImageWidth, options.ImageWidth * (double)num2 / (double)num, array, num, num2, backgroundSource, decorationKind);
			}
			else
			{
				string text = options.Expand(page, document.PageCount, Path.GetFileNameWithoutExtension(document.FilePath));
				TextOutline outline = TextOutlineProvider.Get(text, options.FontFamily, (float)options.FontSize);
				if (outline == null || outline.Polys.Count == 0 || outline.Width <= 0.0 || outline.Height <= 0.0)
				{
					throw new ArgumentException("水印文字为空或所选字体无法生成轮廓，请更换字体。");
				}
				IReadOnlyList<PdfPoint>[] outlines = ((IEnumerable<List<PdfPoint>>)outline.Polys).Select((Func<List<PdfPoint>, IReadOnlyList<PdfPoint>>)((List<PdfPoint> poly) => poly.Select((PdfPoint p) => new PdfPoint(p.X - outline.MinX, p.Y - outline.MinY)).ToArray())).ToArray();
				PageWatermark.Apply(document, page, options, outlines, outline.Width, outline.Height, null, 0, 0, backgroundSource, decorationKind);
			}
			progress?.Invoke(++num3, pages.Count);
		}
	}
}
