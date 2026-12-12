using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunExternalAnnotationsProbeAsync(string directory)
	{
		string sourcePath = Path.Combine(directory, "external-annotations.pdf");
		string working = Path.Combine(directory, "annotations-working.pdf");
		string proof = Path.Combine(directory, "external-annotations.json");
		try
		{
			if (Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_ANNOTATIONS_CAD_SHX") == "1")
			{
				await VerifyCadShxLocksAsync(sourcePath, working, proof);
				Environment.Exit(0);
				return;
			}
			byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(sourcePath));
			File.Copy(sourcePath, working);
			RegionCheck(await OpenPdfAsync(working), "open a disposable copy of the external-markup fixture");
			SetAnnotationPaneCollapsed(false);
			GoToFitPage(0);
			await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } &&
				_annotationRows.Any(row => row.External != null), "external annotations appear in the actual table");
			var doc = _doc!;
			var external = doc.LoadedExternalAnnotations!;
			var shared = AnnotsHere.Select(mark => mark.Id).ToHashSet(StringComparer.Ordinal);
			int initial = external.Count + shared.Count;
			RegionCheck(AnnotsHere.Count == shared.Count && AnnotsHere.All(mark => mark.Type == "line") &&
				_annotationRows.Count == initial && _annotationRows.Count(row => row.External != null) == external.Count &&
				shared.SetEquals(_annotationRows.Where(row => row.External == null).Select(row => row.Spec.Id)),
				"native markups and editable lines are each shown once");
			if (int.TryParse(Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_ANNOTATIONS_EXPECTED"), out int expected))
				RegionCheck(initial == expected && (shared.Count == 0 || expected == 209 && shared.Count == 5),
					"all expected markup rows are present, including shared lines");
			var rowsByType = external.GroupBy(mark => mark.Subtype).ToDictionary(group => group.Key, group => group.Count());
			RegionCheck(rowsByType.ContainsKey(PdfiumNative.FPDF_ANNOT_FREETEXT) &&
				rowsByType.ContainsKey(PdfiumNative.FPDF_ANNOT_LINE), "native types reach the table");
			var first = _annotationRows.First(row => row.External?.Contents.Length > 0);
			AnnoListPanel.SelectedItem = first;
			RegionCheck(ContextAnnotations(fromList: true).Count == 0 && !_s.HasUnsavedChanges,
				"native rows are outside the edit and deletion model");
			AnnoFilterSearch.Text = first.ContentsText;
			ApplyAnnotationTableFilter();
			RegionCheck(_annotationRows.Contains(first), "external contents are searchable");
			AnnoFilterSearch.Text = "";
			ApplyAnnotationTableFilter();
			LocateExternalAnnotation(first.External!);
			GoToFitPage(0);

			await RegionWaitAsync(() => PageImage.Source is BitmapSource && doc == _doc &&
				_ownedBaseRaster?.Key.Document == doc, "the current document owns the main raster");
			RootGrid.UpdateLayout();
			var pageImage = new RenderTargetBitmap();
			byte[] screen = [];
			int screenColor = 0;
			// The first composition tick can still show the placeholder under heavy load.
			for (int attempt = 0; attempt < 40 && screenColor <= 20; attempt++)
			{
				await Task.Delay(100);
				RegionCheck(doc == _doc, "the fixture remains active while waiting for the first frame");
				await pageImage.RenderAsync(ContentHost);
				screen = (await pageImage.GetPixelsAsync()).ToArray();
				screenColor = SaturatedMarkupPixels(screen);
			}
			RegionCheck(screenColor > 20, "the main reading area shows colored native markups");
			await WriteScreenAsync(pageImage, screen, Path.Combine(directory, "reading-area.png"));

			RenderedBitmap baseWithMarkup;
			byte[] allBefore;
			int baseDifference;
			int rotatedDifference;
			int indexedDifference;
			using (await PdfiumGate.EnterAsync())
			{
				baseWithMarkup = doc.RenderCachedPage(0, 0.25, 0, showExternalAnnotations: true);
				var baseOnly = doc.RenderCachedPage(0, 0.25, 0);
				baseDifference = DifferentPixels(baseWithMarkup.Pixels, baseOnly.Pixels);
				RegionCheck(baseDifference > 1000 && SaturatedMarkupPixels(baseWithMarkup.Pixels) > 100, "external AP changes the base raster");
				nint nativePage = doc.AcquirePage(0);
				allBefore = RasterExport.RenderBlock(nativePage, new RasterPagePlan(0, baseWithMarkup.Width, baseWithMarkup.Height, 0, 0),
					0, 0, baseWithMarkup.Width, baseWithMarkup.Height, RasterColor.Color, source: doc);
				// The reading background must exclude shared lines drawn by the editable overlay.
				RegionCheck(shared.Count == 0 ? baseWithMarkup.Pixels.SequenceEqual(allBefore)
					: DifferentPixels(baseWithMarkup.Pixels, allBefore) > 0, "native raster and editable overlay stay separate");

				RenderedBitmap linear = ReadMatrix(doc, indexed: false, show: true);
				RenderedBitmap indexed = ReadMatrix(doc, indexed: true, show: true);
				rotatedDifference = DifferentPixels(linear.Pixels, ReadMatrix(doc, indexed: false, show: false).Pixels);
				indexedDifference = DifferentPixels(indexed.Pixels, ReadMatrix(doc, indexed: true, show: false).Pixels);
				RegionCheck(rotatedDifference > 1000 && indexedDifference > 1000 &&
					indexed.Pixels.SequenceEqual(linear.Pixels), "rotated linear and indexed tiles display the same original AP");
			}

			var owned = new AnnotSpec
			{
				Type = "rect", Note = "Managed rendering regression", Color = 0xffff00ff,
				Thickness = 6, Pts = [new PdfPoint(60, 60), new PdfPoint(160, 130)]
			};
			CommitSpec(owned);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare test fixture for save");
			RegionCheck(await SaveCurrentPdfAsync(), "save a managed annotation alongside external originals");
			await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == external.Count &&
				_annotationRows.Count == initial + 1, "both native and managed rows survive save");

			using (await PdfiumGate.EnterAsync())
			{
				doc = _doc!;
				var background = doc.RenderCachedPage(0, 0.25, 0, showExternalAnnotations: true);
				RegionCheck(background.Pixels.SequenceEqual(baseWithMarkup.Pixels), "the editable overlay is excluded once the saved PDF contains both types");
				var restored = RasterExport.RenderBlock(doc.AcquirePage(0), new RasterPagePlan(0, background.Width, background.Height, 0, 0),
					0, 0, background.Width, background.Height, RasterColor.Color, source: doc);
				RegionCheck(DifferentPixels(restored, allBefore) > 50, "the native visibility flag is restored for thumbnail and export renders");
				RegionCheck(ReadMatrix(doc, indexed: true, show: true).Pixels.SequenceEqual(ReadMatrix(doc, indexed: false, show: true).Pixels),
					"mixed annotations remain pixel-identical in both sharp rendering paths");
			}
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(working), "reopen the saved mixed PDF");
			await RegionWaitAsync(() => _annotationRows.Count == initial + 1 && _doc?.LoadedExternalAnnotations?.Count == external.Count,
				"external rows and the editable annotation round-trip");
			RegionCheck(AnnotsHere.Count == shared.Count + 1 && AnnotsHere.Any(mark => mark.Id == owned.Id) &&
				shared.SetEquals(AnnotsHere.Where(mark => mark.Id != owned.Id).Select(mark => mark.Id)) &&
				sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(sourcePath))),
				"editable metadata persists and the fixture is byte-for-byte unchanged");
			File.WriteAllText(proof, JsonSerializer.Serialize(new
			{
				Passed = true, TotalCount = initial, SharedLines = shared.Count, External = external.Count, BySubtype = rowsByType, MainViewColorPixels = screenColor,
				BaseDifference = baseDifference, RotatedDifference = rotatedDifference, IndexedDifference = indexedDifference,
				ManagedDisplayedOnce = true, SavedMixedPdf = working
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static RenderedBitmap ReadMatrix(PdfDocument doc, bool indexed, bool show)
		{
			var size = doc.GetPageSize(0);
			var regions = new[] { (0.0, 0.0, Math.Ceiling(size.Height * 0.34), Math.Ceiling(size.Width * 0.34)) };
			RenderedBitmap result = default;
			bool Capture(int _, RenderedBitmap bitmap)
			{
				result = bitmap;
				return false;
			}
			if (indexed)
				doc.RenderRegionsWithMatrixIndexed(0, 72 * 0.34, 90, 1, regions, Capture, null, CancellationToken.None, show);
			else
				doc.RenderRegionsWithMatrix(0, 72 * 0.34, 90, 1, regions, Capture, showExternalAnnotations: show);
			return result;
		}

		static int DifferentPixels(byte[] first, byte[] second)
		{
			RegionCheck(first.Length == second.Length, "raster sizes match");
			int count = 0;
			for (int index = 0; index < first.Length; index += 4)
				if (first[index] != second[index] || first[index + 1] != second[index + 1] || first[index + 2] != second[index + 2])
					count++;
			return count;
		}

		static int SaturatedMarkupPixels(byte[] pixels)
		{
			int count = 0;
			for (int i = 0; i < pixels.Length; i += 4)
			{
				int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
				if ((g > 165 && g - r > 90 && g - b > 80) || (b > 140 && b - r > 80 && b - g > 80))
					count++;
			}
			return count;
		}

		static async Task WriteScreenAsync(RenderTargetBitmap bitmap, byte[] pixels, string path)
		{
			using var buffer = new InMemoryRandomAccessStream();
			var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, buffer);
			encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth,
				(uint)bitmap.PixelHeight, 96, 96, pixels);
			await encoder.FlushAsync();
			buffer.Seek(0);
			using var input = buffer.AsStreamForRead();
			using var output = File.Create(path);
			await input.CopyToAsync(output);
		}
	}

	private async Task VerifyCadShxLocksAsync(string source, string working, string proof)
	{
		File.Copy(source, working);
		byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(source));
		RegionCheck(await OpenPdfAsync(working), "open a copy of the CAD drawing");
		SetAnnotationPaneCollapsed(false);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: 4218 } &&
			_annotationRows.Count == 4218, "load all CAD annotations in the actual annotation list");
		var original = _doc!.LoadedExternalAnnotations!.ToArray();
		RegionCheck(original.All(item => item.IsCadShxText && item.HasInvisibleCadShxAppearance && item.Flags == 64 && item.IsLocked) &&
			original.Select(item => item.Page).Distinct().Count() == 30 && _doc.CanChangeExternalAnnotationLocks,
			"only annotation flags impose a lock on this PDF");
		await FlattenWithConsentAsync("CloseButton");
		RegionCheck(!_s.HasUnsavedChanges && SHA256.HashData(File.ReadAllBytes(working)).SequenceEqual(sourceHash),
			"cancelling preserves the original drawing and all helper annotations");

		AnnoRow[] selectedRows = [_annotationRows.First(), _annotationRows.Last()];
		AnnoListPanel.SelectedItem = selectedRows[0];
		AnnoListPanel.SelectedItems.Add(selectedRows[1]);
		var menu = BuildExternalAnnotationContextMenu(selectedRows[0].External!, null, fromList: true);
		var unlock = menu.Items.OfType<MenuFlyoutItem>()
			.Single(item => AutomationProperties.GetAutomationId(item) == "ExternalAnnotationLock");
		RegionCheck(unlock.IsEnabled, "external CAD unlock menu is enabled");
		menu.ShowAt(AnnoListPanel);
		await RegionWaitAsync(() => unlock.IsLoaded, "unlock appears in the actual list menu");
		((IInvokeProvider)new MenuFlyoutItemAutomationPeer(unlock).GetPattern(PatternInterface.Invoke)).Invoke();
		await RegionWaitAsync(() => !_pageEditInFlight && _doc?.LoadedExternalAnnotations?.Count(item => !item.IsLocked) == 2,
			"one menu command unlocks the selected items on two pages");
		RegionCheck(_s.HasUnsavedChanges && _doc!.LoadedExternalAnnotations!.Count == original.Length,
			"unlock is an undoable edit and preserves the full inventory");
		await _s.Undo.UndoAsync();
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.SequenceEqual(original) == true, "undo restores the original flags");
		await _s.Undo.RedoAsync();
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count(item => !item.IsLocked) == 2,
			"redo restores both unlocks");

		string flattened = Path.Combine(Path.GetDirectoryName(working)!, "cad-shx-flatten.pdf");
		File.Copy(source, flattened);
		RegionCheck(await OpenPdfAsync(flattened), "open a separate drawing copy for the flatten operation");
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == 4218 && _s.BookmarkReadOperations == 0,
			"prepare the flatten copy with its original locks");
		await FlattenWithConsentAsync("PrimaryButton");
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == 0 && !_s.HasUnsavedChanges,
			"flatten saves and reloads all 4218 helpers out of the drawing");
		await _s.Undo.UndoAsync();
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.SequenceEqual(original) == true,
			"undo restores all 4218 helpers and the original flags");
		await _s.Undo.RedoAsync();
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == 0,
			"redo removes the helpers again");
		await CloseSessionAsync(_s, activateAfter: true);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == 4218,
			"return to the unlock test copy");

		var locked = _doc!.LoadedExternalAnnotations!.Where(item => item.IsLocked).ToArray();
		RegionCheck(await ChangeExternalAnnotationLocksAsync(locked, locked: false, fromList: false),
			"unlock the entire drawing inventory with the same transaction");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish preparing the CAD drawing for saving");
		RegionCheck(await SaveCurrentPdfAsync(), "save an unlocked copy");
		await CloseSessionAsync(_s, activateAfter: true);
		RegionCheck(await OpenPdfAsync(working), "reopen the unlocked copy");
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length, "read saved native annotations");
		RegionCheck(_doc!.LoadedExternalAnnotations!.SequenceEqual(original.Select(item => item with { Flags = 0 })) &&
			sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "only the intended flags changed and the source is intact");

		File.WriteAllText(proof, JsonSerializer.Serialize(new
		{
			Passed = true, Pages = 30, CadShxAnnotations = original.Length, Flattened = original.Length,
			FlattenCancel = true, FlattenUndoRedo = true, NativeMultiPageMenu = true,
			UndoRedo = true, AllUnlockedAfterReopening = true, OriginalUnchanged = true
		}));

		async Task FlattenWithConsentAsync(string button)
		{
			Task flatten = FlattenAllAsync();
			ContentDialog? info = null;
			await RegionWaitAsync(() => (info = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
				.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
				.FirstOrDefault(dialog => Equals(dialog.Tag, "flattenAllAnnotations"))) != null,
				"flattening opens the confirmation for the invisible AutoCAD SHX helpers");
			RegionCheck(((TextBlock)info!.Content).Text.Contains("4218"), "the confirmation identifies the exact helper count");
			await ClickDocumentProbeDialogAsync(() => info, button);
			await flatten;
		}
	}
}
