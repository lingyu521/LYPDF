// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using PdfViewer.Cad;

namespace PdfViewer;

// PDF coordinates point upwards. Both boxes are unrotated and in PDF user
// space. Do not apply /UserUnit to a position going back into PDFium.
public readonly record struct PdfPageBox(float Left, float Bottom, float Right, float Top)
{
	public bool IsValid => float.IsFinite(Right - Left) && float.IsFinite(Top - Bottom) &&
		Right > Left && Top > Bottom;
	public double Width => (double)Right - Left;
	public double Height => (double)Top - Bottom;
	public PdfPoint FromPdf(PdfPoint point) => new(point.X - Left, Top - point.Y);
	public PdfPoint ToPdf(PdfPoint point) => new(Left + point.X, Top - point.Y);

	public bool TryToPdf(PdfRect region, out PdfRect result)
	{
		result = default;
		double left = Left + region.X;
		double bottom = Top - region.Y - region.Height;
		if (!IsValid || !double.IsFinite(left) || !double.IsFinite(bottom) ||
			!double.IsFinite(left + region.Width) || !double.IsFinite(bottom + region.Height) ||
			region.Width <= 0 || region.Height <= 0)
			return false;
		result = new PdfRect(left, bottom, region.Width, region.Height);
		return true;
	}

	internal PdfiumNative.FS_RECTF Native => new() { left = Left, bottom = Bottom, right = Right, top = Top };
	internal static PdfPageBox FromNative(PdfiumNative.FS_RECTF box) =>
		new(box.left, box.bottom, box.right, box.top);

	internal static bool TryReadVisible(nint page, out PdfiumNative.FS_RECTF bounds)
	{
		bounds = default;
		return page != 0 && PdfiumNative.FPDF_GetPageBoundingBox(page, out bounds) && FromNative(bounds).IsValid;
	}

	public static PdfPageBox ReadVisible(nint page) =>
		TryReadVisible(page, out var bounds) ? FromNative(bounds) : throw new IOException("无法读取页面可见范围。");

	internal static PdfPageBox ReadDirectMedia(nint page) =>
		PdfiumNative.FPDFPage_GetMediaBox(page, out var l, out var b, out var r, out var t)
			? new(Math.Min(l, r), Math.Min(b, t), Math.Max(l, r), Math.Max(b, t)) : default;

	internal static PdfPageBox FromMedia(PdfRect? rect) => rect is { } r
		? new((float)r.X, (float)r.Y, (float)(r.X + r.Width), (float)(r.Y + r.Height)) : default;
}

public readonly record struct PdfPageGeometry(PdfPageBox Media, PdfPageBox Visible, int Rotation)
{
	public bool HasValidCrop => Media.IsValid && Visible.IsValid &&
		Visible.Left >= Media.Left - 0.1 && Visible.Right <= Media.Right + 0.1 &&
		Visible.Bottom >= Media.Bottom - 0.1 && Visible.Top <= Media.Top + 0.1;
	public RegionBookmarkPage Frame => new(Visible.Width, Visible.Height, Rotation);
	public PdfPoint VisibleOffset => Media.FromPdf(new(Visible.Left, Visible.Top));
	public Ocr.OcrPageFrame OcrFrame => new(Media.Left, Media.Bottom, Media.Width, Media.Height,
		Visible.Left, Visible.Bottom, Visible.Width, Visible.Height, Rotation);
}

public sealed partial class PdfDocument
{
	private volatile CadPdfPageUnits.PageTree? _sourceGeometry;
	private readonly bool _needsPageTree;
	private CadPdfPageUnits.PageTree? OriginalGeometry => _sourcePageOrderChanged ? null : _sourceGeometry;
	private readonly PdfPageBox[] _visibleBoxes;
	private readonly PdfPageBox[] _mediaBoxes;

	// Display and pointer paths only read managed values. A cropped or rotated
	// view is never used as evidence of the actual paper size for export.
	public PdfPageBox GetVisibleBox(int index) => _visibleBoxes[index].IsValid
		? _visibleBoxes[index] : throw new IOException("无法读取页面可见范围。");

	private PdfPageBox KnownMediaBox(int index) => _mediaBoxes[index].IsValid
		? _mediaBoxes[index] : PdfPageBox.FromMedia(OriginalGeometry?.MediaBoxes[index] ?? CadPdfPageUnits.CachedMediaBox(this, index));

	// Call under the PDFium gate. Resolve inherited values from the nearest
	// ancestor once per document revision, only when real paper bounds matter.
	public PdfPageGeometry GetPageGeometry(int index)
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		var visible = GetVisibleBox(index);
		var media = KnownMediaBox(index);
		if (!media.IsValid)
			media = PdfPageBox.FromMedia(CadPdfPageUnits.ReadMediaBox(this, index));
		if (!media.IsValid)
			throw new IOException("无法读取页面纸张范围。");
		return new PdfPageGeometry(media, visible, GetPageRotation(index));
	}

	// Called by the reader when binding the document, inside the PDFium gate.
	// Headless renderers and temporary drawing copies need no extra snapshot.
	public void PreparePhysicalGeometry()
	{
		if (!_needsPageTree || _sourceGeometry != null || _sourcePageOrderChanged || HasSignatures)
			return;
		// A full save just to expand an object stream is expensive on large drawings.
		// Accept only complete page trees consistent with PDFium's direct boxes.
		if (CanReuseOriginalForReading && _input is { } input &&
			CadPdfPageUnits.TryReadSourceGeometry(input.Bytes, PageCount, packedGeometry: true) is { } source &&
			MatchesPaperSizes(source))
		{
			_sourceGeometry = source;
			return;
		}
		_sourceGeometry = CadPdfPageUnits.ReadGeometry(this);
	}

	private bool MatchesPaperSizes(CadPdfPageUnits.PageTree source)
	{
		for (int i = 0; i < PageCount; i++)
		{
			var paper = PdfPageBox.FromMedia(source.MediaBoxes[i]);
			if (!paper.IsValid || (_mediaBoxes[i].IsValid && paper != _mediaBoxes[i]))
				return false;
		}
		return true;
	}

	public double GetPageUserUnit(int index)
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		return OriginalGeometry?.Units[index] ?? CadPdfPageUnits.Read(this)[index];
	}

	public double GetCachedUserUnit(int index) => OriginalGeometry?.Units[index] ?? CadPdfPageUnits.CachedUnit(this, index) ?? 1;
}
