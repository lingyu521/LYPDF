// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfViewer.Cad;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PackedGeometryTests
{
    [Fact]
    public void ReaderResolvesInheritedPaperAndIndirectUnitFromPackedObjects()
    {
        var sample = Drawing();
        Assert.Null(CadPdfPageUnits.TryReadSourceGeometry(sample, 1));
        var tree = CadPdfPageUnits.TryReadSourceGeometry(sample, 1, packedGeometry: true);
        Assert.NotNull(tree);
        Assert.Equal(2.5, Assert.Single(tree.Units));
        Assert.Equal(new PdfRect(-10, -15, 610, 815), Assert.Single(tree.MediaBoxes));
        Assert.Null(CadPdfPageUnits.TryReadSourceGeometry(sample, 2, packedGeometry: true));
    }

    [Theory]
    [InlineData("previous")]
    [InlineData("encrypted")]
    [InlineData("hybrid")]
    [InlineData("size")]
    [InlineData("index")]
    [InlineData("slot")]
    [InlineData("self")]
    [InlineData("first")]
    [InlineData("many")]
    [InlineData("generation")]
    [InlineData("unit")]
    [InlineData("filter")]
    [InlineData("badZlib")]
    [InlineData("truncated")]
    [InlineData("overrun")]
    [InlineData("tooLarge")]
    public void UnsupportedOrInvalidDataRequestsTheExistingSnapshotFallback(string fault)
    {
        Assert.Null(CadPdfPageUnits.TryReadSourceGeometry(Drawing(fault), 1, packedGeometry: true));
    }

    private static byte[] Drawing(string fault = "")
    {
        using var pdf = new MemoryStream();
        void Text(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
        static byte[] Zip(byte[] data)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZLibStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
                zip.Write(data);
            return bytes.ToArray();
        }
        Text("%PDF-1.7\n");
        int root = (int)pdf.Length;
        Text("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        int packed = (int)pdf.Length;
        string pages = "<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [-10 -15 600 800] >> ";
        string page = $"<< /Type /Page /Parent 2 0 R /UserUnit 4 {(fault == "generation" ? 1 : 0)} R >> ";
        string header = $"2 0 3 {pages.Length} 4 {pages.Length + page.Length} ";
        byte[] data = Zip(Encoding.ASCII.GetBytes(header + pages + page +
            (fault == "unit" ? "0 " : "2.5 ") + (fault == "tooLarge" ? new string(' ', 2_097_152) : "")));
        if (fault == "badZlib") data[0] = 0;
        Text($"5 0 obj\n<< /Type /ObjStm /N {(fault == "many" ? 5000 : 3)} " +
             $"/First {(fault == "first" ? 1 : header.Length)} /Filter /FlateDecode /Length {data.Length} >>\nstream\n");
        pdf.Write(data);
        Text("\nendstream\nendobj\n");
        int xref = (int)pdf.Length;
        using var rows = new MemoryStream();
        byte[] previous = new byte[7];
        void Row(byte type, int field, ushort slot, byte filter = 2)
        {
            var row = new byte[7];
            row[0] = type;
            BinaryPrimitives.WriteInt32BigEndian(row.AsSpan(1), field);
            BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(5), slot);
            rows.WriteByte(filter);
            for (int i = 0; i < row.Length; i++)
            {
                int prediction = filter switch { 1 => i == 0 ? 0 : row[i - 1], 2 => previous[i], _ => 0 };
                rows.WriteByte(unchecked((byte)(row[i] - prediction)));
            }
            previous = row;
        }
        Row(0, 0, 65535, 0);
        Row(1, root, 0, 1);
        Row(2, 5, 0);
        Row(2, fault == "self" ? 3 : 5, (ushort)(fault == "slot" ? 0 : 1));
        Row(2, 5, 2);
        Row(1, packed, 0);
        if (fault != "truncated") Row(1, xref, 0, (byte)(fault == "filter" ? 9 : 2));
        if (fault == "overrun") Row(0, 0, 0);
        byte[] index = Zip(rows.ToArray());
        string extra = fault switch
        {
            "previous" => "/Prev 1", "encrypted" => "/Encrypt 1 0 R", "hybrid" => "/XRefStm 10", _ => ""
        };
        Text($"6 0 obj\n<< /Type /XRef /Root 1 0 R /Size {(fault == "size" ? 200001 : 7)} " +
             $"/Index [0 {(fault == "index" ? 6 : 7)}] /W [1 4 2] {extra} /Filter /FlateDecode " +
             $"/DecodeParms << /Predictor 12 /Columns 7 >> /Length {index.Length} >>\nstream\n");
        pdf.Write(index);
        Text($"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
