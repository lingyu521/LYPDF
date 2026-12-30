// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationPageApplyPlanTests
{
	private static readonly AnnotationPageFrame Sheet = new(new OcrPageFrame(0, 0, 800, 520, 0, 0, 800, 520, 0));
	private static readonly DateTime Created = new(2026, 1, 2, 3, 4, 5);
	private static readonly int[] Targets = [.. Enumerable.Range(0, 70).Reverse(), 1, 2, 67];

	private static AnnotSpec Mark(int id) => new()
	{
		Id = $"item-{id}", GroupId = "origin", Pts = [new(170, 205), new(290, 325)], Note = "原有问题"
	};

	private static AnnotSpec Picture(int size)
	{
		var item = Mark(0);
		item.Type = "snapshot";
		item.RasterW = item.RasterH = size;
		item.RasterBgra = new byte[4 * size * size];
		item.RasterBgra[0] = 135;
		return item;
	}

	[Fact]
	public void ImageGroupAcross69PagesKeepsOneHistoryAssetAndIndependentWritableCopies()
	{
		var photo = Picture(512);
		List<AnnotSpec> group = [photo, Mark(1), Mark(2)];
		long previousBytes = 2L * AnnotationClipboard.Encode(group).Length * 69;
		Assert.True(previousBytes > AnnotationPageApplyPlan.MaxSerializedBytes);
		var source = AnnotationPageApplyPlan.Capture(group);
		Assert.Equal(3, source.Count);
		Assert.InRange(source.FrozenBytes, 1048576, 1048576 + 8192);
		photo.RasterBgra![0] = 9;
		photo.Pts.Clear();
		var plan = AnnotationPageApplyPlan.Create(source, 0, 70, Targets, Created);
		Assert.Equal(Enumerable.Range(1, 69), plan.Select(row => row.Page));
		var groups = new HashSet<string>();
		var ids = new HashSet<string>();
		foreach (var row in plan)
		{
			var items = row.CreateItems();
			Assert.Equal(3, items.Count);
			Assert.True(row.Ids.SetEquals(items.Select(x => x.Id)));
			Assert.NotEqual("origin", items[0].GroupId);
			Assert.True(groups.Add(items[0].GroupId!));
			Assert.All(items, item =>
			{
				Assert.True(ids.Add(item.Id));
				Assert.Equal(items[0].GroupId, item.GroupId);
				Assert.Equal(Created, item.Created);
			});
			Assert.Equal(135, items[0].RasterBgra![0]);
			items[0].RasterBgra![0] = 27;
			items[0].Note = "changed";
			items[0].Pts[0] = default;
		}
		Assert.Equal(207, ids.Count);
		Assert.Equal(69, groups.Count);
		var replay = plan[0].CreateItems();
		Assert.True(plan[0].Ids.SetEquals(replay.Select(item => item.Id)));
		Assert.Equal(135, replay[0].RasterBgra![0]);
		Assert.Equal("原有问题", replay[0].Note);
		Assert.Equal(new PdfPoint(170, 205), replay[0].Pts[0]);
		Assert.Equal(9, photo.RasterBgra[0]);
	}

	[Fact]
	public void LargeOrdinaryGroupFitsEvenWithMoreThanTenThousandMembers()
	{
		var source = AnnotationPageApplyPlan.Capture(Enumerable.Range(1, 150).Select(Mark).ToList());
		var plan = AnnotationPageApplyPlan.Create(source, 0, 70, Targets, Created,
			Targets.Distinct().ToDictionary(page => page, _ => Sheet));
		Assert.Equal(69, plan.Count);
		var members = plan.SelectMany(p => p.CreateItems()).ToArray();
		Assert.Equal(10350, members.Length);
		Assert.Equal(10350, members.Select(item => item.Id).Distinct().Count());
		Assert.Equal(69, members.Select(item => item.GroupId).Distinct().Count());
		Assert.Equal(10000, AnnotationPageApplyPlan.MaxCopies);
		Assert.Equal(128L * 1024 * 1024, AnnotationPageApplyPlan.MaxSerializedBytes);
	}

	[Fact]
	public void RotationScaleGroupsRepliesAndCreationDatesSurviveReplay()
	{
		var first = Mark(0);
		first.Locked = true;
		var reply = Mark(1);
		reply.Type = "reply";
		reply.ParentId = first.Id;
		reply.Created = Created.AddYears(-2);
		var nested = Mark(2);
		nested.Type = "reply";
		nested.ParentId = reply.Id;
		var rotated = new AnnotationPageFrame(new(10, 20, 550, 840, 20, 50, 520, 800, 1), 2);
		var frames = new Dictionary<int, AnnotationPageFrame> { [2] = Sheet, [0] = rotated, [1] = Sheet };
		var source = AnnotationPageApplyPlan.Capture([first, reply, nested]);
		var plan = AnnotationPageApplyPlan.Create(source, 2, 3, [2, 0, 1, 1], Created, frames);
		var items = plan[0].CreateItems();
		var corners = first.Pts.Select(p => AnnotationPagePlacement.Map(p, Sheet, rotated)).ToArray();
		Assert.Equal(new PdfPoint(corners.Min(p => p.X), corners.Min(p => p.Y)), items[0].Pts[0]);
		Assert.Equal(first.Thickness / 2, items[0].Thickness);
		Assert.False(items[0].Locked);
		Assert.True(first.Locked);
		Assert.Equal(items[0].Id, items[1].ParentId);
		Assert.Equal(items[1].Id, items[2].ParentId);
		Assert.Equal(reply.Created, items[1].Created);
		var same = plan[1].CreateItems();
		Assert.Equal(first.Pts, same[0].Pts);
		Assert.NotEqual(items[0].GroupId, same[0].GroupId);
		string expected = AnnotationClipboard.Encode(items);
		items[0].GroupId = null;
		items[1].ParentId = null;
		items[2].Pts.Clear();
		Assert.Equal(expected, AnnotationClipboard.Encode(plan[0].CreateItems()));
		Assert.Equal(expected, plan[0].Payload);
	}

	[Fact]
	public void WritableVectorAndRasterDataNeverAliasesSourceOtherPagesOrHistory()
	{
		var item = Picture(32);
		item.VectorPdf = [8, 7, 6, 5];
		var old = AnnotationClipboard.Encode([item]);
		var plan = AnnotationPageApplyPlan.Create(old, 0, 3, [1, 2], Created);
		var one = plan[0].CreateItems()[0];
		var two = plan[1].CreateItems()[0];
		one.VectorPdf![0] = 77;
		one.RasterBgra![0] = 46;
		var redo = plan[0].CreateItems()[0];
		Assert.Equal(one.Id, redo.Id);
		Assert.Equal(item.VectorPdf, two.VectorPdf);
		Assert.Equal(item.VectorPdf, redo.VectorPdf);
		Assert.Equal(item.RasterBgra, two.RasterBgra);
		Assert.Equal(item.RasterBgra, redo.RasterBgra);
		var migrated = new AnnotationPageCopy(1, old, new HashSet<string> { item.Id });
		migrated.CreateItems()[0].VectorPdf![0] = 0;
		Assert.Equal(old, migrated.Payload);
		Assert.Equal(8, migrated.CreateItems()[0].VectorPdf![0]);
	}

	[Fact]
	public void LargeVectorAndPreviewShareARecipeAcross69Targets()
	{
		var image = Picture(512);
		image.VectorPdf = new byte[2 * 1024 * 1024];
		image.VectorPdf[^1] = 21;
		var source = AnnotationPageApplyPlan.Capture([image, Mark(1)]);
		var plan = AnnotationPageApplyPlan.Create(source, 0, 70, Targets, Created);
		Assert.Equal(69, plan.Count);
		Assert.InRange(source.FrozenBytes, 3 * 1024 * 1024, 3 * 1024 * 1024 + 8192);
		Assert.Equal(21, plan[^1].CreateItems()[0].VectorPdf![^1]);
	}

	[Fact]
	public void BudgetReportsAFeasibleCountForSimpleMembers()
	{
		var source = AnnotationPageApplyPlan.Capture(Enumerable.Range(1, 1000).Select(Mark).ToList());
		var error = Assert.Throws<AnnotationPageApplyLimitException>(() =>
			AnnotationPageApplyPlan.Create(source, 0, 1001, Enumerable.Range(1, 1000), Created));
		Assert.Equal("Copies", error.Reason);
		Assert.Equal(AnnotationPageApplyPlan.MaxAppliedCopies / 1000, error.MaxTargetPages);
	}

	[Fact]
	public void WritableImageCostAndExpensiveMetadataStillBlockAnUnsafeBatch()
	{
		var longText = Mark(0);
		longText.Note = new string('x', 720000);
		foreach (var item in new[] { Picture(2048), longText })
		{
			var source = AnnotationPageApplyPlan.Capture([item]);
			var error = Assert.Throws<AnnotationPageApplyLimitException>(() =>
				AnnotationPageApplyPlan.Create(source, 0, 70, Targets, Created));
			Assert.Equal("Memory", error.Reason);
			Assert.InRange(error.MaxTargetPages, 1, 68);
			Assert.Single(AnnotationPageApplyPlan.Create(source, 0, 70, [0, 1, 1], Created));
		}
	}

	[Fact]
	public void SourceAndEveryDestinationRemainValidated()
	{
		var self = Mark(0);
		self.ParentId = self.Id;
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Capture([self]));
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Capture([Mark(1), Mark(1)]));
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Capture([]));
		var badImage = Picture(16);
		badImage.RasterH++;
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Capture([badImage]));
		var source = AnnotationPageApplyPlan.Capture([Mark(1)]);
		Assert.Empty(AnnotationPageApplyPlan.Create(source, 0, 1, [0], Created));
		Assert.Throws<ArgumentOutOfRangeException>(() => AnnotationPageApplyPlan.Create(source, 0, 2, [2], Created));
		var frames = new Dictionary<int, AnnotationPageFrame> { [0] = Sheet, [1] = Sheet };
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Create(source, 0, 3, [1, 2], Created, frames));
		frames[2] = Sheet with { UserUnit = 0.000001 };
		Assert.Throws<InvalidDataException>(() => AnnotationPageApplyPlan.Create(source, 0, 3, [1, 2], Created, frames));
	}

