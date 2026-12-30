// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ExternalDeletionTests
{
	private static ExternalPdfAnnotation Callout => new(0, 1, PdfiumNative.FPDF_ANNOT_FREETEXT,
		new(10, 10, 80, 20), "", "test", "", 0);

	[Fact]
	public void OnlyNativeInventoryRowsCanBeDeleted()
	{
		Assert.True(ExternalDeletionTarget.Eligible(Callout));
		Assert.False(Callout.CanDelete);
		Assert.False(Callout.CanAdopt);
		Assert.False(Callout.CanEditContents);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(32)]
	[InlineData(64)]
	[InlineData(128)]
	[InlineData(512)]
	public void VisibilityAndAllThreeLocksAreProtected(int flags) =>
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { Flags = flags | 4 }));

	[Theory]
	[InlineData(2)]  // Link
	[InlineData(16)] // Popup
	[InlineData(17)] // File attachment
	[InlineData(20)] // Widget
	[InlineData(24)] // Watermark
	[InlineData(28)] // Redaction
	public void NonReviewObjectsAreProtected(int subtype) =>
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { Subtype = subtype }));

	[Fact]
	public void RelatedAndHelperObjectsAreProtected()
	{
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { IsReply = true }));
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { GroupParentIndex = 0 }));
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { Subtype = 5, Author = "AutoCAD SHX Text" }));
		Assert.False(ExternalDeletionTarget.Eligible(Callout with { Area = default }));
	}
}

#if LYPDF_ANNOTATION_NATIVE
// Explicit, offline integration run with the locked Windows x64 runtime alongside the test DLL.
[CollectionDefinition("External deletion PDFium", DisableParallelization = true)]
public sealed class ExternalDeletionCollection { }

[Collection("External deletion PDFium")]
public sealed class ExternalDeletionNativeTests : IDisposable
{
	private readonly IDisposable _gate = PdfiumGate.Enter();
	public ExternalDeletionNativeTests() => PdfiumNative.FPDF_InitLibrary();

	public void Dispose()
	{
		PdfiumNative.FPDF_DestroyLibrary();
		_gate.Dispose();
	}

	[Fact]
	public void UnnamedCalloutNeedsNoAdoptionAndUndoSnapshotStaysIntact()
	{
		using var source = new PdfDocument(Sample());
		var original = source.ReadExternalAnnotations();
		var item = original[0];
		Assert.True(source.CanDeleteExternalAnnotations([item]));
		Assert.False(item.CanAdopt);
		Assert.False(item.CanEditContents);
		byte[] before = source.SerializeSnapshot("snapshot");
		using var copy = new PdfDocument(before);
		Assert.Equal(original, copy.ReadExternalAnnotations());
		copy.DeleteExternalAnnotations([item]);
		Assert.Null(copy.LoadedExternalAnnotations);
		Assert.Equal("keep", Assert.Single(copy.ReadExternalAnnotationsOnPage(0)).Contents);
		using var after = new PdfDocument(copy.SerializeSnapshot("save"));
		Assert.Equal(2, after.PageCount);
		Assert.Equal(1, Assert.Single(after.ReadExternalAnnotationsOnPage(0)).Index);
		Assert.Single(PdfLinks.ReadPage(after, 0));
		Assert.Equal("other page", Assert.Single(after.ReadExternalAnnotationsOnPage(1)).Contents);
		using var undo = new PdfDocument(before);
		Assert.Equal(original, undo.ReadExternalAnnotations());
		Assert.Equal(3, source.ReadExternalAnnotations().Count);
	}

	[Fact]
	public void MultiplePagesAndSlotsDeleteInReverseOrderWithoutFollowingNames()
	{
		using var source = new PdfDocument(Sample(extra: "/NM (same)"));
		var rows = source.ReadExternalAnnotations();
		using var copy = new PdfDocument(source.SerializeSnapshot("snapshot"));
		copy.DeleteExternalAnnotations([rows[0], rows[2], rows[1]]);
		using var after = new PdfDocument(copy.SerializeSnapshot("save"));
		Assert.Empty(after.ReadExternalAnnotations());
		Assert.Single(PdfLinks.ReadPage(after, 0));
	}

	[Theory]
	[InlineData("/F 128")]
	[InlineData("/F 64")]
	[InlineData("/F 512")]
	[InlineData("/GroupNesting [(x)]")]
	[InlineData("/IRT 7 0 R /RT /Group")]
	[InlineData("/IRT 7 0 R")]
	[InlineData("/RT /R")]
	[InlineData("/Popup 6 0 R")]
	[InlineData("/PV_Spec (invalid)")]
	[InlineData("/StructParent 1")]
	[InlineData("/NM (neighbor)")]
	public void ProtectedOrAmbiguousItemsCannotJoinBatch(string extra)
	{
		using var source = new PdfDocument(Sample(extra));
		var rows = source.ReadExternalAnnotations();
		Assert.False(rows[0].CanDelete);
		using var copy = new PdfDocument(source.SerializeSnapshot("snapshot"));
		Assert.Throws<InvalidOperationException>(() => copy.DeleteExternalAnnotations([rows[^1], rows[0]]));
		Assert.Equal(3, copy.ReadExternalAnnotations().Count);
	}

