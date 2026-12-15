using Xunit;

namespace PdfViewer.Tests;

public sealed class ReaderDisplayTests
{
    [Theory]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re ")]
    [InlineData("\r\n1 1 1 RG 0 w -11.3 .4 5.6 2 re\n")]
    public void BareRectanglePathHasNoPaintOperator(string ap)
    {
        Assert.True(PdfDocument.IsUnpaintedRectangle(ap));
    }

    [Theory]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re S")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re f")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re B*")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re \0 S")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re /Im0 Do")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re W n")]
    [InlineData("1 1 1 RG 0 w 10 11 25 33 re 10 10 20 20 re")]
    [InlineData("1 1 1 RG 0 w 10 11 25 re")]
    [InlineData("BT (A) Tj ET 1 1 1 RG 0 w 10 11 25 33 re")]
    [InlineData("")]
    public void PaintedUnrecognizedAndAmbiguousStreamsStayInTheReader(string ap)
    {
        Assert.False(PdfDocument.IsUnpaintedRectangle(ap));
    }
}
