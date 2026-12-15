using System;
using System.Runtime.InteropServices;
using static PdfViewer.PdfiumNative;

namespace PdfViewer.Annotations;

// Revu stores a pasted image as a Square with an image object in its normal
// appearance. Only adopt the single, axis-aligned raster form we can reproduce.
internal sealed record RevuImageInterop(byte[] Pixels, int Width, int Height, int Turn, uint Stroke, double Border)
{
	internal const long DocumentBudget = 192L * 1024 * 1024;
	internal static RevuImageInterop? Read(nint document, nint page, nint annotation, long budget)
	{
		if (FPDFAnnot_GetSubtype(annotation) != FPDF_ANNOT_SQUARE ||
			AnnotPdfReader.StringValue(annotation, "IT", 64) != "SquareImage" ||
			FPDFAnnot_HasKey(annotation, "Image") == 0 || FPDFAnnot_HasKey(annotation, "OC") != 0 ||
			FPDFAnnot_HasKey(annotation, "Measure") != 0 || FPDFAnnot_HasKey(annotation, "AS") != 0 ||
			FPDFAnnot_HasKey(annotation, "BE") != 0 || FPDFAnnot_HasKey(annotation, "BM") != 0 ||
			FPDFAnnot_HasKey(annotation, "CA") != 0 || FPDFAnnot_HasKey(annotation, "ca") != 0 ||
			!RevuMarkupInterop.IsUnrotated(annotation, "Rotation") || !RevuMarkupInterop.IsUnrotated(annotation, "Rotate") ||
			FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 || FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2 ||
			FPDFAnnot_GetRect(annotation, out var rect) == 0 || !Valid(rect) ||
			FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			!float.IsFinite(style.Width) || style.Width is < 0 or > 200 || style.Fill != 0)
			return null;
		int count = FPDFAnnot_GetObjectCount(annotation);
		if (count != (style.Width > 0 ? 2 : 1) ||
			(count == 2 && FPDFPageObj_GetType(FPDFAnnot_GetObject(annotation, 0)) != 2)) return null;
		nint image = FPDFAnnot_GetObject(annotation, count - 1);
		if (image == 0 || FPDFPageObj_GetType(image) != 3 ||
			FPDFImageObj_GetImagePixelSize(image, out uint w, out uint h) == 0 ||
			w is 0 or > 32768 || h is 0 or > 32768 || (long)w * h * 4 > Math.Min(64L * 1024 * 1024, budget) ||
			FPDFPageObj_GetMatrix(image, out var original) == 0) return null;
		int turn = (original.a, original.b, original.c, original.d) switch
		{
			(> 0, 0, 0, > 0) => 0, (0, > 0, < 0, 0) => -90,
			(< 0, 0, 0, < 0) => 180, (0, < 0, > 0, 0) => 90, _ => -1
		};
		if (turn == -1) return null;

		// The transient appearance object lives only on this annotation handle.
		// Render at the original pixel size so soft masks survive. Never commit
		// the temporary matrix to the PDF or scale the result up from a preview.
		var identity = new FS_MATRIX { a = w, d = h };
		if (FPDFPageObj_SetMatrix(image, ref identity) == 0) return null;
		nint bitmap = 0;
		try
		{
			bitmap = FPDFImageObj_GetRenderedBitmap(document, page, image);
			if (bitmap == 0 || FPDFBitmap_GetWidth(bitmap) != w || FPDFBitmap_GetHeight(bitmap) != h ||
				FPDFBitmap_GetFormat(bitmap) != 4) return null;
			int stride = FPDFBitmap_GetStride(bitmap), row = (int)w * 4;
			nint data = FPDFBitmap_GetBuffer(bitmap);
			if (data == 0 || stride < row || (long)stride * h > int.MaxValue) return null;
			var pixels = new byte[row * (int)h];
			for (int y = 0; y < h; y++) Marshal.Copy(data + y * stride, pixels, y * row, row);
			return new(pixels, (int)w, (int)h, turn, style.Stroke, style.Width);
		}
		finally
		{
			if (bitmap != 0) FPDFBitmap_Destroy(bitmap);
			FPDFPageObj_SetMatrix(image, ref original);
		}
	}

	private static bool Valid(FS_RECTF rect) =>
		float.IsFinite(rect.left + rect.bottom + rect.right + rect.top) &&
		rect.right - rect.left is > 0 and <= 100000 && rect.top - rect.bottom is > 0 and <= 100000;

	internal AnnotSpec Create(nint annotation, double pageHeight)
	{
		if (FPDFAnnot_GetRect(annotation, out var rect) == 0 || !Valid(rect))
			throw new System.IO.InvalidDataException("Invalid image annotation bounds.");
		var box = new PdfRect(rect.left, pageHeight - rect.top, (double)rect.right - rect.left, (double)rect.top - rect.bottom);
		return new AnnotSpec
		{
			Type = "stamp", IsImageAnnotation = true, StampLabel = "Image",
			Id = AnnotPdfReader.StringValue(annotation, "NM", 512),
			Author = AnnotPdfReader.StringValue(annotation, "T", 8192),
			Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch,
			Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536),
			RasterBgra = Pixels, RasterW = Width, RasterH = Height, VectorRotation = Turn,
			Pts = [new(box.X, box.Y), new(box.X + box.Width, box.Y + box.Height)], StampBox = box,
			OriginalWidthPt = Width * .75, OriginalHeightPt = Height * .75,
			KeepAspectRatio = true, ImageOutline = Border > 0,
			Color = Stroke == 0 ? AnnotSpec.DefaultStrokeColor : Stroke, Thickness = Border > 0 ? Border : AnnotSpec.DefaultStrokePoints
		};
	}
}
