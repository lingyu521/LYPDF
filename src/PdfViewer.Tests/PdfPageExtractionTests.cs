// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfPageExtractionTests
{
	[Fact]
	public void OrderedPhysicalPagesAreUniqueAndZeroBased()
	{
		var map = PdfPageExtraction.MapPages(8, [7, 3, 4, 5]);
		Assert.Equal(0, map[7]);
		Assert.Equal(3, map[5]);
		foreach (int[] invalid in new int[][] { [], [2, 2], [-1], [8], [0, 8] })
			Assert.Equal("Selection", Assert.Throws<PdfExtractionException>(() =>
				PdfPageExtraction.MapPages(8, invalid)).Code);
	}

	[Theory]
	[InlineData(BookmarkView.XYZ, 3, true)]
	[InlineData(BookmarkView.XYZ, 2, false)]
	[InlineData(BookmarkView.FitR, 4, false)]
	[InlineData(BookmarkView.Fit, 0, true)]
	[InlineData(BookmarkView.FitBH, 1, true)]
	[InlineData(BookmarkView.Unknown, 0, false)]
	public void DestinationHasCorrectNumberAndKindOfNullableParameters(BookmarkView view, int count, bool valid)
	{
		var destination = new BookmarkDestination { View = view, NullableParameters = new double?[count] };
		var target = new PdfLinkTarget(PdfLinkKind.Page, 0, Destination: destination);
		Assert.Equal(valid, PdfPageExtraction.CanPreserve(target, 2));
		Assert.False(PdfPageExtraction.CanPreserve(target with { Page = 2 }, 2));
	}

	[Fact]
	public void OnlyPassiveStandardUriActionsAreEligible()
	{
		Assert.True(PdfPageExtraction.CanPreserve(new(PdfLinkKind.Uri, Address: "https://example.invalid"), 1));
		Assert.False(PdfPageExtraction.CanPreserve(new(PdfLinkKind.Uri, Address: "file:///x"), 1));
		Assert.False(PdfPageExtraction.CanPreserve(new(PdfLinkKind.Other, ActionType: "Launch"), 1));
	}
}

#if LYPDF_EXTRACTION_NATIVE
// Normal platform-neutral test runs do not deploy the native runtime. Run the
// integration cases with the locked LYpdfium runtime next to the test assembly.
public sealed class ExtractionRuntimeFactAttribute : FactAttribute
{
	public ExtractionRuntimeFactAttribute()
	{
		if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
			!File.Exists(Path.Combine(AppContext.BaseDirectory, "LYpdfium.dll")))
			Skip = "Requires the Windows x64 LYpdfium runtime.";
	}
}

[CollectionDefinition("Page extraction PDFium", DisableParallelization = true)]
public sealed class ExtractionRuntimeCollection { }

