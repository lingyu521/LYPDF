using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunPageReplacementProbeAsync(string directory)
	{
		string result = System.IO.Path.Combine(directory, "page-replacement.json");
		try
		{
			string target = System.IO.Path.Combine(directory, "一层副本.pdf");
			string source = System.IO.Path.Combine(directory, "二层副本.pdf");
			const string originalLabel = "L1-原页";
			const string originalBookmark = "保留的目标页书签";
			const string foreignNote = "foreign note on original page";
			byte[] sourceBytes = File.ReadAllBytes(source);
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument doc = new(target);
				nint page = doc.OpenPage(0);
				try
				{
					nint annotation = PdfiumNative.FPDFPage_CreateAnnot(page, 1);
					try
					{
						var rect = new PdfiumNative.FS_RECTF { left = 100, right = 120, bottom = 100, top = 120 };
						RegionCheck(annotation != IntPtr.Zero && PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) != 0 &&
							PdfiumNative.FPDFAnnot_SetStringValue(annotation, "Contents", foreignNote) != 0, "create external target annotation");
					}
					finally
					{
						if (annotation != IntPtr.Zero) PdfiumNative.FPDFPage_CloseAnnot(annotation);
					}
				}
				finally
				{
					doc.ClosePage(page);
				}
				BookmarkObjects.Write(doc.DocPtr, [new OutlineItem { Title = originalBookmark, Page = 0 }], doc.PageCount);
				AtomicFile.Write(target, SnapshotBytes(doc)!);
				RegionCheck(PdfPageLabels.WritePageLabels(target, [new PageLabelRule { PageIndex = 0, Prefix = originalLabel }], 1),
					"create custom original page label");
			}
			RegionCheck(await OpenPdfAsync(source), "open real layered source");
			TabSession sourceSession = _s;
			AnnotSpec incoming = new() { Type = "line", Pts = [new(260, 300), new(320, 320)], Note = "来自二层的批注" };
			CommitSpec(incoming);
			RegionCheck(await OpenPdfAsync(target), "open annotated original page");
			TabSession targetSession = _s;
			AnnotSpec original = new() { Type = "rect", Pts = [new(130, 130), new(210, 180)], GroupId = "target-group", Note = "一层现场批注" };
			AnnotSpec reply = new() { Type = "reply", Pts = [new(150, 145)], ParentId = original.Id, Text = "保留的批注回复" };
			AnnotsHere.AddRange([original, reply]);
			AfterAnnotChange();
			byte[] targetBefore = File.ReadAllBytes(target);
			RenderedBitmap sourceBase;
			RenderedBitmap targetBase;
			PdfLayer[] sourceLayers;
			PdfLayer[] targetLayers;
			using (await PdfiumGate.EnterAsync())
			{
				sourceLayers = PdfLayers.Read(sourceSession.Doc!).ToArray();
				targetLayers = PdfLayers.Read(targetSession.Doc!).ToArray();
				RegionCheck(sourceLayers.Length > 0, "the screenshot source genuinely has layers");
				sourceBase = sourceSession.Doc!.Render(0, 0.13, 0);
				targetBase = targetSession.Doc!.Render(0, 0.13, 0);
			}
			RegionCheck(!sourceBase.Pixels.SequenceEqual(targetBase.Pixels), "the two drawing pages have different content");

			Task dialog = ShowReplacePagesAsync(0, [0]);
			ContentDialog? active = null;
			await RegionWaitAsync(() =>
			{
				active = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>()
					.FirstOrDefault(item => TypographyVisuals(item).OfType<TextBox>().Any(box => box.Name == "ReplacementSourcePath"));
				return active != null;
			}, "replacement dialog is visible");
			TypographyVisuals(active!).OfType<TextBox>().Single(box => box.Name == "ReplacementSourcePath").Text = source;
			InvokeRegionButton(TypographyVisuals(active!).OfType<Button>().Single(button => button.Name == "PrimaryButton"));
			await RegionWaitAsync(() => dialog.IsCompleted ||
				TypographyVisuals(active!).OfType<TextBlock>().Any(block => block.Name == "ReplacementError" && block.Text.Length > 0),
				"replacement dialog finishes");
			if (!dialog.IsCompleted)
			{
				throw new InvalidOperationException(TypographyVisuals(active!).OfType<TextBlock>().Single(block => block.Name == "ReplacementError").Text);
			}
			await dialog;
			RegionCheck(targetBefore.SequenceEqual(File.ReadAllBytes(target)), "replacement does not write until Save");
			await VerifyReplacementAsync(targetSession.Doc!);
			await targetSession.Undo.UndoAsync();
			using (await PdfiumGate.EnterAsync())
			{
				RegionCheck(_doc.Render(0, 0.13, 0).Pixels.SequenceEqual(targetBase.Pixels) && AnnotsHere.Count == 2 &&
					AnnotsHere.Any(spec => spec.Id == original.Id), "undo restores original content and unsaved target annotations");
			}
			await targetSession.Undo.RedoAsync();
			await VerifyReplacementAsync(targetSession.Doc!);
			RegionCheck(await SaveCurrentPdfAsync(), "ordinary saving the replaced drawing: " + TxtStatus.Text);
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument reopened = new(target);
				await VerifyReplacementCoreAsync(reopened);
			}
			RegionCheck(sourceBytes.SequenceEqual(File.ReadAllBytes(source)), "source file is not rewritten");
			await VerifyCropRollbackAsync(directory);
			bool layeredInsert = File.Exists(System.IO.Path.Combine(directory, "屋顶副本.pdf"));
			if (layeredInsert)
				await VerifyLayeredInsertAsync(directory, source, targetBefore, originalLabel, originalBookmark, incoming);

			File.WriteAllText(result, JsonSerializer.Serialize(new
			{
				Passed = true, Source = System.IO.Path.GetFileName(source), SourceLayers = sourceLayers.Length,
				ReplacementDialog = true, PixelIdenticalToSource = true, BothLayerCatalogs = true,
				ExistingNativeComment = true, UnsavedTargetAnnotations = true, ImportedSourceAnnotation = true,
				IdentityAndReply = true, OriginalLabelAndBookmark = true, UndoRedo = true, SavedReadBack = true,
				CropRollback = true, LayeredMultiInsert = layeredInsert, InsertRollback = layeredInsert
			}));
			Environment.Exit(0);

			async Task VerifyReplacementAsync(PdfDocument doc)
			{
				using (await PdfiumGate.EnterAsync())
				{
					await VerifyReplacementCoreAsync(doc);
				}
			}

			Task VerifyReplacementCoreAsync(PdfDocument doc)
			{
				RegionCheck(doc.PageCount == 1 && doc.GetPageLabel(0) == originalLabel &&
					doc.GetBookmarksTree().Any(item => item.Title == originalBookmark && item.Page == 0), "original page identity, label and bookmark");
				RegionCheck(doc.Render(0, 0.13, 0).Pixels.SequenceEqual(sourceBase.Pixels), "visible page content matches imported source pixel for pixel");
				var layers = PdfLayers.Read(doc);
				RegionCheck(layers.Count >= sourceLayers.Length + targetLayers.Length &&
					sourceLayers.Concat(targetLayers).All(layer =>
						layers.Any(item => item.Name == layer.Name && item.Visible == layer.Visible && item.Locked == layer.Locked)),
					"both layer catalogs and states retained");
				var marks = AnnotPdfReader.Read(doc)[0];
				RegionCheck(marks.Count == 3 && marks.Any(mark => mark.Id == original.Id && mark.Pts.SequenceEqual(original.Pts)) &&
					marks.Any(mark => mark.Id == reply.Id && mark.ParentId == original.Id) &&
					marks.Any(mark => mark.Note == incoming.Note && mark.Id != incoming.Id && mark.Pts.SequenceEqual(incoming.Pts)),
					"target annotations remain editable, with original IDs, and source annotation is imported");
				nint page = doc.OpenPage(0);
				try
				{
					bool found = false;
					for (int i = 0; i < PdfiumNative.FPDFPage_GetAnnotCount(page); i++)
					{
						nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, i);
						try
						{
							found |= annotation != IntPtr.Zero && AnnotPdfReader.StringValue(annotation, "Contents") == foreignNote;
						}
						finally
						{
							if (annotation != IntPtr.Zero) PdfiumNative.FPDFPage_CloseAnnot(annotation);
						}
					}
					RegionCheck(found, "original third-party PDF annotation survived replacement and save");
				}
				finally
				{
					doc.ClosePage(page);
				}
				return Task.CompletedTask;
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task VerifyLayeredInsertAsync(string directory, string secondFloor, byte[] targetBytes,
		string originalLabel, string originalBookmark, AnnotSpec sourceAnnotation)
	{
		string target = System.IO.Path.Combine(directory, "插页目标副本.pdf");
		string roof = System.IO.Path.Combine(directory, "屋顶副本.pdf");
		string invalid = System.IO.Path.Combine(directory, "不可读副本.pdf");
		AtomicFile.Write(target, targetBytes);
		File.WriteAllBytes(invalid, [0]);
		byte[] secondFloorBytes = File.ReadAllBytes(secondFloor);
		byte[] roofBytes = File.ReadAllBytes(roof);
		RegionCheck(await OpenPdfAsync(target), "open layered insertion target");
		TabSession session = _s;
		string[] paths = [secondFloor, roof, target];
		var pixels = new byte[paths.Length][];
		var labels = new string[paths.Length];
		var layerCount = new int[paths.Length];
		using (await PdfiumGate.EnterAsync())
		{
			for (int i = 0; i < paths.Length; i++)
			{
				using var pdf = new PdfDocument(paths[i]);
				pixels[i] = pdf.Render(0, 0.13, 0).Pixels;
				labels[i] = pdf.GetPageLabel(0);
				layerCount[i] = PdfLayers.Read(pdf).Count;
			}
		}
		RegionCheck(layerCount.All(count => count > 0), "real insertion target and both sources have layers");

		PdfDocument previous = _doc;
		int undoCount = session.Undo.UndoCount;
		RegionCheck(!await MutateThumbnailPagesAsync("插入外部 PDF", 0,
			[new(secondFloor), new(invalid)], 0) && _doc == previous && session.Undo.UndoCount == undoCount,
			"unreadable second source discards the entire batch");
		RegionCheck(await MutateThumbnailPagesAsync("插入外部 PDF", 1, secondFloor, "1", 0) && _doc.PageCount == 2,
			"single layered file can be appended with a page range: " + TxtStatus.Text);
		await session.Undo.UndoAsync();
		RegionCheck(_doc.PageCount == 1, "undo appended layered page");

		RegionCheck(await MutateThumbnailPagesAsync("插入外部 PDF", 0, [new(secondFloor), new(roof)], 0),
			"insert two layered single-page sources: " + TxtStatus.Text);
		RegionCheck(targetBytes.SequenceEqual(File.ReadAllBytes(target)) && session.Undo.UndoCount == undoCount + 1,
			"one undo entry and no disk writes before save");
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
			RegionCheck(_doc.PageCount == 1 && PdfLayers.Read(_doc).Count == layerCount[2], "one undo removes the batch and its layers");
		await session.Undo.RedoAsync();
		RegionCheck(await SaveCurrentPdfAsync(), "save inserted pages: " + TxtStatus.Text);
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(target);
			RegionCheck(saved.PageCount == 3 && saved.GetPageLabel(2) == originalLabel &&
				saved.GetBookmarksTree().Any(item => item.Title == originalBookmark && item.Page == 2),
				"save retains the original label and moves the bookmark target with the page");
			RegionCheck(PdfLayers.Read(saved).Count == layerCount.Sum(), "source layers retain separate identities");
			for (int i = 0; i < paths.Length; i++)
			{
				RegionCheck((string.IsNullOrEmpty(labels[i]) || saved.GetPageLabel(i) == labels[i]) &&
					saved.Render(i, 0.13, 0).Pixels.SequenceEqual(pixels[i]), $"page {i + 1} retains its visible content and label");
			}
			var annotations = AnnotPdfReader.Read(saved);
			RegionCheck(annotations.TryGetValue(0, out var imported) && imported.Any(item =>
				item.Note == sourceAnnotation.Note && item.Id != sourceAnnotation.Id && item.Pts.SequenceEqual(sourceAnnotation.Pts)),
				"the open source's unsaved annotation survives insertion and save");
		}
		RegionCheck(secondFloorBytes.SequenceEqual(File.ReadAllBytes(secondFloor)) && roofBytes.SequenceEqual(File.ReadAllBytes(roof)),
			"both source files are untouched");
	}

	private async Task VerifyCropRollbackAsync(string directory)
	{
		string large = System.IO.Path.Combine(directory, "large-crop-test.pdf");
		string small = System.IO.Path.Combine(directory, "small-crop-test.pdf");
		using (await PdfiumGate.EnterAsync())
		{
			CreatePage(large, 600);
			CreatePage(small, 300);
		}
		RegionCheck(await OpenPdfAsync(large), "open crop rollback fixture");
		CommitSpec(new AnnotSpec { Type = "rect", Pts = [new(480, 100), new(520, 130)] });
		PdfDocument before = _doc;
		int undo = _undo.UndoCount;
		RegionCheck(!await MutateThumbnailPagesAsync(UiText.L("替换 PDF 页面"), 0, small, "1", 0, [0]) &&
			ReferenceEquals(before, _doc) && _undo.UndoCount == undo && AnnotsHere.Count == 1,
			"smaller source cannot silently cut off an existing mark: " + TxtStatus.Text);

		static void CreatePage(string plan, double width)
		{
			nint doc = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				nint page = PdfiumNative.FPDFPage_New(doc, 0, width, 600);
				PdfiumNative.FPDF_ClosePage(page);
				using FileStream file = File.Create(plan);
				RegionCheck(PdfiumSave.SaveTo(doc, file).ok, "write crop fixture");
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(doc);
			}
		}
	}
}
