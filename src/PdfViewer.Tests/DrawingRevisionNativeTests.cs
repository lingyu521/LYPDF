// SPDX-License-Identifier: GPL-3.0-only
#if LYPDF_EXTRACTION_NATIVE
using System.Text;
using PdfViewer.Drawings;
using Xunit;

namespace PdfViewer.Tests;

[Collection("Page extraction PDFium")]
public sealed class DrawingRevisionNativeTests
{
	[ExtractionRuntimeFact]
	public void MatchReorderedLabelsAndCheckInkWithoutTouchingTheOriginalBooks()
	{
		byte[] oldData = Book(false), newData = Book(true);
		using var gate = PdfiumGate.Enter();
		PdfiumNative.FPDF_InitLibrary();
		try
		{
			using var old = new PdfDocument(oldData);
			using var newer = new PdfDocument(newData);
			var book = new DrawingRevisionBook([old.GetPageLabel(0), old.GetPageLabel(1)],
				[newer.GetPageLabel(0), newer.GetPageLabel(1)]);
			Assert.Equal(1, book[0].New);
			Assert.Equal(0, book[1].New);
			foreach (var row in book.Rows.ToArray())
			{
				var a = DrawingRevisionSample.Capture(old, row.Pair.Source, false, default);
				var b = DrawingRevisionSample.Capture(newer, row.Pair.Target!.Value, false, default);
				Assert.InRange(a.Image.Pixels.Length, 4, 1024 * 1024 * 4);
				book.SetDifference(row, a.Compare(b, default));
			}
			Assert.Equal(RevisionDifference.SampleMatches, book[0].Difference);
			Assert.Equal(RevisionDifference.Suspected, book[1].Difference);
			var axis = DrawingRevisionSample.Capture(old, 0, true, default);
			Assert.Equal(1440, axis.Image.Height);
			Assert.Throws<OperationCanceledException>(() => DrawingRevisionSample.Capture(old, 1, false, new(true)));
			Assert.Equal(oldData, old.GetOriginalBytes());
			Assert.Equal(newData, newer.GetOriginalBytes());
		}
		finally { PdfiumNative.FPDF_DestroyLibrary(); }
	}

	private static byte[] Book(bool newer)
	{
		static string Ink(int x)
		{
			string content = $"0 0 0 rg {x} 30 60 90 re f";
			return $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";
		}
		var labels = newer ? "(B) >> 1 << /P (A)" : "(A) >> 1 << /P (B)";
		string[] objects = [
			$"<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /P {labels} >>] >> >>",
			"<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 600] /Resources << >> >>",
			"<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>",
			"<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>",
			Ink(newer ? 160 : 40), Ink(newer ? 40 : 100)
		];
		var pdf = new StringBuilder("%PDF-1.7\n");
		var table = new StringBuilder($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
		for (int i = 0; i < objects.Length; i++)
		{
			table.Append($"{pdf.Length:D10} 00000 n \n");
			pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
		}
		int offset = pdf.Length;
		pdf.Append(table).Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{offset}\n%%EOF\n");
		return Encoding.ASCII.GetBytes(pdf.ToString());
	}
}
#endif