[Collection("Page extraction PDFium")]
public sealed class PdfPageExtractionNativeTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("pdf-extract-test-").FullName;
	private string Target => Path.Combine(_folder, "result.pdf");

	public PdfPageExtractionNativeTests() => PdfiumNative.FPDF_InitLibrary();

	public void Dispose()
	{
		PdfiumNative.FPDF_DestroyLibrary();
		File.Delete(Target);
		Directory.Delete(_folder);
	}

	[ExtractionRuntimeFact]
	public void PreservesOrderViewsLinksAndAncestorWithoutItsOldDestination()
	{
		byte[] bytes = Sample();
		using var source = new PdfDocument(bytes);
		int[] pages = [0, 2];
		var plan = PdfPageExtraction.Preflight(source, pages, true);
		pages[0] = 1;
		plan.Pages[0] = 1;
		Assert.Equal(new[] { 0, 2 }, plan.Pages);
		Assert.False(plan.RequiresBookmarkOmission);
		Assert.Equal(1, plan.DroppedLinkCount);
		Assert.Equal(new[] { 0 }, plan.DroppedLinkPages);
		Assert.Equal("Confirmation", Assert.Throws<PdfExtractionException>(() =>
			PdfPageExtraction.Write(source, plan, Target, false)).Code);
		Assert.False(File.Exists(Target));
		PdfPageExtraction.Write(source, plan, Target, true);
		using var result = new PdfDocument(Target);
		Assert.Equal(2, result.PageCount);
		Assert.Equal("001", result.GetPageLabel(0));
		Assert.Equal("001", result.GetPageLabel(1));
		Assert.Equal(source.GetPageGeometry(2), result.GetPageGeometry(1));
		var group = Assert.Single(result.GetBookmarksTree());
		Assert.Equal(-1, group.Page);
		var child = Assert.Single(group.Children);
		Assert.Equal(1, child.Page);
		Assert.Equal(BookmarkView.XYZ, child.Destination!.View);
		Assert.Equal(new double?[] { null, 125, 2 }, child.Destination.NullableParameters);
		var links = PdfLinks.ReadPage(result, 0);
		Assert.Equal(2, links.Count);
		Assert.Equal(1, links[0].Target.Page);
		Assert.Equal(BookmarkView.FitH, links[0].Target.Destination!.View);
		Assert.Single(links[0].Quads);
		Assert.Equal("https://example.invalid/test", links[1].Target.Address);
		Assert.Equal(0, Assert.Single(PdfLinks.ReadPage(result, 1)).Target.Page);
		Assert.Equal(3, PdfLinks.ReadPage(source, 0).Count);
		Assert.Equal(bytes, source.GetOriginalBytes());
	}

	[ExtractionRuntimeFact]
	public void ReversedNamedDestinationAndUnlabeledPagesKeepNativeNumbering()
	{
		using var source = new PdfDocument(Sample(labels: false, link: "/Dest /Third"));
		var plan = PdfPageExtraction.Preflight(source, [2, 0, 1], false);
		Assert.Equal(0, plan.DroppedLinkCount);
		PdfPageExtraction.Write(source, plan, Target, false);
		using var result = new PdfDocument(Target);
		Assert.Empty(result.GetBookmarksTree());
		Assert.Empty(result.GetPageLabel(0));
		Assert.Equal(-1, File.ReadAllBytes(Target).AsSpan().IndexOf("/PageLabels"u8));
		Assert.Equal(0, PdfLinks.ReadPage(result, 1)[0].Target.Page);
		Assert.Equal(2, PdfLinks.ReadPage(result, 1)[1].Target.Page);
		Assert.Equal(1, Assert.Single(PdfLinks.ReadPage(result, 0)).Target.Page);
	}

	[ExtractionRuntimeFact]
	public void ComplexBookmarksRequireExplicitNewPlan()
	{
		using var source = new PdfDocument(Sample(bookmark: "/A << /S /URI /URI (https://example.invalid) >>"));
		var first = PdfPageExtraction.Preflight(source, [2, 0, 1], true);
		Assert.True(first.RequiresBookmarkOmission);
		Assert.Equal("Bookmark", Assert.Throws<PdfExtractionException>(() =>
			PdfPageExtraction.Write(source, first, Target, true)).Code);
		Assert.False(File.Exists(Target));
		var next = PdfPageExtraction.Preflight(source, [2, 0, 1], false);
		PdfPageExtraction.Write(source, next, Target, true);
		using var result = new PdfDocument(Target);
		Assert.Empty(result.GetBookmarksTree());
	}

	[ExtractionRuntimeFact]
	public void RejectsAmbiguousChainedOrUnknownLinksBeforeWriting()
	{
		foreach (string link in new[]
		{
			"/A << /S /GoTo /D [5 0 R /Fit] /Next << /S /URI /URI (https://example.invalid) >> >>",
			"/A << /S /GoTo /D [5 0 R /Fit] >> /Dest [4 0 R /Fit]",
			"/Dest [5 0 R /Fit] /AA << >>",
			"/Dest /Missing",
			"/A << /S /GoToR /D [0 /Fit] /F (another.pdf) >>"
		})
		{
			using var doc = new PdfDocument(Sample(link: link));
			var error = Assert.Throws<PdfExtractionException>(() => PdfPageExtraction.Preflight(doc, [0, 2], false));
			Assert.Equal("Link", error.Code);
			Assert.Equal(new[] { 0 }, error.Pages);
			Assert.False(File.Exists(Target));
		}
	}

	[ExtractionRuntimeFact]
	public void OnlySelectedWidgetsBlockButSignatureProtectsWholeDocument()
	{
		using var form = new PdfDocument(Sample(widget: true));
		var error = Assert.Throws<PdfExtractionException>(() => PdfPageExtraction.Preflight(form, [2, 1], false));
		Assert.Equal("Widget", error.Code);
		Assert.Equal(new[] { 1 }, error.Pages);
		var plan = PdfPageExtraction.Preflight(form, [0, 2], false);
		PdfPageExtraction.Write(form, plan, Target, true);
		using var signed = new PdfDocument(Sample(widget: true, signed: true));
		Assert.Equal("Signed", Assert.Throws<PdfExtractionException>(() =>
			PdfPageExtraction.Preflight(signed, [0, 2], false)).Code);
	}

	[ExtractionRuntimeFact]
	public void CancellationDuringReadbackLeavesNoFileAndNoOverwriteIsAllowed()
	{
		using var source = new PdfDocument(Sample());
		var plan = PdfPageExtraction.Preflight(source, [1, 2, 0], true);
		using var stop = new CancellationTokenSource();
		Assert.Throws<OperationCanceledException>(() => PdfPageExtraction.Write(source, plan, Target, false,
			stop.Token, (count, _) => { if (count == 1) stop.Cancel(); }));
		Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
		File.WriteAllText(Target, "keep");
		Assert.ThrowsAny<IOException>(() => PdfPageExtraction.Write(source, plan, Target, false));
		Assert.Equal("keep", File.ReadAllText(Target));
	}

	[ExtractionRuntimeFact]
	public void PlanIsBoundToSameUnchangedDocumentAndNewPlanIncludesUnsavedRotation()
	{
		using var doc = new PdfDocument(Sample());
		using var peer = new PdfDocument(Sample());
		var plan = PdfPageExtraction.Preflight(doc, [1], false);
		Assert.Equal("Changed", Assert.Throws<PdfExtractionException>(() =>
			PdfPageExtraction.Write(peer, plan, Target, true)).Code);
		doc.SetPageRotation(1, 2);
		Assert.Equal("Changed", Assert.Throws<PdfExtractionException>(() =>
			PdfPageExtraction.Write(doc, plan, Target, true)).Code);
		Assert.False(File.Exists(Target));
		PdfPageExtraction.Write(doc, PdfPageExtraction.Preflight(doc, [1], false), Target, false);
		using var result = new PdfDocument(Target);
		Assert.Equal(2, result.GetPageRotation(0));
		Assert.Equal("A", result.GetPageLabel(0));
	}

	private static byte[] Sample(bool labels = true, string link = "/A << /S /GoTo /D [5 0 R /FitH null] >>",
		string bookmark = "/A << /S /GoTo /D [5 0 R /XYZ null 125 2] >>", bool widget = false, bool signed = false)
	{
		string numbering = labels ? "/PageLabels << /Nums [0 << /P (001) >> 1 << /P (A) >> 2 << /P (001) >>] >>" : "";
		string form = widget ? "/AcroForm << /Fields [14 0 R] >>" : "";
		string[] objects = [
			$"<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R /Dests << /Third [5 0 R /FitH null] >> {numbering} {form} >>",
			"<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] /MediaBox [0 0 300 200] /Resources << >> >>",
			"<< /Type /Page /Parent 2 0 R /Annots [9 0 R 10 0 R 11 0 R 12 0 R] >>",
			$"<< /Type /Page /Parent 2 0 R {(widget ? "/Annots [14 0 R]" : "")} >>",
			"<< /Type /Page /Parent 2 0 R /CropBox [10 20 280 160] /Rotate 90 /Annots [13 0 R] >>",
			"<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 2 >>",
			"<< /Title (Parent) /Dest [4 0 R /Fit] /Parent 6 0 R /First 8 0 R /Last 8 0 R /Count 1 >>",
			$"<< /Title (Child) /Parent 7 0 R {bookmark} >>",
			"<< /Type /Annot /Subtype /Square /Rect [30 30 80 80] /Contents (stay) /NM (test) >>",
			$"<< /Type /Annot /Subtype /Link /Rect [10 120 90 140] /QuadPoints [10 120 90 120 90 140 10 140] {link} >>",
			"<< /Type /Annot /Subtype /Link /Rect [10 90 90 110] /Dest [4 0 R /Fit] >>",
			"<< /Type /Annot /Subtype /Link /Rect [10 60 90 80] /A << /S /URI /URI (https://example.invalid/test) >> >>",
			"<< /Type /Annot /Subtype /Link /Rect [15 30 90 50] /Dest [3 0 R /Fit] >>",
			$"<< /Type /Annot /Subtype /Widget /FT /Sig /Rect [10 40 60 60] /P 4 0 R /T (Sign) {(signed ? "/V 15 0 R" : "")} >>",
			"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Contents <0102> /ByteRange [0 1 4 5] >>"
		];
		var text = new StringBuilder("%PDF-1.7\n");
		var xref = new StringBuilder($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
		for (int i = 0; i < objects.Length; i++)
		{
			xref.Append($"{text.Length:D10} 00000 n \n");
			text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
		}
		int offset = text.Length;
		text.Append(xref).Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{offset}\n%%EOF\n");
		return Encoding.ASCII.GetBytes(text.ToString());
	}
}
#endif
