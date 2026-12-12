using System;
using System.IO;
using System.Linq;
using PdfViewer.Ocr;
namespace PdfViewer.Services.Ocr;

// Explicit opt-in for a trimmed title-block drawing number, never global line OCR.
public static class TinyDrawingNumberPadding
{
    public const string Version = "TINYNUMPAD-0001@0.1.0";
    public static bool IsEnabled(string modelVersion, string? fieldKey,
        OcrRecognitionMode mode, bool trimmed) =>
        modelVersion == "ppocrv6-tiny@1.0.0" && fieldKey == "drawingNumber" &&
        mode == OcrRecognitionMode.SingleLine && trimmed;

    public sealed record Prepared(OcrBitmap Bitmap, int SourceWidth, int SourceHeight, int LeftPadding)
    {
        public bool Applied => LeftPadding > 0;
        // Pixel edge coordinates: 0..Width and 0..Height, consistent with IOcrLineEngine.
        public OcrResult ToSource(OcrResult result)
        {
            if (!Applied) return result;
            PdfPoint Map(PdfPoint point)
            {
                if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                    throw new InvalidDataException("Non-finite line OCR geometry.");
                return new PdfPoint(Math.Clamp(point.X - LeftPadding, 0, SourceWidth),
                    Math.Clamp(point.Y, 0, SourceHeight));
            }
            return result with { Lines = result.Lines.Select(line =>
                line with { Quad = line.Quad.Select(Map).ToArray() }).ToArray() };
        }
    }

    public static Prepared Prepare(OcrBitmap source, string modelVersion, string? fieldKey,
        OcrRecognitionMode mode, bool trimmed)
    {
        if (!IsEnabled(modelVersion, fieldKey, mode, trimmed))
            return new(source, source.Width, source.Height, 0);
        int width = source.Width, height = source.Height;
        if (width < 1 || height < 1 || width > 4096 || height > 4096 ||
            (long)width * height > 4100000 || source.Bgra.LongLength != (long)width * height * 4)
            throw new ArgumentException("Invalid OCR raster budget.");
        // Wide lines already have sufficient CTC context; leave legacy SHX numbers intact.
        if ((long)width >= (long)height * 3) return new(source, width, height, 0);
        int requested = Math.Clamp(height / 2, 4, 256);
        int available = Math.Min((4096 - width) / 2, (int)((4100000L / height - width) / 2));
        int padding = Math.Min(requested, Math.Max(0, available));
        if (padding == 0) return new(source, width, height, 0);
        int paddedWidth = width + padding * 2;
        byte[] pixels = new byte[paddedWidth * height * 4];
        Array.Fill(pixels, byte.MaxValue);
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(source.Bgra, y * width * 4, pixels,
                (y * paddedWidth + padding) * 4, width * 4);
        return new(new OcrBitmap(pixels, paddedWidth, height), width, height, padding);
    }
}
