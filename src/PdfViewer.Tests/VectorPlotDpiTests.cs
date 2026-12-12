using System.IO.Compression;
using System.Text;
using PdfViewer.Cad;
using Xunit;

namespace PdfViewer.Tests;

public sealed class VectorPlotDpiTests
{
	private static readonly PdfRect A0 = new(0, 0, 2384, 3370);

	[Theory]
	[InlineData("0.12", 19866, 28086, 600)]
	[InlineData("0.06", 39732, 56173, 1200)]
	[InlineData("0.03", 79464, 112346, 2400)]
	[InlineData("0.015", 158929, 224692, 4800)]
	public void ReadsPlotGridFromCompressedPrefix(string scale, int width, int height, int dpi)
	{
		byte[] source = Compress(Header(scale, width, height) + VectorPath + new string(' ', 100_000));
		Assert.Equal(dpi, new VectorPlotDpi.Page(0, source.Length, true, A0, 1).ReadDpi(source));
	}

	[Fact]
	public void UsesPhysicalPageUnitAndAcceptsAnUncompressedStream()
	{
		byte[] source = Encoding.ASCII.GetBytes(Header("0.03", 79464, 112346) + VectorPath);
		Assert.Equal(1200, new VectorPlotDpi.Page(0, source.Length, false, A0, 2).ReadDpi(source));
	}

	[Theory]
	[InlineData(1, 2400)]
	[InlineData(12, null)]
	public void ReadsPhysicalPageContentsWithSupportedDecodeParameters(int predictor, int? dpi)
	{
		byte[] stream = Compress(Header("0.03", 79464, 112346) + VectorPath);
		using var pdf = new MemoryStream();
		Write("%PDF-1.7\n");
		long catalog = pdf.Position;
		Write("1 0 obj\n<</Type /Catalog /Pages 2 0 R>>\nendobj\n");
		long pages = pdf.Position;
		Write("2 0 obj\n<</Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 2384 3370]>>\nendobj\n");
		long page = pdf.Position;
		Write("3 0 obj\n<</Type /Page /Parent 2 0 R /Rotate 270 /Contents [4 0 R]>>\nendobj\n");
		long contents = pdf.Position;
		Write($"4 0 obj\n<</Filter /FlateDecode /DecodeParms <</Predictor {predictor}>> /Length {stream.Length}>>\nstream\n");
		pdf.Write(stream);
		Write("\nendstream\nendobj\n");
		long xref = pdf.Position;
		Write("xref\n0 5\n0000000000 65535 f \n");
		foreach (long offset in new[] { catalog, pages, page, contents })
			Write($"{offset:0000000000} 00000 n \n");
		Write($"trailer\n<</Root 1 0 R /Size 5>>\nstartxref\n{xref}\n%%EOF\n");

		byte[] source = pdf.ToArray();
		var sourcePages = CadPdfPageUnits.ReadVectorPlotPages(source, 1);
		Assert.NotNull(sourcePages);
		Assert.Equal(dpi, Assert.Single(sourcePages)?.ReadDpi(source));

		void Write(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
	}

	[Fact]
	public void RejectsImageOnlyPagesAndUnverifiedLocalTransforms()
	{
		string header = Header("0.03", 79464, 112346);
		Assert.Null(Read(Encoding.ASCII.GetBytes(header + "/Image0 Do Q"), A0));
		Assert.Null(Read(Encoding.ASCII.GetBytes("0.03 0 0 0.03 0 0 cm " + VectorPath), A0));
		Assert.Null(Read(Encoding.ASCII.GetBytes(header.Replace("/GT255", "/GS1") + VectorPath), A0));
		Assert.Null(Read(Encoding.ASCII.GetBytes(header.Replace("0 0 0.03 0", "0 0 0.04 0") + VectorPath), A0));
		Assert.Null(Read(Encoding.ASCII.GetBytes(header + VectorPath), new PdfRect(0, 0, 595, 842)));
	}

	private const string VectorPath = "4 w 1 j 1 J /OC /oc1 BDC q 0 -1 1 0 6 7 cm\n2.5 0 m\n5 4 l\nS Q\n";

	private static string Header(string scale, int width, int height) =>
		$"{scale} 0 0 {scale} 0 0 cm\nq\n0 0 m\n{width} 0 l\n{width} {height} l\n0 {height} l\n0 0 l W n\n" +
		"0 0 0 RG\n0 0 0 rg\n/DeviceGray CS\n/GT255 gs\n";

	private static int? Read(byte[] source, PdfRect paper) => new VectorPlotDpi.Page(0, source.Length, false, paper, 1).ReadDpi(source);

	private static byte[] Compress(string content)
	{
		using var bytes = new MemoryStream();
		using (var stream = new ZLibStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
			stream.Write(Encoding.ASCII.GetBytes(content));
		return bytes.ToArray();
	}
}
