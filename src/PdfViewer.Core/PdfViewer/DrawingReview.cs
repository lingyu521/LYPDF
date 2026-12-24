// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;

namespace PdfViewer;

// Shared physical coordinates, in points relative to the centre of A. Screen values are DIPs.
public readonly record struct ReviewView(double X, double Y, double Scale, double OffsetX = 0, double OffsetY = 0)
{
	public static ReviewView Fit(double width, double height, double paperWidth, double paperHeight) =>
		new(0, 0, Math.Min(Math.Max(1, width - 24) / paperWidth, Math.Max(1, height - 24) / paperHeight));

	public ReviewView ZoomAt(double factor, double x, double y)
	{
		double zoom = Math.Clamp(Scale * factor, .0001, 128);
		return this with { Scale = zoom, X = X + x / Scale - x / zoom, Y = Y + y / Scale - y / zoom };
	}

	public ReviewView Move(double x, double y, bool shiftB = false) => shiftB
		? this with { OffsetX = OffsetX + x / Scale, OffsetY = OffsetY + y / Scale }
		: this with { X = X - x / Scale, Y = Y - y / Scale };

	public PdfPoint World(double x, double y) => new(X + x / Scale, Y + y / Scale);

	public ReviewView Align(PdfPoint a, PdfPoint b) =>
		this with { OffsetX = OffsetX + a.X - b.X, OffsetY = OffsetY + a.Y - b.Y };

	public PdfPoint Origin(double width, double height, double pageWidth, double pageHeight, bool second) =>
		new(width / 2 + ((second ? OffsetX : 0) - X - pageWidth / 2) * Scale,
			height / 2 + ((second ? OffsetY : 0) - Y - pageHeight / 2) * Scale);

	// Transient transform of the previous frame during pan/zoom. Both sides use the same camera.
	public (double Left, double Top, double Ratio) Project(ReviewView old, double w, double h,
		double oldWidth, double oldHeight, bool second)
	{
		double ratio = Scale / old.Scale;
		return ((w - oldWidth * ratio) / 2 + (old.X - X + (second ? OffsetX - old.OffsetX : 0)) * Scale,
			(h - oldHeight * ratio) / 2 + (old.Y - Y + (second ? OffsetY - old.OffsetY : 0)) * Scale, ratio);
	}
}

public readonly record struct ReviewInk(uint Color, int Opacity, bool Visible)
{
	// White paper contributes no ink. Multiply the two tints so overlapping lines remain legible.
	public static byte[] Blend(byte[] a, byte[] b, ReviewInk styleA, ReviewInk styleB, CancellationToken token = default)
	{
		if (a.Length != b.Length || a.Length % 4 != 0)
			throw new ArgumentException("Review frames must use the same BGRA grid.");
		var pixels = new byte[a.Length];
		var first = styleA.Table();
		var second = styleB.Table();
		for (int i = 0; i < pixels.Length; i += 4)
		{
			if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
			int x = Brightness(a, i) * 3, y = Brightness(b, i) * 3;
			pixels[i] = (byte)((first[x] * second[y] + 127) / 255);
			pixels[i+1] = (byte)((first[x+1] * second[y+1] + 127) / 255);
			pixels[i+2] = (byte)((first[x+2] * second[y+2] + 127) / 255);
			pixels[i+3] = 255;
		}
		return pixels;
		static int Brightness(byte[] p, int i) => (29 * p[i] + 150 * p[i+1] + 77 * p[i+2] + 128) >> 8;
	}

	private byte[] Table()
	{
		int amount = Visible ? Math.Clamp(Opacity, 0, 100) : 0;
		var result = new byte[768];
		for (int i = 0; i < 256; i++)
			for (int c = 0; c < 3; c++)
			{
				int channel = (byte)(Color >> (c * 8));
				result[i * 3 + c] = (byte)(255 - ((255 - i) * (255 - channel) * amount + 12750) / 25500);
			}
		return result;
	}
}

public sealed partial class PdfDocument
{
	// Review documents are isolated snapshots including all pending managed annotations.
	// Render standard appearances once, without masking the managed ones as in the editing canvas.
	public RenderedBitmap RenderReviewRegion(int pageIndex, double pixelsPerPoint, double left, double top,
		int width, int height, bool editing = false, double angle = 0, bool showAnnotations = true)
	{
		if (width < 1 || height < 1 || width > 8192 || height > 8192 || (long)width * height > 16000000 ||
			!double.IsFinite(pixelsPerPoint) || pixelsPerPoint <= 0 || !double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(angle))
			throw new ArgumentOutOfRangeException(nameof(width));
		nint page = AcquirePage(pageIndex);
		if (page == 0) return default;
		int flags = PdfiumNative.RenderFlags | (showAnnotations ? PdfiumNative.FPDF_RENDER_ANNOT : 0);
		using var mask = editing ? BeginReaderAnnotationRender(pageIndex, ref page, showAnnotations, out flags) : null;
		return RenderRegionWithMatrixOnPageCore(pageIndex, page, pixelsPerPoint * 72, 0, 1,
			-left, -top, width, height, flags, indexed: false, null, reviewAngle: angle);
	}
}
