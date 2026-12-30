using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunDocumentCommandsProbeAsync(string directory)
	{
		if (int.TryParse(Environment.GetEnvironmentVariable("LYPDF_SIGNATURE_DISPLAY_PROBE"), out int expected) && expected > 0)
		{
			await RunSignatureDisplayProbeAsync(directory, expected);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_PAGE_COMMAND_PROBE") is "delete" or "insert" or "blank" or "paste" or "widget" or "history" or "return-base")
		{
			await RunPageCommandProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_SAVE_FAULT_PROBE") == "1")
		{
			await RunSaveFaultProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_EDIT_PRESSURE") == "1")
		{
			await RunEditPressureAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_INPUT_PROBE") == "1")
		{
			await RunAnnotationInputProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_REVIEW_PROBE") == "1")
		{
			await RunDrawingReviewProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_MIGRATION_PROBE") == "1")
		{
			await RunMigrationProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_SHX_SEARCH_PROBE") == "1")
		{
			await RunShxSearchProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_FLATTEN_PROBE") == "1")
		{
			await RunFlattenProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_WETYPE_DRAFT_LIVE_PROBE") == "1")
		{
			await RunDraftWeTypeProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_STYLE_REFRESH_PROBE") == "1")
		{
			await RunStyleRefreshProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_REVU_FILL_PROBE") == "1")
		{
			await RunRevuFillProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_DRAFT_SYMBOLS_PROBE") == "1")
		{
			await RunDraftingSymbolProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_FONT_PROBE") == "1")
		{
			await RunAnnotationFontProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_SAVE_AS_PROBE") == "1")
		{
			await RunSaveAsProbeAsync(directory);
			return;
		}
#if DEBUG
		if (Environment.GetEnvironmentVariable("LYPDF_START_PAGE_PROBE") == "1" &&
			Environment.GetCommandLineArgs().Contains(Program.DocumentCommandsProbeSwitch))
		{
			await RunStartPageProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_INTEROP_PROBE") == "1")
		{
			await RunAnnotationInteropProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_UNSIGNED_EDIT_COPY_PROBE") == "1")
		{
			await RunUnsignedEditCopyProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_CALLOUT_PROBE") == "1")
		{
			await RunAnnotationCalloutProbeAsync(directory);
			return;
		}
#endif
		if (Environment.GetEnvironmentVariable("LYPDF_COMPARISON_GROUP_PROBE") == "1")
		{
			await RunComparisonGroupProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_MARKUP_PROBE") == "1")
		{
			await RunAnnotationMarkupProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_REVISION_CLOUD_PROBE") == "1")
		{
			await RunRevisionCloudProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_CONTINUOUS_READING_PROBE") == "1")
		{
			await RunContinuousReadingProbeAsync(directory);
			return;
		}
#if DEBUG
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_ORDER_PROBE") == "1")
		{
			await RunAnnotationOrderProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_ASSET_PROBE") == "1")
		{
			await RunAnnotationAssetProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_SAVE_PROBE") == "1")
		{
			await RunAnnotationSaveProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_MOVE_PROBE") == "1")
		{
			await RunAnnotationMoveProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_HATCH_DRAG_PROBE") == "1")
		{
			await RunHatchDragProbeAsync(directory);
			return;
		}
#endif
		if (Environment.GetEnvironmentVariable("LYPDF_ASSEMBLY_PREVIEW_PROBE") == "1")
		{
			await RunAssemblyPreviewProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_HOME_OUTPUT_LAYOUT_PROBE") == "1")
		{
			await RunHomeOutputLayoutProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_ANNOTATIONS_PROBE") == "1")
		{
			await RunExternalAnnotationsProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_DENSE_VECTOR_SNAPSHOT_PROBE") == "1")
		{
			await RunDenseVectorSnapshotProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_EMBEDDED_IMAGE_COPY_PROBE") == "1")
		{
			await RunEmbeddedImageCopyProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_ENGINEERING_MEASUREMENT_PROBE") == "1")
		{
			await RunEngineeringMeasurementProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_MEASUREMENT_STYLE_PROBE") == "1")
		{
			await RunMeasurementStyleProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_MEASUREMENT_ROUNDING_PROBE") == "1")
		{
			await RunMeasurementRoundingProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_VECTOR_DPI_PROBE") == "1")
		{
			await RunVectorDpiProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_LINEAR_DIMENSION_PROBE") == "1")
		{
			await RunLinearDimensionProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_TEXT_VERTICAL_ALIGNMENT_PROBE") == "1")
		{
			await RunTextVerticalAlignmentProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_NEW_BLANK_PDF_PROBE") == "1")
		{
			await RunNewBlankPdfProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_WETYPE_INLINE_LIVE_PROBE") == "1" ||
			Environment.GetEnvironmentVariable("LYPDF_WETYPE_INLINE_PROBE") == "1")
		{
			await RunWeTypeAnnotationProbeAsync(directory, Environment.GetEnvironmentVariable("LYPDF_WETYPE_INLINE_LIVE_PROBE") == "1");
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_WETYPE_SEARCH_LIVE_PROBE") == "1")
		{
			await RunWeTypeSearchLiveProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_WETYPE_SEARCH_PROBE") == "1")
		{
			await RunWeTypeSearchProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_DRAWING_MULTIFORMAT_PROBE") == "1")
		{
			await RunDrawingMultiformatProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_DRAWING_DIRECTORY_PROBE") == "1")
		{
			await RunDrawingDirectoryProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_DRAWING_RENAME_PROBE") == "1")
		{
			await RunDrawingRenameProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_URL_WATERMARK_PROBE") == "1")
		{
			await RunTextUrlWatermarkProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_LINKS_PROBE") == "1")
		{
			await RunLinksProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_SAVE_ON_EXIT_PROBE") == "1")
		{
			await RunSaveOnExitProbeAsync(directory);
			return;
		}
		if (Environment.GetEnvironmentVariable("LYPDF_PAGE_REPLACEMENT_PROBE") == "1")
		{
			await RunPageReplacementProbeAsync(directory);
			return;
		}
		string resultPath = System.IO.Path.Combine(directory, "document-commands.json");
		try
		{
			DataPackage clipboardBackup = new();
			DataPackageView previousClipboard = Clipboard.GetContent();
			foreach (string format in previousClipboard.AvailableFormats)
			{
				try
				{
					clipboardBackup.SetData(format, await previousClipboard.GetDataAsync(format));
				}
				catch
				{
				}
			}
			nint window = WindowNative.GetWindowHandle(this);
			string? previousAnnotation = ClipboardHasAnnotations() ? await NativeAnnotationClipboard.ReadAsync(window) : null;
			try
			{
				await VerifyDocumentCommandsAsync(directory);
			}
			finally
			{
				try
				{
					if (previousAnnotation != null)
					{
						await NativeAnnotationClipboard.WriteAsync(window, previousAnnotation);
					}
					else if (previousClipboard.AvailableFormats.Count > 0)
					{
						Clipboard.SetContent(clipboardBackup);
						Clipboard.Flush();
					}
					else
					{
						Clipboard.Clear();
					}
				}
				catch (Exception error)
				{
					Logger.Warn("[DOC-COMMANDS-PROBE] Could not restore the system clipboard: " + error.Message);
				}
			}
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new
			{
				Passed = true, FileMenu = true, CrossDocumentOriginal = true, CrossDocumentPointerPaste = true,
				ImmediateCopyThenTabSwitch = true, RotatedCroppedTarget = true, GroupsAndResources = true,
				UndoRedo = true, SaveReadBack = true, SaveAll = true, ReadOnlyRecoveryCancelled = true,
				CloseAllCancelled = true, SaveAndCloseAll = true, DiscardAndCloseAll = true
			}));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, Error = ex.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task RunNewBlankPdfProbeAsync(string directory)
	{
		string resultPath = Path.Combine(directory, "new-blank-pdf.json");
		try
		{
			foreach (TabSession tab in _book.Sessions.ToArray())
				await CloseSessionAsync(tab, activateAfter: true);
			RegionCheck(_book.Count == 0 && _doc == null, "no PDF open before creating a document");
			RegionCheck(MenuNewBlankPdf.IsEnabled && MainMenu.Items.Single(item => item.Items.Contains(MenuSave)).Items.Contains(MenuNewBlankPdf),
				"File menu exposes New Blank PDF with no document open");

			string output = Path.Combine(directory, $"blank-{Guid.NewGuid():N}.pdf");
			PageSizePreset a4 = PageSizePresets.Find("A4");
			(double w, double h) = a4.GetPt(PageOrientation.Landscape);
			RegionCheck(await CreateAndOpenBlankPdfAsync(a4, PageOrientation.Landscape, 3), "create and open three landscape pages");
			TabSession draft = _s;
			RegionCheck(_book.Count == 1 && draft.RequiresSaveAs && draft.HasUnsavedChanges &&
				draft.FilePath == null && _doc.FilePath.Length == 0 && !File.Exists(output), "new blank is open in memory without a pathname");
			RegionCheck(_doc.PageCount == 3 && Enumerable.Range(0, 3).All(index => MatchesPage(_doc, index, w, h)), "landscape A4 dimensions");
			RegionCheck(_tabHosts.Any(tab => RegionTabHasDirtyDot(tab.Host)), "new untouched PDF is marked unsaved on its tab");

			Task closeTab = CloseCurrentFileAsync();
			await ClickDocumentProbeDialogAsync(CurrentUntitledCloseDialog, "CloseButton");
			await closeTab;
			RegionCheck(_book.Active == draft && draft.RequiresSaveAs, "cancel single-tab close preserves even an untouched blank");
			Task closeAll = CloseAllAsync();
			await ClickDocumentProbeDialogAsync(() => _closeAllDocumentsDialog, "CloseButton");
			await closeAll;
			Task<bool> closeWindow = ConfirmUnsavedWindowCloseAsync();
			await ClickDocumentProbeDialogAsync(() => _windowCloseDialog, "CloseButton");
			RegionCheck(!await closeWindow && _book.Active == draft && draft.RequiresSaveAs,
				"both batch close and window exit prompt for the untouched PDF");
			RegionCheck(!await SaveCurrentPdfAsync(() => null) && _book.Active == draft && draft.RequiresSaveAs,
				"cancelling the initial save keeps the draft open");

			(double insertWidth, double insertHeight) = PageSizePresets.Find("A3").GetPt(PageOrientation.Portrait);
			RegionCheck(await InsertBlankPagesAsync(1, insertWidth, insertHeight, 1, "A3"), "insert into an untitled PDF");
			RegionCheck(draft.RequiresSaveAs && !File.Exists(output) && _doc.PageCount == 4 &&
				MatchesPage(_doc, 0, w, h) && MatchesPage(_doc, 1, insertWidth, insertHeight) &&
				MatchesPage(_doc, 2, w, h) && MatchesPage(_doc, 3, w, h), "insertion preserves original sizes and ordering");
			var annotation = new AnnotSpec { Type = "rect", Pts = [new PdfPoint(40, 40), new PdfPoint(100, 70)] };
			CommitSpec(annotation);
			await RegionWaitAsync(() => draft.BookmarkReadOperations == 0, "read bookmarks before first save");
			ApplyBookmarkEdit(() =>
			{
				_bookmarks.Add(new BmItem { Title = "草稿书签", Page = 0 });
				return true;
			}, "test");

			string existing = Path.Combine(directory, $"existing-{Guid.NewGuid():N}.pdf");
			await Task.Run(() => PdfBlankDocument.WriteNew(existing, w, h, 1));
			byte[] original = File.ReadAllBytes(existing);
			Task<bool> duplicate = SaveCurrentPdfAsync(() => existing);
			await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, "CloseButton");
			RegionCheck(!await duplicate && original.SequenceEqual(File.ReadAllBytes(existing)) && draft.RequiresSaveAs,
				"an existing file is never overwritten and the edited draft survives");
			RegionCheck(await SaveCurrentPdfAsync(() => output) && draft.FilePath == output && !draft.HasUnsavedChanges,
				"first save assigns the path and clears the dirty marker");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(_book.Count == 0 && await OpenPdfAsync(output) && _doc.PageCount == 4 && MatchesPage(_doc, 1, insertWidth, insertHeight),
				"created file stays readable after closure and reopening");
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "read the saved notes and bookmarks");
			RegionCheck(_s.AnnotsByPage.Values.SelectMany(items => items).Any(item => item.Id == annotation.Id) &&
				_bookmarks.Any(item => item.Title == "草稿书签"), "saved PDF contains the unsaved tab's notes and bookmarks");
			RegionCheck(await CreateAndOpenBlankPdfAsync(a4, PageOrientation.Portrait, 1), "create a second unsaved PDF");
			closeTab = CloseCurrentFileAsync();
			await ClickDocumentProbeDialogAsync(CurrentUntitledCloseDialog, "SecondaryButton");
			await closeTab;
			RegionCheck(_book.Count == 1 && _s.FilePath == output, "discard closes only the untitled PDF");
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new
			{
				Passed = true, Output = output, CreatedPages = 3, ReopenedPages = 4, MemoryOnly = true,
				CloseTabCancel = true, CloseAllCancel = true, ExitCancel = true, CloseTabDiscard = true, InitialSaveCancel = true,
				OverwriteRejected = true, AnnotationsSaved = true, BookmarksSaved = true
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static bool MatchesPage(PdfDocument document, int index, double width, double height)
		{
			(double actualWidth, double actualHeight) = document.GetPageSize(index);
			return Math.Abs(actualWidth - width) < 0.1 && Math.Abs(actualHeight - height) < 0.1;
		}

		static bool RegionTabHasDirtyDot(Border host) =>
			ReaderXaml.Element<TextBlock>(host, "TabDirtyIndicator").Visibility == Visibility.Visible;

		ContentDialog? CurrentUntitledCloseDialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
			.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
			.FirstOrDefault(dialog => Equals(dialog.Content, UiText.L("此 PDF 尚未保存。是否保存后关闭？")));
	}

	private async Task VerifyDocumentCommandsAsync(string directory)
	{
		MenuBarItem menu = MainMenu.Items.Single(item => item.Items.Contains(MenuSave));
		RegionCheck(menu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "保存全部 PDF" || item.Text == "Save All PDFs"),
			"Save all in File menu");
		RegionCheck(menu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "关闭全部 PDF" || item.Text == "Close All PDFs"),
			"Close all in File menu");

		string source = System.IO.Path.Combine(directory, "源文件.pdf");
		string target = System.IO.Path.Combine(directory, "目标文件.pdf");
		using (await PdfiumGate.EnterAsync())
		{
			CreateFixture(source, rotated: false);
			CreateFixture(target, rotated: true);
		}
		TabSession clean = _s;
		string cleanPath = clean.FilePath!;
		byte[] cleanBytes = File.ReadAllBytes(cleanPath);
		RegionCheck(await OpenPdfAsync(target), "open destination");
		TabSession destination = _s;
		RegionCheck(await OpenPdfAsync(source), "open source");
		TabSession original = _s;

		AnnotSpec rect = new()
		{
			Type = "rect", GroupId = "original-group", Pts = [new(420, 640), new(455, 675)]
		};
		AnnotSpec stamp = new()
		{
			Type = "stamp", GroupId = rect.GroupId, ParentId = rect.Id, Pts = [new(460, 660), new(490, 700)],
			StampBox = new PdfRect(460, 660, 30, 40), RasterW = 1, RasterH = 1, RasterBgra = [64, 16, 128, 255]
		};
		string legacyClipboard = AnnotationClipboard.Encode([rect, stamp]);
		var legacy = AnnotationClipboard.Decode(legacyClipboard);
		RegionCheck(legacy.SourcePage == null && legacy.Items[0].Pts.SequenceEqual(rect.Pts) &&
			legacy.Items[1].StampBox.Width == 30, "older clipboard payload keeps geometry without a source page");
		AnnotsHere.AddRange([rect, stamp]);
		AfterAnnotChange();
		SelectAnnot(rect);
		Task pendingCopy = CopyAnnotationsAsync();
		await ActivateSessionAsync(destination);
		await PasteAnnotationsAsync(originalPosition: true);
		await pendingCopy;
		RegionCheck(AnnotsHere.Count == 2, "copy and switch immediately, then paste in place: count=" + AnnotsHere.Count + " " + TxtStatus.Text);
		AnnotSpec inserted = AnnotsHere[0];
		AnnotSpec pastedStamp = AnnotsHere[1];
		AnnotationPageFrame sourceFrame = (await ReadAnnotationClipboardFrameAsync(original.Doc!, 0, original.Doc!.ContentVersion))!;
		AnnotationPageFrame destinationFrame = (await ReadAnnotationClipboardFrameAsync(destination.Doc!, 0, destination.Doc!.ContentVersion))!;
		PdfRect sourceVisual = sourceFrame.Frame.ToDisplay(AnnotationClipboard.Bounds([rect]));
		PdfRect targetVisual = destinationFrame.Frame.ToDisplay(AnnotationClipboard.Bounds([inserted]));
		RegionCheck(destinationFrame.Frame.Rotation == 1 && destinationFrame.Frame.VisibleRegion.X == 100 &&
			Math.Abs((sourceFrame.Frame.CropPage.DisplayWidth - sourceVisual.X) -
				(destinationFrame.Frame.CropPage.DisplayWidth - targetVisual.X)) < 0.01 &&
			Math.Abs((sourceFrame.Frame.CropPage.DisplayHeight - sourceVisual.Y) -
				(destinationFrame.Frame.CropPage.DisplayHeight - targetVisual.Y)) < 0.01,
			"original paste preserves bottom-right offsets on a rotated and cropped page");
		RegionCheck(pastedStamp.Id != stamp.Id && inserted.GroupId != rect.GroupId &&
			pastedStamp.GroupId == inserted.GroupId && pastedStamp.ParentId == inserted.Id &&
			pastedStamp.VectorRotation == 270 && pastedStamp.RasterBgra!.SequenceEqual(stamp.RasterBgra!) &&
			!ReferenceEquals(pastedStamp.RasterBgra, stamp.RasterBgra), "rotation, group identity and independent image data");
		string pastedId = inserted.Id;
		await destination.Undo.UndoAsync();
		RegionCheck(AnnotsHere.Count == 0, "one-step undo of cross-file paste");
		await destination.Undo.RedoAsync();
		RegionCheck(AnnotsHere.Count == 2 && AnnotsHere[0].Id == pastedId, "redo retains pasted IDs");

		await PasteAnnotationsAsync(at: new PdfPoint(180, 150));
		RegionCheck(AnnotsHere.Count == 4 && AnnotationClipboard.Bounds(AnnotsHere.Skip(2)).X == 180 &&
			AnnotationClipboard.Bounds(AnnotsHere.Skip(2)).Y == 150, "pointer paste uses destination page coordinates");
		await PasteAnnotationsAsync();
		RegionCheck(AnnotsHere.Count == 6, "normal cross-file paste");

		await ActivateSessionAsync(original);
		RegionCheck(await SaveAllDocumentsAsync() && _book.Active == original &&
			_book.Sessions.All(session => !session.HasUnsavedAnnotations), "batch save and restore original tab");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument fromDisk = new(source);
			using PdfDocument intoDisk = new(target);
			var persistedSource = AnnotPdfReader.Read(fromDisk)[0];
			var persistedTarget = AnnotPdfReader.Read(intoDisk)[0];
			RegionCheck(persistedSource.Count == 2 && persistedSource.Single(a => a.Id == rect.Id).Pts.SequenceEqual(rect.Pts) &&
				persistedSource.Single(a => a.Id == stamp.Id).StampBox.Width == 30 &&
				persistedTarget.Single(a => a.Id == pastedId).Pts.SequenceEqual(inserted.Pts),
				"both files reopen with independent and intact annotation geometry");
		}
		RegionCheck(cleanBytes.SequenceEqual(File.ReadAllBytes(cleanPath)), "unchanged file is not rewritten");

		await ActivateSessionAsync(destination);
		CommitSpec(new AnnotSpec { Type = "line", Pts = [new(200, 250), new(230, 280)] });
		FileAttributes attributes = File.GetAttributes(target);
		try
		{
			File.SetAttributes(target, attributes | FileAttributes.ReadOnly);
			Task<bool> blockedSave = SaveAllDocumentsAsync();
			await ClickDocumentProbeDialogAsync(() => _saveFailureDialog, "CloseButton");
			RegionCheck(!await blockedSave && destination.HasUnsavedAnnotations && _book.Count == 3,
				"cancelling read-only recovery leaves the modified file open");
		}
		finally
		{
			File.SetAttributes(target, attributes);
		}

		Task close = CloseAllAsync();
		await ClickDocumentProbeDialogAsync(() => _closeAllDocumentsDialog, "CloseButton");
		await close;
		RegionCheck(_book.Count == 3 && destination.HasUnsavedAnnotations, "cancel close-all keeps every tab open");

		close = CloseAllAsync();
		await ClickDocumentProbeDialogAsync(() => _closeAllDocumentsDialog, "PrimaryButton");
		await close;
		RegionCheck(_book.Count == 0 && PageImage.Source == null, "save and close all empties the reader");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument saved = new(target);
			RegionCheck(AnnotPdfReader.Read(saved)[0].Count == 7, "save and close persists last edit");
		}

		RegionCheck(await OpenPdfAsync(target), "reopen for individual close");
		var background = _s;
		CommitSpec(new AnnotSpec { Type = "line", Pts = [new(200, 100), new(230, 125)] });
		byte[] otherBefore = File.ReadAllBytes(source);
		RegionCheck(await OpenPdfAsync(source), "activate a different document");
		ContentDialog? NamedClose() => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
			.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
			.FirstOrDefault(d => d.Content is string msg && msg.Contains(target, StringComparison.OrdinalIgnoreCase) &&
				d.DefaultButton == ContentDialogButton.Close && d.PrimaryButtonText == UiText.L("保存并关闭") &&
				d.SecondaryButtonText == UiText.L("放弃并关闭"));
		close = CloseSessionAsync(background, activateAfter: true);
		await ClickDocumentProbeDialogAsync(NamedClose, "CloseButton");
		await close;
		RegionCheck(_book.Count == 2 && background.HasUnsavedChanges && _s != background, "cancel keeps both tabs");
		close = CloseSessionAsync(background, activateAfter: true);
		await ClickDocumentProbeDialogAsync(NamedClose, "PrimaryButton");
		await close;
		RegionCheck(_book.Count == 1 && _s.FilePath == source && otherBefore.SequenceEqual(File.ReadAllBytes(source)),
			"save only the requested background tab");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument saved = new(target);
			RegionCheck(AnnotPdfReader.Read(saved)[0].Count == 8, "individual close saved the requested tab");
		}
		await CloseCurrentFileAsync();

		byte[] beforeDiscard = File.ReadAllBytes(target);
		RegionCheck(await OpenPdfAsync(target), "open saved destination again");
		CommitSpec(new AnnotSpec { Type = "line", Pts = [new(250, 150), new(270, 175)] });
		close = CloseAllAsync();
		await ClickDocumentProbeDialogAsync(() => _closeAllDocumentsDialog, "SecondaryButton");
		await close;
		RegionCheck(_book.Count == 0 && beforeDiscard.SequenceEqual(File.ReadAllBytes(target)), "discard and close does not rewrite file");

		static void CreateFixture(string path, bool rotated)
		{
			nint doc = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				nint page = PdfiumNative.FPDFPage_New(doc, 0, rotated ? 900 : 600, rotated ? 500 : 800);
				try
				{
					if (rotated)
					{
						PdfiumNative.FPDFPage_SetCropBox(page, 100, 50, 850, 450);
						PdfiumNative.FPDFPage_SetRotation(page, 1);
					}
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(page);
				}
				using FileStream file = File.Create(path);
				RegionCheck(PdfiumSave.SaveTo(doc, file).ok, "create clipboard PDF fixture");
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(doc);
			}
		}

	}

	private static async Task ClickDocumentProbeDialogAsync(Func<ContentDialog?> current, string buttonName)
	{
		DateTime limit = DateTime.UtcNow.AddSeconds(8);
		do
		{
			if (current() is { } dialog &&
				TypographyVisuals(dialog).OfType<Button>().FirstOrDefault(button => button.Name == buttonName) is { } button)
			{
				InvokeRegionButton(button);
				return;
			}
			await Task.Delay(30);
		}
		while (DateTime.UtcNow < limit);
		throw new InvalidOperationException("Expected dialog button " + buttonName);
	}
}
