// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace PdfViewer.WinUI;

// Generation changes when the list, document, or content is replaced.
// Equal view requests must not cancel a slow in-flight render of that view.
internal readonly record struct ThumbnailRequest(int Generation, int First, int Last, int Columns,
    int PixelWidth, int DocumentVersion, long AnnotationRevision);

internal static class ThumbnailRendering
{
    // The progressive path can return no pixels on interruption or failure.
    // A cancelled render must never start a non-interruptible fallback.
    internal static RenderedBitmap Read(Func<RenderedBitmap> progressive, Func<RenderedBitmap> fallback,
        Func<bool> shouldYield)
    {
        if (shouldYield()) return default;
        RenderedBitmap bitmap;
        try { bitmap = progressive(); }
        catch (IOException) { bitmap = default; }
        if (shouldYield()) return default;
        if (Complete(bitmap)) return bitmap;
        bitmap = fallback();
        if (shouldYield()) return default;
        if (!Complete(bitmap)) throw new IOException("Thumbnail render produced no complete bitmap.");
        return bitmap;
    }

    private static bool Complete(RenderedBitmap bitmap) =>
        bitmap.Width > 0 && bitmap.Height > 0 && bitmap.Pixels != null &&
        bitmap.Pixels.LongLength == (long)bitmap.Width * bitmap.Height * 4;
}