#if LYPDF_ANNOTATION_NATIVE
	[Fact]
	public void Saved70SheetBookRetainsEveryGroupAndReusesPackedMedia()
	{
		using var gate = PdfiumGate.Enter();
		PdfiumNative.FPDF_InitLibrary();
		try
		{
			using var book = new PdfDocument(Sheets(70));
			var picture = Picture(512);
			picture.VectorPdf = Sheets(1);
			List<AnnotSpec> original = [picture, Mark(1), Mark(2)];
			var pages = new Dictionary<int, List<AnnotSpec>> { [0] = original };
			var frames = Enumerable.Range(0, 70).ToDictionary(i => i, i => AnnotationPageFrame.Read(book, i));
			var plan = AnnotationPageApplyPlan.Create(AnnotationPageApplyPlan.Capture(original), 0, 70, Targets, Created, frames);
			foreach (var row in plan) pages.Add(row.Page, row.CreateItems());
			var delta = AnnotationSaveState.Empty.Apply(book, AnnotationSaveState.Capture(pages), pages);
			Assert.Equal(210, delta.Added);
			using var saved = new PdfDocument(book.SerializeSnapshot("save"));
			var loaded = AnnotPdfReader.Read(saved);
			Assert.Equal(70, loaded.Count);
			Assert.Equal(70, loaded.Values.Select(group => group[0].GroupId).Distinct().Count());
			Assert.Equal(210, loaded.Values.SelectMany(group => group).Select(a => a.Id).Distinct().Count());
			foreach (var (index, members) in pages)
			{
				Assert.Equal(members.Select(a => (a.Id, a.GroupId)), loaded[index].Select(a => (a.Id, a.GroupId)));
				Assert.Same(loaded[0][0].RasterBgra, loaded[index][0].RasterBgra);
				Assert.Same(loaded[0][0].VectorPdf, loaded[index][0].VectorPdf);
			}
			Assert.True(picture.RasterBgra!.AsSpan().SequenceEqual(loaded[0][0].RasterBgra));
			Assert.True(picture.VectorPdf.AsSpan().SequenceEqual(loaded[0][0].VectorPdf));
		}
		finally { PdfiumNative.FPDF_DestroyLibrary(); }
	}

	private static byte[] Sheets(int count)
	{
		nint doc = PdfiumNative.FPDF_CreateNewDocument();
		try
		{
			for (int i = 0; i < count; i++)
			{
				nint page = PdfiumNative.FPDFPage_New(doc, i, 800, 520);
				try
				{
					if (count != 1) continue;
					nint path = PdfiumNative.FPDFPageObj_CreateNewRect(10, 10, 80, 40);
					Assert.NotEqual(0, PdfiumNative.FPDFPageObj_SetFillColor(path, 0, 128, 128, 255));
					Assert.NotEqual(0, PdfiumNative.FPDFPath_SetDrawMode(path, 1, false));
					Assert.NotEqual(0, PdfiumNative.FPDFPage_InsertObject(page, path));
					Assert.NotEqual(0, PdfiumNative.FPDFPage_GenerateContent(page));
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
			}
			using var stream = new MemoryStream();
			Assert.True(PdfiumSave.SaveTo(doc, stream).ok);
			return stream.ToArray();
		}
		finally { PdfiumNative.FPDF_CloseDocument(doc); }
	}
#endif
}
