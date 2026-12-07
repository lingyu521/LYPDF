using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace PdfViewer;

public static class OverlayRasterExport
{
	public readonly record struct Plan(int Width, int Height, int Columns, int Rows, int Dpi)
	{
		public int Tiles => checked(Columns * Rows);

		public static Plan Create(double widthPt, double heightPt, int dpi)
		{
			if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0.0 || heightPt <= 0.0 || dpi < 1 || dpi > 1200)
			{
				throw new ArgumentOutOfRangeException("dpi", "页面尺寸或 DPI 无效（最高 1200 DPI）。");
			}
			checked
			{
				int num = (int)Math.Ceiling(widthPt * (double)dpi / 72.0);
				int num2 = (int)Math.Ceiling(heightPt * (double)dpi / 72.0);
				Plan result = new Plan(num, num2, unchecked(checked(num - 1) / 2048) + 1, unchecked(checked(num2 - 1) / 2048) + 1, dpi);
				_ = result.Tiles;
				return result;
			}
		}
	}

	public const int TileSize = 2048;

	public static Plan Write(Stream output, PdfDocument a, int pageA, PdfDocument b, int pageB, int dpi, int rotation, OverlayCompositor.AlignMode align, OverlayCompositor.DisplayMode mode, uint colorA, uint colorB, double toleranceMm, Action<int, int>? progress = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (!Enum.IsDefined(mode))
			throw new ArgumentOutOfRangeException(nameof(mode), "不支持的比较显示模式。");

		(double Width, double Height) sa = a.GetPageSize(pageA);
		(double Width, double Height) sb = b.GetPageSize(pageB);
		(double, double) tuple = OverlayExportMath.Canvas(sa, sb, align, rotation);
		Plan plan = Plan.Create(tuple.Item1, tuple.Item2, dpi);
		double fit = ((align == OverlayCompositor.AlignMode.Fit) ? Math.Min(sa.Width / sb.Width, sa.Height / sb.Height) : 1.0);
		int radius = OverlayCompositor.ToleranceToPixels(toleranceMm, 96.0, (double)dpi / 96.0);
		bool swap = Math.Abs(rotation) % 180 == 90;
		nint handleA = a.OpenPage(pageA);
		nint handleB = IntPtr.Zero;
		try
		{
			handleB = b.OpenPage(pageB);
			if (handleA == IntPtr.Zero || handleB == IntPtr.Zero)
			{
				throw new IOException("无法载入对比页面。");
			}
			WriteTiles(output, tuple.Item1, tuple.Item2, plan, (int x, int y, int w, int h) =>
			{
				byte[] inkA = Ink(a, pageA, sa, dpi, x, y, w, h);
				byte[] inkB = Ink(b, pageB, sb, (double)dpi * fit, x, y, w, h);
				return OverlayCompositor.Compose(inkA, inkB, (byte)(colorA >> 16), (byte)(colorA >> 8), (byte)colorA, (byte)(colorB >> 16), (byte)(colorB >> 8), (byte)colorB, mode);
			}, progress, cancellationToken);
			return plan;
		}
		finally
		{
			if (handleB != IntPtr.Zero)
			{
				b.ClosePage(handleB);
			}
			if (handleA != IntPtr.Zero)
			{
				a.ClosePage(handleA);
			}
		}
		byte[] Ink(PdfDocument doc, int page, (double Width, double Height) size, double rdpi, int x, int y, int w, int h)
		{
			double num;
			if (!swap)
			{
				(num, _) = size;
			}
			else
			{
				num = size.Height;
			}
			double num2 = num * rdpi / 72.0;
			double num3;
			if (swap)
			{
				(num3, _) = size;
			}
			else
			{
				num3 = size.Height;
			}
			double num4 = num3 * rdpi / 72.0;
			double offX = ((align == OverlayCompositor.AlignMode.TopLeft) ? 0.0 : (((double)plan.Width - Math.Ceiling(num2)) / 2.0));
			double offY = ((align == OverlayCompositor.AlignMode.TopLeft) ? 0.0 : (((double)plan.Height - Math.Ceiling(num4)) / 2.0));
			byte[] extInk = null;
			int outW = 0;
			int outH = 0;
			int padLpx = 0;
			int padTpx = 0;
			if (rotation == 0)
			{
				if (OverlayTiles.MapToLayerPx(x, y, w, h, offX, offY, size.Width, size.Height, rdpi, 1.0, radius, out var srcX, out var srcY, out var srcW, out var srcH, out padLpx, out padTpx))
				{
					extInk = doc.RenderRegionInkOnPage(page, (doc == a) ? handleA : handleB, rdpi, srcX, srcY, srcW, srcH, out outW, out outH) ?? throw new IOException("分块渲染失败。");
				}
			}
			else
			{
				OverlayLayerRect overlayLayerRect = OverlayTiles.MapToLayer(x, y, w, h, offX, offY, num2, num4, radius);
				if (!overlayLayerRect.Empty)
				{
					extInk = doc.RenderRegionInkWithMatrixOnPage(page, (doc == a) ? handleA : handleB, rdpi, rotation, 1.0, overlayLayerRect.X, overlayLayerRect.Y, overlayLayerRect.W, overlayLayerRect.H, out outW, out outH) ?? throw new IOException("旋转分块渲染失败。");
					padLpx = (int)Math.Round(overlayLayerRect.PadL);
					padTpx = (int)Math.Round(overlayLayerRect.PadT);
				}
			}
			return OverlayTiles.DilateCrop(extInk, outW, outH, padLpx, padTpx, w, h, radius);
		}
	}

	public static void WriteTiles(Stream output, double widthPt, double heightPt, Plan plan, Func<int, int, int, int, byte[]> render, Action<int, int>? progress = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (!output.CanSeek || !output.CanWrite)
		{
			throw new ArgumentException("输出流需要支持定位和写入。");
		}
		int num = checked(5 + plan.Tiles * 2);
		long[] offsets = new long[num];
		Text("%PDF-1.7\n%LYPDF tiled raster\n");
		Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
		Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
		StringBuilder stringBuilder = new StringBuilder();
		StringBuilder stringBuilder2 = new StringBuilder();
		int num2 = 0;
		progress?.Invoke(0, plan.Tiles);
		for (int i = 0; i < plan.Height; i += 2048)
		{
			for (int j = 0; j < plan.Width; j += 2048)
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num3 = Math.Min(2048, plan.Width - j);
				int num4 = Math.Min(2048, plan.Height - i);
				int num5 = 5 + num2 * 2;
				byte[] array = render(j, i, num3, num4);
				if (array.Length != checked(num3 * num4 * 4))
				{
					throw new IOException("分块渲染像素尺寸不正确。");
				}
				offsets[num5] = output.Position;
				Text($"{num5} 0 obj\n<< /Type /XObject /Subtype /Image /Width {num3} /Height {num4} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {num5 + 1} 0 R >>\nstream\n");
				long position = output.Position;
				using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
				{
					byte[] array2 = new byte[num3 * 3];
					for (int k = 0; k < num4; k++)
					{
						cancellationToken.ThrowIfCancellationRequested();
						for (int l = 0; l < num3; l++)
						{
							int num6 = (k * num3 + l) * 4;
							int num7 = l * 3;
							array2[num7] = array[num6 + 2];
							array2[num7 + 1] = array[num6 + 1];
							array2[num7 + 2] = array[num6];
						}
						zLibStream.Write(array2);
					}
				}
				long num8 = output.Position - position;
				Text("\nendstream\nendobj\n");
				Obj(num5 + 1, num8.ToString(CultureInfo.InvariantCulture));
				StringBuilder stringBuilder3 = stringBuilder;
				StringBuilder stringBuilder4 = stringBuilder3;
				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(9, 2, stringBuilder3);
				handler.AppendLiteral("/Im");
				handler.AppendFormatted(num2);
				handler.AppendLiteral(" ");
				handler.AppendFormatted(num5);
				handler.AppendLiteral(" 0 R ");
				stringBuilder4.Append(ref handler);
				double num9 = 72.0 / (double)plan.Dpi;
				stringBuilder3 = stringBuilder2;
				StringBuilder stringBuilder5 = stringBuilder3;
				handler = new StringBuilder.AppendInterpolatedStringHandler(22, 5, stringBuilder3);
				handler.AppendLiteral("q ");
				handler.AppendFormatted(N((double)num3 * num9));
				handler.AppendLiteral(" 0 0 ");
				handler.AppendFormatted(N((double)num4 * num9));
				handler.AppendLiteral(" ");
				handler.AppendFormatted(N((double)j * num9));
				handler.AppendLiteral(" ");
				handler.AppendFormatted(N(heightPt - (double)(i + num4) * num9));
				handler.AppendLiteral(" cm /Im");
				handler.AppendFormatted(num2);
				handler.AppendLiteral(" Do Q\n");
				stringBuilder5.Append(ref handler);
				num2++;
				progress?.Invoke(num2, plan.Tiles);
			}
		}
		Obj(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(widthPt)} {N(heightPt)}] /Resources << /XObject << {stringBuilder} >> >> /Contents 4 0 R >>");
		Obj(4, $"<< /Length {Encoding.ASCII.GetByteCount(stringBuilder2.ToString())} >>\nstream\n{stringBuilder2}endstream");
		long position2 = output.Position;
		Text($"xref\n0 {num}\n0000000000 65535 f \n");
		for (int m = 1; m < num; m++)
		{
			Text(offsets[m].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
		}
		Text($"trailer\n<< /Size {num} /Root 1 0 R >>\nstartxref\n{position2}\n%%EOF\n");
		static string N(double value)
		{
			return value.ToString("0.##########", CultureInfo.InvariantCulture);
		}
		void Obj(int id, string s)
		{
			offsets[id] = output.Position;
			Text($"{id} 0 obj\n{s}\nendobj\n");
		}
		void Text(string s)
		{
			output.Write(Encoding.ASCII.GetBytes(s));
		}
	}
}
