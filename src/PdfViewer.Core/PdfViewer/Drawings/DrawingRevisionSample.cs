// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;
using PdfViewer.Annotations;

namespace PdfViewer.Drawings;

public sealed record DrawingRevisionSample(AnnotationPageFrame Frame, RenderedBitmap Image)
{
	public const int CheckEdge = 1024;
	public const int AxisEdge = 1440;

	// Caller owns the PDFium gate. Never size a bitmap using just the short side.
	// Extreme aspect ratios are reported as failures instead of creating huge strips.
	internal static int WidthFor(double width, double height, int edge)
	{
		if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
			edge < 1 || edge > AxisEdge) throw new InvalidDataException("Invalid page dimensions.");
		int pixels = (int)Math.Floor(edge * (width / Math.Max(width, height)));
		double rows = Math.Round(pixels * height / width);
		if (pixels < 1 || !double.IsFinite(rows) || rows < 1 || rows > edge)
			throw new InvalidDataException("Unsupported page aspect ratio.");
		return pixels;
	}

	public static DrawingRevisionSample Capture(PdfDocument document, int page, bool forAlignment, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		var (width, height) = document.GetPageSize(page);
		int edge = forAlignment ? AxisEdge : CheckEdge;
		int pixels = WidthFor(width, height, edge);
		var frame = AnnotationPageFrame.Read(document, page);
		if (!frame.IsValid) throw new InvalidDataException("Invalid page geometry.");
		var image = document.RenderThumbnailInteractive(page, pixels, () => token.IsCancellationRequested, showAnnotations: false);
		token.ThrowIfCancellationRequested();
		if (!Valid(image, edge)) throw new IOException("The page preview could not be rendered.");
		return new(frame, image);
	}

	private static bool Valid(RenderedBitmap image, int edge) => image.Width > 0 && image.Height > 0 &&
		image.Width <= edge && image.Height <= edge && image.Pixels?.Length == image.Width * image.Height * 4;

	// Equality is limited to this sampled base drawing and the visible sheet geometry.
	public RevisionDifference Compare(DrawingRevisionSample other, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (!Valid(Image, CheckEdge) || !Valid(other.Image, CheckEdge) || !Frame.IsValid || !other.Frame.IsValid)
			return RevisionDifference.Failed;
		var a = Frame.Frame.CropPage;
		var b = other.Frame.Frame.CropPage;
		if (a.Turns != b.Turns || Math.Abs(a.DisplayWidth * Frame.UserUnit - b.DisplayWidth * other.Frame.UserUnit) > .01 ||
			Math.Abs(a.DisplayHeight * Frame.UserUnit - b.DisplayHeight * other.Frame.UserUnit) > .01 ||
			Image.Width != other.Image.Width || Image.Height != other.Image.Height ||
			!Image.Pixels.AsSpan().SequenceEqual(other.Image.Pixels)) return RevisionDifference.Suspected;
		return RevisionDifference.SampleMatches;
	}
}
