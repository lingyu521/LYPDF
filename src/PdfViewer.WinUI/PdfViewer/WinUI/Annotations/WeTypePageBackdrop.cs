using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace PdfViewer.WinUI;

// The independent input HWND cannot see through to the XAML visual. Keep only its
// piece of the reader viewport, in screen pixels, for the lifetime of this edit.
internal sealed record WeTypePageBackdrop(RectInt32 Area, byte[] Pixels)
{
    internal static async Task<WeTypePageBackdrop?> CaptureAsync(FrameworkElement viewport, RectInt32 viewportArea, RectInt32 editor)
    {
        // A small gutter covers the extra caret width of the native font.
        int left = Math.Max(viewportArea.X, editor.X - 128);
        int top = Math.Max(viewportArea.Y, editor.Y - 16);
        int right = Math.Min(viewportArea.X + viewportArea.Width, editor.X + editor.Width + 128);
        int bottom = Math.Min(viewportArea.Y + viewportArea.Height, editor.Y + editor.Height + 32);
        int width = right - left, height = bottom - top;
        if (width <= 0 || height <= 0 || (long)width * height > 4_194_304) return null;
        var image = new RenderTargetBitmap();
        // The scaled-size overload applies rasterization scale to its requested size
        // again. Let XAML capture at the visual's native resolution.
        await image.RenderAsync(viewport);
        if (image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
        using var stream = (await image.GetPixelsAsync()).AsStream();
        var pixels = new byte[checked(width * height * 4)];
        int sourceLeft = (int)((long)(left - viewportArea.X) * image.PixelWidth / viewportArea.Width);
        int sourceRight = Math.Min(image.PixelWidth, (int)Math.Ceiling((right - viewportArea.X) * (double)image.PixelWidth / viewportArea.Width));
        if (sourceRight <= sourceLeft) return null;
        byte[]? sourceRow = image.PixelWidth != viewportArea.Width ? new byte[(sourceRight - sourceLeft) * 4] : null;
        for (int row = 0; row < height; row++)
        {
            long sourceY = (long)(top - viewportArea.Y + row) * image.PixelHeight / viewportArea.Height;
            stream.Position = (sourceY * image.PixelWidth + sourceLeft) * 4;
            if (sourceRow == null)
                stream.ReadExactly(pixels, row * width * 4, width * 4);
            else
            {
                stream.ReadExactly(sourceRow);
                for (int col = 0; col < width; col++)
                {
                    int sourceX = (int)((long)(left - viewportArea.X + col) * image.PixelWidth / viewportArea.Width);
                    Buffer.BlockCopy(sourceRow, (sourceX - sourceLeft) * 4, pixels, (row * width + col) * 4, 4);
                }
            }
        }
        return new(new RectInt32(left, top, width, height), pixels);
    }

    // An ordinary brush preserves the EDIT's normal mouse, caret, selection and IME
    // handling throughout the text area, including the spaces between letters.
    internal unsafe nint CreateBrush(RectInt32 window, uint fallbackColor)
    {
        if (window.Width <= 0 || window.Height <= 0 || (long)window.Width * window.Height > 4_194_304) return 0;
        int left = Math.Max(window.X, Area.X), top = Math.Max(window.Y, Area.Y);
        int right = Math.Min(window.X + window.Width, Area.X + Area.Width);
        int bottom = Math.Min(window.Y + window.Height, Area.Y + Area.Height);
        if (right <= left || bottom <= top) return 0;
        int count = window.Width * window.Height;
        uint[] dib = new uint[count + 10];
        dib[0] = 40;                  // BITMAPINFOHEADER followed by top-down BGRA pixels
        dib[1] = (uint)window.Width;
        dib[2] = unchecked((uint)-window.Height);
        dib[3] = 1u | (32u << 16);
        uint rgb = ((fallbackColor & 0xff) << 16) | (fallbackColor & 0xff00) | ((fallbackColor >> 16) & 0xff);
        if (left != window.X || top != window.Y || right != window.X + window.Width || bottom != window.Y + window.Height)
            Array.Fill(dib, rgb, 10, count);
        for (int row = top; row < bottom; row++)
        {
            int from = ((row - Area.Y) * Area.Width + left - Area.X) * 4;
            int to = (10 + (row - window.Y) * window.Width + left - window.X) * 4;
            Buffer.BlockCopy(Pixels, from, dib, to, (right - left) * 4);
        }
        fixed (uint* buffer = dib) return CreateDIBPatternBrushPt((nint)buffer, 0);
    }

    [DllImport("gdi32.dll")] private static extern nint CreateDIBPatternBrushPt(nint dib, uint colorMode);
}
