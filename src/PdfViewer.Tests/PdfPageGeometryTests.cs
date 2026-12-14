// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using PdfViewer.Annotations;
using PdfViewer.Cad;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfPageGeometryTests
{
    [Theory]
    [InlineData(0, 20, 35)]
    [InlineData(1, 405, 20)]
    [InlineData(2, 290, 405)]
    [InlineData(3, 35, 290)]
    public void ViewAndOcrUseTheSameVisibleOriginOnce(int turns, double x, double y)
    {
        var geometry = new PdfPageGeometry(new(-90, -110, 480, 650), new(100, 140, 410, 580), turns);
        Assert.True(geometry.HasValidCrop);
        Assert.Equal(new PdfPoint(190, 70), geometry.VisibleOffset);
        var visible = new PdfPoint(20, 35);
        var native = geometry.Visible.ToPdf(visible);
        Assert.Equal(new PdfPoint(120, 545), native);
        Assert.Equal(visible, geometry.Visible.FromPdf(native));
        var media = geometry.Media.FromPdf(native);
        Assert.Equal(new PdfPoint(210, 105), media);
        Assert.Equal(new PdfRect(x, y, 0, 0), geometry.OcrFrame.ToDisplay(new(media.X, media.Y, 0, 0)));
        Assert.Equal(media, geometry.OcrFrame.FromDisplay(x, y));
        Assert.True(geometry.Visible.TryToPdf(new(20, 35, 100, 90), out var target));
        Assert.Equal(new PdfRect(120, 455, 100, 90), target);
    }

    [Fact]
    public void NearestAncestorWinsAndUnitsOnlyChangePhysicalMeasurements()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Pages /Parent 2 0 R /Kids [4 0 R] /Count 1 /MediaBox 5 0 R >>",
            "<< /Type /Page /Parent 3 0 R /CropBox [100 140 410 580] /UserUnit 2.5 >>",
            "[-90 -110 480 650]"
        ];
        var data = new StringBuilder("%PDF-1.5\n");
        var table = new StringBuilder("xref\n0 6\n0000000000 65535 f \n");
        for (int i = 0; i < objects.Length; i++)
        {
            table.Append(data.Length.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            data.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int start = data.Length;
        data.Append(table).Append($"trailer\n<< /Root 1 0 R /Size 6 >>\nstartxref\n{start}\n%%EOF\n");
        byte[] bytes = Encoding.ASCII.GetBytes(data.ToString());
        var tree = CadPdfPageUnits.TryReadSourceGeometry(bytes, 1);
        Assert.NotNull(tree);
        Assert.Null(CadPdfPageUnits.TryReadSourceGeometry(bytes, 2));
        Assert.Equal(new PdfRect(-90, -110, 570, 760), tree.MediaBoxes[0]);
        double unit = Assert.Single(tree.Units);
        Assert.Equal(2.5, unit);
        var scale = MeasurementScale.FromRatio(100, unit);
        Assert.Equal(6350, 72 * scale.MillimetresPerPoint, 7);
        Assert.Equal(100, scale.RatioDenominator(unit), 7);
        Assert.Throws<ArgumentOutOfRangeException>(() => scale.RatioDenominator(0));
    }

    [Fact]
    public void RejectsMissingAndInconsistentBounds()
    {
        Assert.False(new PdfPageGeometry(new(0, 0, 50, 50), new(5, 0, 52, 50), 0).HasValidCrop);
        Assert.False(new PdfPageBox(-float.MaxValue, 0, float.MaxValue, 5).IsValid);
        Assert.False(PdfPageBox.TryReadVisible(0, out _));
        Assert.Null(CadPdfPageUnits.TryReadSourceGeometry("%PDF-1.7"u8.ToArray(), 1));
    }
}
