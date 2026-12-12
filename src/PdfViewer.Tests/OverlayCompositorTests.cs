using PdfViewer;
using Xunit;
using DisplayMode = PdfViewer.OverlayCompositor.DisplayMode;

namespace PdfViewer.Tests;

public class OverlayCompositorTests
{
    private const byte Ar = 183, Ag = 28, Ab = 28;
    private const byte Br = 27, Bg = 94, Bb = 32;

    [Theory]
    [InlineData(DisplayMode.Blend, 19, 10, 3)]
    [InlineData(DisplayMode.Screen, 190, 111, 56)]
    public void FullCoverageCompositesAndKeepsIndividualInks(DisplayMode mode, int red, int green, int blue)
    {
        // Both inks, only A, only B and bare paper.
        byte[] pixels = Compose([255, 255, 0, 0], [255, 0, 255, 0], mode);

        Assert.Equal((red, green, blue, 255), Pixel(pixels, 0));
        Assert.Equal(((int)Ar, (int)Ag, (int)Ab, 255), Pixel(pixels, 1));
        Assert.Equal(((int)Br, (int)Bg, (int)Bb, 255), Pixel(pixels, 2));
        Assert.Equal((255, 255, 255, 255), Pixel(pixels, 3));
    }

    [Theory]
    [InlineData(DisplayMode.Blend, 120, 96, 79)]
    [InlineData(DisplayMode.Screen, 163, 121, 92)]
    public void AntialiasedOverlapCompositesBothInks(DisplayMode mode, int red, int green, int blue)
    {
        Assert.Equal((red, green, blue, 255), Pixel(Compose([128], [128], mode), 0));
    }

    [Fact]
    public void SupportedDisplayModesKeepTheirPersistedIds()
    {
        Assert.Equal(new[] { 0, 2 }, Enum.GetValues<DisplayMode>().Select(mode => (int)mode));
    }

    private static byte[] Compose(byte[] a, byte[] b, DisplayMode mode) =>
        OverlayCompositor.Compose(a, b, Ar, Ag, Ab, Br, Bg, Bb, mode);

    private static (int R, int G, int B, int A) Pixel(byte[] pixels, int index) =>
        (pixels[index * 4 + 2], pixels[index * 4 + 1], pixels[index * 4], pixels[index * 4 + 3]);
}
