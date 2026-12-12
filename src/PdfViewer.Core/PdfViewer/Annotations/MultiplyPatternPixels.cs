namespace PdfViewer.Annotations;

public sealed record MultiplyPatternPixels(byte[] Pixels, int Width, int Height, double Left, double Top, double PixelsPerPoint);