	[Theory]
	[InlineData("/Subtype /Text /IRT 5 0 R /F 2")]
	[InlineData("/Subtype /Text /IRT 5 0 R /RT /Group")]
	[InlineData("/Subtype /Popup /Parent 5 0 R")]
	[InlineData("/Subtype /Text /PV_ParentId (root) /F 32")]
	public void ReverseRelationshipsProtectedEvenWhenChildIsHidden(string relative)
	{
		using var doc = new PdfDocument(Sample(extra: "/NM (root)", second: relative));
		Assert.False(doc.ReadExternalAnnotationsOnPage(0)[0].CanDelete);
	}

	[Fact]
	public void WrongSessionOldVersionAndInventedSlotsAreRejected()
	{
		using var source = new PdfDocument(Sample());
		using var copy = new PdfDocument(source.SerializeSnapshot("snapshot"));
		var item = source.ReadExternalAnnotations()[0];
		Assert.False(copy.CanDeleteExternalAnnotations([item]));
		Assert.False(source.CanDeleteExternalAnnotations([item, item]));
		Assert.False(source.CanDeleteExternalAnnotations([]));
		Assert.False(source.CanDeleteExternalAnnotations([item with { Index = 1 }]));
		Assert.Throws<InvalidOperationException>(() => source.DeleteExternalAnnotations([item]));
		source.SetPageRotation(0, 2);
		Assert.False(source.CanDeleteExternalAnnotations([item]));
		Assert.Throws<InvalidOperationException>(() => copy.DeleteExternalAnnotations([item]));
		Assert.Equal(3, copy.ReadExternalAnnotations().Count);
	}

	[Fact]
	public void PreflightRejectsStaleNameAppearanceOrSlotBeforeRemovingAnyPage()
	{
		using var source = new PdfDocument(Sample());
		var rows = source.ReadExternalAnnotations();
		foreach (var bytes in new[] { Sample(extra: "/NM (new)"), Sample(paint: "Q q"),
			Sample(firstPage: "7 0 R 6 0 R 5 0 R"), Sample(secondPage: "8 0 R 5 0 R"),
			Sample(other: "/IRT 5 0 R /F 2"), Sample(other: "/Contents (changed)") })
		{
			using var copy = new PdfDocument(bytes);
			var before = copy.ReadExternalAnnotations();
			Assert.Throws<InvalidOperationException>(() => copy.DeleteExternalAnnotations([rows[0], rows[2]]));
			Assert.Equal(0, copy.ContentVersion);
			using var after = new PdfDocument(copy.SerializeSnapshot("save"));
			Assert.Equal(before, after.ReadExternalAnnotations());
		}
	}

	[Fact]
	public void RejectsRepeatedObjectAndCrossPageReferencesEvenForSingleSelection()
	{
		foreach (var bytes in new[] { Sample(firstPage: "5 0 R 6 0 R 5 0 R"), Sample(secondPage: "8 0 R 5 0 R"),
			Sample(other: "/IRT 5 0 R /F 2") })
		{
			using var source = new PdfDocument(bytes);
			using var copy = new PdfDocument(source.SerializeSnapshot("snapshot"));
			Assert.Throws<InvalidOperationException>(() => copy.DeleteExternalAnnotations([source.ReadExternalAnnotations()[0]]));
			Assert.Equal(0, copy.ContentVersion);
		}
	}

	[Fact]
	public void SignedDocumentCannotSupplyOrReceiveDeletion()
	{
		using var signed = new PdfDocument(Sample(signed: true));
		using var plain = new PdfDocument(Sample());
		Assert.True(signed.HasSignatures);
		Assert.False(signed.ReadExternalAnnotations()[0].CanDelete);
		Assert.Throws<InvalidOperationException>(() => signed.DeleteExternalAnnotations([plain.ReadExternalAnnotations()[0]]));
	}

	private static byte[] Sample(string extra = "", string firstPage = "5 0 R 6 0 R 7 0 R", string secondPage = "8 0 R",
		string second = "/Subtype /Square /NM (neighbor) /Contents (keep)", string other = "/Contents (other page)",
		string paint = "q Q", bool signed = false)
	{
		string form = signed ? "/AcroForm << /Fields [10 0 R] >>" : "";
		string[] objects = [
			$"<< /Type /Catalog /Pages 2 0 R {form} >>",
			"<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 200] /Resources << >> >>",
			$"<< /Type /Page /Parent 2 0 R /Annots [{firstPage}] >>",
			$"<< /Type /Page /Parent 2 0 R /Annots [{secondPage}] >>",
			$"<< /Type /Annot /Subtype /FreeText /IT /FreeTextCallout /Rect [10 10 90 30] /CL [10 10 30 20 40 20] /Contents (test) /AP << /N 9 0 R >> {extra} >>",
			"<< /Type /Annot /Subtype /Link /Rect [10 80 90 100] /Dest [4 0 R /Fit] >>",
			$"<< /Type /Annot /Rect [100 10 120 30] {second} >>",
			$"<< /Type /Annot /Subtype /Text /Rect [10 10 90 30] /NM (same) {other} >>",
			$"<< /Type /XObject /Subtype /Form /BBox [0 0 80 20] /Length {paint.Length} >>\nstream\n{paint}\nendstream",
			"<< /Type /Annot /Subtype /Widget /FT /Sig /Rect [10 40 60 60] /P 4 0 R /T (Sign) /V 11 0 R >>",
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
