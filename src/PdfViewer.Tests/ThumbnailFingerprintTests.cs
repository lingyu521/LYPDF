using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ThumbnailFingerprintTests
{
    [Fact]
    public void KeyTracksOrderStyleAndMutableImageBytes()
    {
        var a = new AnnotSpec { RasterBgra = [0, 20, 0, 255] };
        var b = new AnnotSpec { RasterBgra = a.RasterBgra };
        string Key() => AnnotationSaveState.PageFingerprint([a, b]);
        string saved = Key();
        Assert.Equal(64, saved.Length);
        Assert.NotEqual(saved, AnnotationSaveState.PageFingerprint([b, a]));
        a.RasterBgra[1]++;
        Assert.NotEqual(saved, Key());
        a.RasterBgra[1]--;
        Assert.Equal(saved, Key());
        b.Thickness *= 2;
        Assert.NotEqual(saved, Key());
        b.Thickness /= 2;
        Assert.Equal(saved, Key());
    }

    [Fact]
    public void NullEmptyAndSwappedAssetsAreDifferent()
    {
        var a = new AnnotSpec();
        string Key() => AnnotationSaveState.PageFingerprint([a]);
        string missing = Key();
        a.RasterBgra = [];
        string raster = Key();
        Assert.NotEqual(missing, raster);
        a.RasterBgra = null;
        a.VectorPdf = [];
        Assert.NotEqual(raster, Key());
        a.VectorPdf = [1];
        string vector = Key();
        a.VectorPdf[0] = 2;
        Assert.NotEqual(vector, Key());
    }
}
