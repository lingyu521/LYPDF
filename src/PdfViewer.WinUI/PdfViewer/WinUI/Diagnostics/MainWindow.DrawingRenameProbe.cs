using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using WinUI.TableView;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunDrawingRenameProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "drawing-rename.json");
		if (Directory.Exists(Path.Combine(directory, "ocr-source")))
		{
			await RunDrawingRenameOcrProbeAsync(directory, report);
			return;
		}
		try
		{
			string sourceDirectory = Path.Combine(directory, "source");
			string source = Path.Combine(sourceDirectory, "retain.pdf");
			string[] excluded = [Path.Combine(sourceDirectory, "remove-a.pdf"), Path.Combine(sourceDirectory, "remove-b.pdf")];
			string originalHash = Hash(source);
			string[] excludedHashes = excluded.Select(Hash).ToArray();
			_drawingTemplateProbeDirectory = Path.Combine(directory, "templates");
			using (await PdfiumGate.EnterAsync())
			using (var pdf = new PdfDocument(source))
			{
				DrawingTemplates.Save(new DrawingInfoTemplate
				{
					Name = "Rename integration sample",
					DefinitionPaper = DrawingTemplatePaper.FromGeometry(DrawingFolderPageGeometryReader.Read(pdf)),
					Fields =
					[
						new DrawingInfoField("field1", "项目名称", new PdfRect(1, 1, 20, 10)),
						new DrawingInfoField("field3", "专业", new PdfRect(1, 12, 20, 21)),
						new DrawingInfoField("drawingNumber", "图号", new PdfRect(1, 23, 20, 32)),
						new DrawingInfoField("revision", "版本", new PdfRect(1, 34, 20, 43)),
						new DrawingInfoField("drawingTitle", "图名", new PdfRect(1, 45, 20, 54))
					]
				});
			}
			ApplyThemeSelection(3);
			RegionCheck(IsCoolGrayTheme, "cool gray selected");
			Task dialog = ShowDrawingRenameCoreAsync(Path.Combine(directory, "operations"));
			await RegionWaitAsync(() => _drawingRenameDialog?.IsLoaded == true, "rename window opened");
			ContentDialog workspace = _drawingRenameDialog!;
			T Find<T>(string tag) where T : FrameworkElement => Visuals((FrameworkElement)workspace.Content).OfType<T>().First(element => Equals(element.Tag, tag));
			var path = Find<TextBox>("renameSource");
			var output = Find<TextBox>("renameOutput");
			var table = Find<DrawingTableView>("renameRows");
			var composer = Find<DrawingBookmarkComposer>("renameNameTokens");
			var remove = Find<Button>("renameRemoveRows");
			string[] defaultFields = [DrawingFolderNameOptions.Discipline, "drawingNumber", "revision", "drawingTitle"];
			RegionCheck(composer.SelectedFields.SequenceEqual(defaultFields) && composer.SelectedSeparator == "_", "default filename combination on open");
			composer.RemoveField(DrawingFolderNameOptions.Discipline);
			Invoke(Find<Button>("drawingPartsDefault"));
			await RegionWaitAsync(() => composer.SelectedFields.SequenceEqual(defaultFields) && composer.SelectedSeparator == "_", "reset default filename combination");
			path.Text = sourceDirectory;
			output.Text = Path.Combine(directory, "copies");
			SelectRenameProbeScheme(Find<ComboBox>("renameTemplateScheme"), "Rename integration sample");
			Invoke(Find<Button>("renameScan"));
			await RegionWaitAsync(() => !_drawingRenameBusy && table.Items.Count == 3, "three drawings scanned");
			RegionCheck(composer.SelectedFields.SequenceEqual(defaultFields), "default after scanning");

			var plus = Find<Button>("drawingAddToken:drawingTitle");
			var fieldColor = ((SolidColorBrush)plus.Background).Color;
			RegionCheck(fieldColor.G > fieldColor.R && fieldColor == UiThemePalette.For(RootGrid).Color("DrawingFieldAddBg") &&
				!Equals(fieldColor, (Find<ToggleButton>("drawingPart:0").Background as SolidColorBrush)?.Color),
				"rename add buttons use the shared field action color and differ from the sequence");
			RegionCheck(Find<Button>("drawingAddToken:$sequence").Background is SolidColorBrush unselected &&
				unselected.Color.A == 0, "unused filename fields are unfilled");
			await CaptureDialogAsync(composer, Path.Combine(directory, "rename-field-composer.png"));
			var warning = ((SolidColorBrush)table.ValidationForeground(false)!).Color;
			var selectedWarning = ((SolidColorBrush)table.ValidationForeground(true)!).Color;
			RegionCheck(warning.R == 255 && warning.G >= 190 && selectedWarning.R == 102, "cool gray validation resources");
			table.SelectedItems.Clear();
			foreach (var row in table.Items.OfType<RenameRowVm>().Where(row => row.SourceName.StartsWith("remove-", StringComparison.Ordinal)))
				table.SelectedItems.Add(row);
			RegionCheck(remove.IsEnabled, "remove selected rows is enabled");
			Invoke(remove);
			await RegionWaitAsync(() => table.Items.Count == 1, "two selected rows removed");
			RegionCheck(_drawingRenameBatch!.Rows.Count == 1 && excluded.Select(Hash).SequenceEqual(excludedHashes), "remove only affects this batch");

			// Simulate an extraction failure after locating a valid single-page PDF.
			// The actual editor, clipboard-independent commit and output transaction run below.
			DrawingFolderRow retained = _drawingRenameBatch.Rows.Single();
			DrawingFolderField[] values =
			[
				new("field1", "项目名称", "项目", "项目", false, "manual", false, []),
				new("field3", "专业", "建筑", "建筑", false, "manual", false, []),
				new("drawingNumber", "图号", "A-001", "A-001", true, "manual", false, []),
				new("revision", "版本", "B", "B", true, "manual", false, []),
				new("drawingTitle", "图名", "待修订", "待修订", true, "manual", false, [])
			];
			var service = new DrawingFolderService(DrawingTemplates);
			var absent = service.PreviewNames(_drawingRenameBatch with { Rows = [retained with { Template = null, Fields = values }] },
				new DrawingFolderNameOptions { Fields = defaultFields, Separator = "_" }).Rows.Single();
			RegionCheck(absent.NewFileName == "A-001_B_待修订.pdf" && absent.NameIssues.Count == 0,
				"undefined discipline omitted without using the unrelated custom field");
			_drawingRenameBatch = _drawingRenameBatch with
			{
				Rows = [retained with { Fields = values, Status = DrawingFolderRowStatus.NeedsReview, Error = "ocrUnavailable" }]
			};
			await RegionWaitAsync(() => FindTitleCell() != null, "title cell realized");
			TableViewCell cell = FindTitleCell()!;
			table.BeginDraft(cell, table.Items[0], (DrawingValueColumn)cell.Column, [table.Items[0]]);
			RegionCheck(table.DraftEditor is TextBox, "title editor opened");
			((TextBox)table.DraftEditor!).Text = "  已修订图名  ";
			Button Primary() => Visuals(workspace).OfType<Button>().First(button => button.Name == "PrimaryButton");
			Invoke(Primary()); // Commit the active editor on the first click.
			string copy = Path.Combine(output.Text, "建筑_A-001_B_已修订图名.pdf");
			await RegionWaitAsync(() => !_drawingRenameBusy && File.Exists(copy), "corrected title copied");
			RegionCheck(Hash(copy) == originalHash && Hash(source) == originalHash, "copy and source identity");
			RegionCheck(excluded.Select(Hash).SequenceEqual(excludedHashes), "removed rows were not renamed");

			Find<ComboBox>("renameOutputMode").SelectedIndex = 1;
			Invoke(Primary());
			string renamed = Path.Combine(sourceDirectory, "建筑_A-001_B_已修订图名.pdf");
			await RegionWaitAsync(() => !_drawingRenameBusy && File.Exists(renamed), "corrected title renamed in place");
			RegionCheck(!File.Exists(source) && Hash(renamed) == originalHash && excluded.Select(Hash).SequenceEqual(excludedHashes),
				"only the retained drawing was renamed");
			_drawingRenameDialog!.Hide();
			await dialog;

			File.WriteAllText(report, JsonSerializer.Serialize(new
			{
				Passed = true, DistinctFieldAddButtons = true, CoolGrayText = true,
				SelectedRowsRemoved = 2, OriginalsOfRemovedRowsPreserved = true,
				PendingEditCommitted = true, ManualNameAfterReadError = true, Copy = true, RenameInPlace = true,
				DefaultFilenameOrder = true, DefaultReset = true, MissingDisciplineOmitted = true
			}));
			Environment.Exit(0);

			TableViewCell? FindTitleCell() => Visuals(table).OfType<TableViewCell>()
				.FirstOrDefault(cell => cell.Column is DrawingValueColumn { FieldKey: "drawingTitle" });
		}
		catch (Exception error)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task RunDrawingRenameOcrProbeAsync(string directory, string report)
	{
		try
		{
			string source = Path.Combine(directory, "ocr-source");
			string reference = Path.Combine(source, "01.pdf");
			_drawingTemplateProbeDirectory = Path.Combine(directory, "templates");
			_ocrModelProbeDirectory = Path.Combine(directory, "models");
			RegionCheck(OcrModels.Current == null, "OCR model store starts empty");
			string preferencePath = Path.Combine(directory, "viewer-preferences.json");
			var settings = (StackPanel)BuildOcrSettingsPanel();
			RegionCheck(!settings.Children.OfType<ComboBox>().Any(item => Equals(item.Tag, "drawingOcrWorkers")),
				"OCR settings no longer expose the drawing concurrency controls");
			var bundledModel = settings.Children.OfType<TextBlock>().Single(item =>
				Equals(item.Tag, "ocrBundledModelName"));
			RegionCheck(bundledModel.Text.StartsWith(UiText.L("PaddleOCR LY 特训版"), StringComparison.Ordinal),
				"reader settings show the localized trained model name");
			await EnsureOcrModelAsync(CancellationToken.None);
			RegionCheck(OcrModels.Current?.Manifest.Id == OcrModelManager.RecommendedModelId &&
				OcrModels.Current.Manifest.Version == OcrModelManager.RecommendedModelVersion,
				"first use installs the bundled trained model");
			var repair = settings.Children.OfType<Button>().Single(item => Equals(item.Tag, "ocrInstallBundledModel"));
			Invoke(repair);
			await RegionWaitAsync(() => !_ocrModelChanging && OcrModels.Current?.Manifest.ModelName ==
				OcrModelManager.RecommendedModelName, "trained model can be repaired offline");
			_ocrManaging = false;
			int tableTheme = int.TryParse(Environment.GetEnvironmentVariable("LYPDF_RENAME_TABLE_THEME"), out int requestedTheme)
				&& requestedTheme is 1 or 2 or 3 ? requestedTheme : 3;
			ApplyThemeSelection(tableTheme);

			var fields = new (string, string, PdfRect, bool, bool, string)[]
			{
				("drawingNumber", "图号", new PdfRect(437, 491, 105, 35), true, true, ""),
				("drawingTitle", "图名", new PdfRect(552, 491, 205, 35), true, true, ""),
				("revision", "版本", new PdfRect(437, 535, 105, 36), true, true, "")
			};
			DrawingInfoTemplate template = await DrawingInfo.CreateFieldTemplateAsync(File.ReadAllBytes(reference), 0,
				fields, "Raster title block", default);
			DrawingTemplates.Save(template);
			var alternate = DrawingTemplates.Save(template with { Id = Guid.NewGuid().ToString("N"), Name = "Alternate title block" });
			var templatePaper = template.DefinitionPaper!;
			var otherSize = DrawingTemplates.Save(template with
			{
				Id = Guid.NewGuid().ToString("N"), Name = "Other-size supplement QA",
				DefinitionPaper = templatePaper with
				{
					WidthMm = templatePaper.WidthMm + 45, HeightMm = templatePaper.HeightMm + 45,
					VisibleWidthMm = templatePaper.VisibleWidthMm + 45, VisibleHeightMm = templatePaper.VisibleHeightMm + 45
				}
			});
			bool runSingleWorker = Environment.GetEnvironmentVariable("LYPDF_RENAME_OCR_SINGLE_WORKER") == "1";
			RegionCheck(UiText.TryGetEntry("启用 OCR 多线程", out var parallelText)
				&& parallelText.EnUS == "Enable multithreaded OCR", "the drawing workflow labels have an English translation");
			Task dialog = ShowDrawingRenameCoreAsync(Path.Combine(directory, "operations"), preferencePath);
			await RegionWaitAsync(() => _drawingRenameDialog?.IsLoaded == true, "rename window opened");
			ContentDialog workspace = _drawingRenameDialog!;
			T Find<T>(string tag) where T : FrameworkElement => Visuals((FrameworkElement)workspace.Content)
				.OfType<T>().First(element => Equals(element.Tag, tag));
			var parallel = Find<CheckBox>("renameParallelOcr");
			var threads = Find<ComboBox>("renameOcrThreads");
			RegionCheck(parallel.IsChecked == true && threads.IsEnabled && Equals(threads.SelectedItem, 2)
				&& threads.Items.Cast<int>().SequenceEqual([2, 4, 8]), "default and available thread counts");
			threads.SelectedItem = 4;
			RegionCheck(ViewerPreferences.Load(preferencePath).DrawingOcrWorkers == 4, "change to four threads saves");
			parallel.IsChecked = false;
			RegionCheck(!threads.IsEnabled && ViewerPreferences.Load(preferencePath).DrawingOcrWorkers == 1,
				"switching off selects one worker");
			parallel.IsChecked = true;
			RegionCheck(threads.IsEnabled && ViewerPreferences.Load(preferencePath).DrawingOcrWorkers == 4,
				"switching on restores the chosen thread count in the dialog");
			threads.SelectedItem = 8;
			parallel.IsChecked = !runSingleWorker;
			int requestedWorkers = runSingleWorker ? 1 : 8;
			RegionCheck(ViewerPreferences.Load(preferencePath).DrawingOcrWorkers == requestedWorkers, "batch worker preference saved");
			_drawingRenameDialog!.Hide();
			await dialog;
			DrawingPagePreview? previewController = null;
			dialog = ShowDrawingRenameCoreAsync(Path.Combine(directory, "operations"), preferencePath, value => previewController = value);
			await RegionWaitAsync(() => _drawingRenameDialog?.IsLoaded == true, "rename window reopened");
			workspace = _drawingRenameDialog!;
			parallel = Find<CheckBox>("renameParallelOcr");
			threads = Find<ComboBox>("renameOcrThreads");
			RegionCheck(parallel.IsChecked == !runSingleWorker && threads.IsEnabled == !runSingleWorker
				&& Equals(threads.SelectedItem, runSingleWorker ? 2 : 8), "saved worker preference applied when reopened");
			Button read = Find<Button>("renameRead");
			Button scan = Find<Button>("renameScan");
			ComboBox schemes = Find<ComboBox>("renameTemplateScheme");
			var sourceInput = Find<TextBox>("renameSource");
			var completedStatus = Find<TextBlock>("renameStatus");
			var sourceLine = Find<Grid>("renameSourceLine");
			var progressPanel = Visuals(workspace).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "renameProgress"));
			var progress = Visuals(progressPanel).OfType<ProgressBar>().Single(bar => Equals(bar.Tag, "renameProgressBar"));
			var progressLabel = Visuals(progressPanel).OfType<TextBlock>().Single(label => Equals(label.Tag, "renameProgressText"));
			await RegionWaitAsync(() => progress.IsLoaded && progress.ActualHeight > 0 && sourceLine.ActualHeight > 0 &&
				ProgressLayout().BarTop is >= 0 and < 24, "the top progress bar settles in the modeless header before the first scan");
			await Task.Delay(200);
			workspace.UpdateLayout();
			var initialProgress = ProgressLayout();
			VerifyProgressLayout("idle");
			RegionCheck(schemes.SelectedIndex == -1 && scan.IsEnabled && !read.IsEnabled &&
				!Visuals((FrameworkElement)workspace.Content).OfType<Button>().Any(button => Equals(button.Tag, "renameConfirmTemplates")),
				"no scheme is preselected and the scan command is available");
			sourceInput.Text = source;
			Invoke(scan);
			var scanPrompt = (Flyout)Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.GetAttachedFlyout(schemes);
			await RegionWaitAsync(() => scanPrompt.Content is TextBlock { IsLoaded: true } prompt &&
				prompt.Text == UiText.L("请先选择图框样板方案。"), "the scan command opens a scheme selection prompt");
			RegionCheck(scan.IsEnabled && !read.IsEnabled && !_drawingRenameBusy && _drawingRenameBatch == null,
				"the missing-scheme prompt does not start checking");
			scanPrompt.Hide();
			SelectRenameProbeScheme(schemes, alternate.Name);
			RegionCheck(scan.IsEnabled && !read.IsEnabled, "checking is enabled once a scheme is selected");
			await VerifyInputHoverAsync();
			Invoke(scan);
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch?.Rows.Count == 8, "alternate scheme scanned");
			RegionCheck(read.IsEnabled && _drawingRenameBatch!.Rows.All(row => row.Template?.Id == alternate.Id && row.Fields.Count == 0),
				"matching reads only the explicitly selected scheme and needs no confirmation");
			SelectRenameProbeScheme(schemes, template.Name);
			RegionCheck(scan.IsEnabled && !read.IsEnabled && (_drawingRenameBatch?.Rows.Count ?? 0) == 0,
				"changing scheme clears the old assignments before a new scan");
			Invoke(scan);
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch?.Rows.Count == 8, "raster drawings scanned");
			RegionCheck(read.IsEnabled && _drawingRenameBatch!.Rows.All(row => row.Template?.Id == template.Id && row.Fields.Count == 0),
				"selected primary scheme enables reading immediately after matching");
			VerifyProgressLayout("after scan");
			RegionCheck(string.IsNullOrEmpty(completedStatus.Text), "a successful all-matched scan leaves no completion message");

			var flyout = (Flyout)read.Flyout;
			flyout.ShowAt(read);
			var content = (StackPanel)flyout.Content;
			var choices = (StackPanel)content.Children.OfType<ScrollViewer>().Single().Content;
			choices.Children.OfType<CheckBox>().Single(item => Equals(item.Tag, "renameReadField:revision")).IsChecked = false;
			Invoke(content.Children.OfType<Button>().Single(item => Equals(item.Tag, "renameReadStart")));
			await RegionWaitAsync(() => _drawingRenameBusy && !parallel.IsEnabled && !threads.IsEnabled,
				"concurrency controls lock during recognition");
			VerifyProgressLayout("during OCR");
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch?.Rows.All(row => row.Fields.Count >= 2) == true,
				"actual rename UI finished OCR");
			RegionCheck(parallel.IsEnabled && threads.IsEnabled == !runSingleWorker, "concurrency controls unlock after recognition");
			VerifyProgressLayout("after OCR");
			var expected = JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string[]>>(
				File.ReadAllText(Path.Combine(source, "expected.json")))!;
			var rows = _drawingRenameBatch!.Rows;
			RegionCheck(rows.Select(row => Path.GetFileName(row.SourcePath)).SequenceEqual(expected.Keys), "batch order is unchanged");
			foreach (DrawingFolderRow row in rows)
			{
				RegionCheck(row.Fields.Select(field => field.Value).SequenceEqual(expected[Path.GetFileName(row.SourcePath)])
					&& row.Fields.All(field => field.Source == "ocr"), "selected fields matched for " + row.SourcePath);
			}
			var table = Find<DrawingTableView>("renameRows");
			var preview = Find<Image>("renamePreviewImage");
			var filename = Find<TextBlock>("renamePreviewFilename");
			SelectDrawing("01.pdf");
			try
			{
				await RegionWaitAsync(() => preview.Source is Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap
					&& filename.Text == "01.pdf", "selected row preview rendered");
			}
			catch (Exception error)
			{
				var message = Find<TextBlock>("renamePreviewMessage");
				throw new InvalidOperationException($"Preview filename '{filename.Text}', status '{message.Text}', source '{preview.Source}', selection '{table.SelectedItem}', cell '{table.CurrentCellSlot}'", error);
			}
			var previewSurface = Find<Border>("renameDrawingPreview");
			var viewport = Find<Grid>("renamePreviewViewport");
			var transform = Visuals(viewport).OfType<Canvas>().Select(canvas => canvas.RenderTransform).OfType<CompositeTransform>().Single();
			var pointer = new Windows.Foundation.Point(viewport.ActualWidth * .72, viewport.ActualHeight * .42);
			double fit = transform.ScaleX;
			double pageX = (pointer.X - transform.TranslateX) / fit, pageY = (pointer.Y - transform.TranslateY) / fit;
			RegionCheck(previewController!.ZoomAt(pointer, 120) && Math.Abs(transform.ScaleX / fit - 1.2) < .01 &&
				Math.Abs(transform.TranslateX + pageX * transform.ScaleX - pointer.X) < .05 &&
				Math.Abs(transform.TranslateY + pageY * transform.ScaleY - pointer.Y) < .05 &&
				viewport.Clip is RectangleGeometry, "wheel zoom anchors the same point and clips the preview");
			previewController.ZoomAt(pointer, -120);
			RegionCheck(Math.Abs(transform.ScaleX - fit) < .001, "wheel down returns to the original scale");
			previewController.ZoomAt(pointer, 120 * 12);
			await RegionWaitAsync(() => preview.Source is Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap full &&
				Math.Max(full.PixelWidth, full.PixelHeight) >= 1920, "zoom requests a clearer bitmap");
			previewController.ZoomAt(pointer, -120 * 12);
			var tableSurface = Find<Grid>("renameTableScroll");
			var body = (FrameworkElement)workspace.Content;
			double tableRight = tableSurface.TransformToVisual(body).TransformPoint(default).X + tableSurface.ActualWidth;
			double previewLeft = previewSurface.TransformToVisual(body).TransformPoint(default).X;
			RegionCheck(previewSurface.ActualWidth >= 136 && previewLeft >= tableRight, "preview is beside the table");
			await VerifyPreviewSplitter();
			var readCommands = Find<StackPanel>("renameReadCommands");
			RegionCheck(readCommands.Parent is ToolbarFlowPanel toolbar && toolbar.Children[0] == readCommands &&
				readCommands.Children[0] == read && readCommands.Children.Contains(parallel) && readCommands.Children.Contains(threads),
				"recognition and worker options start the button row");
			await VerifyRenameTableLayoutAsync(table, tableSurface, tableTheme, directory);
			await VerifyColumnFilters();
			await VerifyTitleSpaceCleanup();
			SelectDrawing("01.pdf");
			await RegionWaitAsync(() => filename.Text == "01.pdf", "restore the first preview after testing search and cleanup");
			Invoke(Find<Button>("renamePreviewRight"));
			await RegionWaitAsync(() => ((RotateTransform)preview.RenderTransform).Angle == 90, "right preview rotation");
			RegionCheck(_drawingRenameBatch!.Rows[0].ReadRotationQuarterTurns == 1 &&
				_drawingRenameBatch.Rows[0].Template == null && _drawingRenameBatch.Rows[0].Fields.Count == 0 &&
				_drawingRenameBatch.Rows[1].Value("drawingNumber") == "A-002" && read.IsEnabled,
				"rotation clears only the incompatible row while the other matched rows remain readable");
			Invoke(Find<Button>("renamePreviewLeft"));
			await RegionWaitAsync(() => ((RotateTransform)preview.RenderTransform).Angle == 0, "left preview rotation");
			await RegionWaitAsync(() => read.IsEnabled && _drawingRenameBatch?.Rows[0].Template?.Id == template.Id,
				"restoring the orientation rematches the selected scheme without confirmation");
			await CaptureRenamePreviewProbeAsync(body, Path.Combine(directory, "drawing-preview.png"));

			DrawingFolderRow[] validationRows = _drawingRenameBatch!.Rows.ToArray();
			for (int i = 0; i < 3; i++)
			{
				var original = validationRows[i];
				validationRows[i] = original with
				{
					Fields = original.Fields.Select(field => field.Key == "drawingNumber"
						? field with { RawText = "Test sentinel", Value = "Test sentinel" } : field).ToArray()
				};
			}
			_drawingRenameBatch = _drawingRenameBatch with { Rows = validationRows };
			table.SelectColumnHeader(DrawingIndex("01.pdf"));
			table.SelectColumnHeader(DrawingIndex("02.pdf"), ctrl: true);
			object targetItem = table.Items[DrawingIndex("02.pdf")];
			await RegionWaitAsync(() => table.ContainerFromItem(targetItem) is FrameworkElement, "right-click target realized");
			var container = (FrameworkElement)table.ContainerFromItem(targetItem);
			await InvokeContextCommandAsync(targetItem, container, "RenameRereadRow");
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch!.Rows[0].Value("drawingNumber") == "A-001" &&
				_drawingRenameBatch.Rows[1].Value("drawingNumber") == "A-002", "right-click reread restores both selected drawings");
			RegionCheck(_drawingRenameBatch!.Rows[2].Value("drawingNumber") == "Test sentinel" && table.SelectedItems.Count == 2,
				"right-click reread preserves row selection and leaves the third drawing alone");

			var rotatedCell = DrawingCell("02.pdf", "renameField:drawingTitle");
			await InvokeContextCommandAsync(targetItem, rotatedCell, "RenameRotateRight", (DrawingValueColumn)rotatedCell.Column);
			await RegionWaitAsync(() => _drawingRenameBatch!.Rows.Take(2).All(row => row.ReadRotationQuarterTurns == 1),
				"right-clicking a cell rotates both selected drawings");
			RegionCheck(_drawingRenameBatch!.Rows.Take(2).All(row => row.Template == null && row.Fields.Count == 0) &&
				_drawingRenameBatch.Rows[2].ReadRotationQuarterTurns == 0 && table.SelectedItems.Count == 2,
				"batch rotation only invalidates the selected drawings and retains row selection");
			await InvokeContextCommandAsync(targetItem, container, "RenameRotateLeft");
			await RegionWaitAsync(() => _drawingRenameBatch!.Rows.Take(2).All(row =>
				row.ReadRotationQuarterTurns == 0 && row.Template?.Id == template.Id),
				"left rotation restores both directions and matches their templates");

			object outsideItem = table.Items[DrawingIndex("03.pdf")];
			await RegionWaitAsync(() => table.ContainerFromItem(outsideItem) is FrameworkElement, "third right-click target realized");
			await InvokeContextCommandAsync(outsideItem, (FrameworkElement)table.ContainerFromItem(outsideItem), "RenameRereadRow");
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch!.Rows[2].Value("drawingNumber") == rows[2].Value("drawingNumber"),
				"right-clicking a drawing outside the selection reads that drawing alone");
			RegionCheck(_drawingRenameBatch!.Rows.Take(2).All(row => row.Fields.Count == 0),
				"right-clicking outside the selection leaves both selected rows alone");
			await InvokeContextCommandAsync(targetItem, container, "RenameRereadRow");
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch!.Rows[1].Value("drawingNumber") == "A-002",
				"selected rows can reread immediately after rotating back");

			async Task InvokeContextCommandAsync(object item, FrameworkElement anchor, string name, DrawingValueColumn? column = null)
			{
				var contextMenu = typeof(DrawingTableView).GetMethod("ContextMenu",
					System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
				var menu = (MenuFlyout)contextMenu.Invoke(table, [item, anchor, column])!;
				menu.ShowAt(anchor);
				var command = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Name == name);
				await RegionWaitAsync(() => command.IsLoaded && command.IsEnabled, name + " is visible and enabled");
				var peer = new MenuFlyoutItemAutomationPeer(command);
				((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			}
			SelectDrawing("02.pdf");
			await RegionWaitAsync(() => preview.Source is Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap
				&& filename.Text == "02.pdf", "preview follows the newly selected row");

			var titleCell = DrawingCell("01.pdf", "renameField:drawingTitle");
			table.SelectColumnHeader(DrawingIndex("01.pdf"));
			table.SelectColumnHeader(DrawingIndex("02.pdf"), ctrl: true);
			table.RememberBatchEditPress(titleCell);
			// TableView selects the clicked cell before our Tapped handler runs.
			table.DeselectAll();
			table.KeepRowsAfterCellTap(titleCell);
			RegionCheck(table.SelectedItems.Count == 2 && table.CurrentCellSlot == titleCell.Slot,
				"click on an editable cell retains the selected rows and selects the edit column");
			table.BeginPointerDraft(titleCell, table.Items[titleCell.Slot.Row], (DrawingValueColumn)titleCell.Column);
			RegionCheck(table.EditingItems.Count == 2 && table.SelectedItems.Count == 2, "the double tap retains the original selected rows");
			((TextBox)table.DraftEditor!).Text = "Batch title for two rows";
			RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.Enter), "batch text edit committed");
			RegionCheck(_drawingRenameBatch!.Rows.Take(2).All(row => row.Value("drawingTitle") == "Batch title for two rows")
				&& _drawingRenameBatch.Rows[2].Value("drawingTitle") == rows[2].Value("drawingTitle")
				&& _drawingRenameBatch.Rows[1].Value("drawingNumber") == rows[1].Value("drawingNumber"),
				"only the edited field of the selected rows changed");

			var numberCell = DrawingCell("02.pdf", "renameField:drawingNumber");
			int numberIndex = numberCell.Slot.Row;
			int anchorIndex = numberIndex > 0 ? numberIndex - 1 : numberIndex + 1;
			string anchorId = ((RenameRowVm)table.Items[anchorIndex]).Id;
			string numberId = ((RenameRowVm)table.Items[numberIndex]).Id;
			table.SelectColumnHeader(anchorIndex);
			table.SelectColumnHeader(numberIndex, shift: true);
			table.CurrentCellSlot = numberCell.Slot;
			RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.F2) && table.EditingItems.Count == 2,
				"F2 edits the Shift-selected rows");
			var beforeNumbers = _drawingRenameBatch.Rows.ToDictionary(row => row.Id, row => row.Value("drawingNumber"));
			string number = beforeNumbers[numberId];
			string previousNumber = beforeNumbers[anchorId];
			RegionCheck(((TextBox)table.DraftEditor!).Text == number, "the source row already contains the desired value");
			table.FinishEdit();
			RegionCheck(previousNumber != number && _drawingRenameBatch.Rows.Single(row => row.Id == anchorId).Value("drawingNumber") == previousNumber,
				"leaving an unchanged editor does not apply to other rows");
			table.HandleEditingKey(Windows.System.VirtualKey.F2);
			table.HandleEditingKey(Windows.System.VirtualKey.Enter);
			RegionCheck(_drawingRenameBatch.Rows.All(row => row.Value("drawingNumber") ==
				(row.Id == anchorId ? number : beforeNumbers[row.Id])), "Enter can explicitly apply the current row value to the batch");
			var currentNumberCell = DrawingCell("02.pdf", "renameField:drawingNumber");
			table.CurrentCellSlot = currentNumberCell.Slot;
			table.HandleEditingKey(Windows.System.VirtualKey.F2);
			((TextBox)table.DraftEditor!).Text = "Canceled batch";
			table.HandleEditingKey(Windows.System.VirtualKey.Escape);
			RegionCheck(_drawingRenameBatch.Rows.Where(row => row.Id == anchorId || row.Id == numberId)
				.All(row => row.Value("drawingNumber") == number), "Escape cancels the entire edit");
			// Scan fresh paper geometry after the earlier filter and edit scenarios.
			Invoke(scan);
			await RegionWaitAsync(() => !_drawingRenameBusy && _drawingRenameBatch?.Rows.Count == 8 &&
				_drawingRenameBatch.Rows.All(row => row.Template?.Id == template.Id && row.Fields.Count == 0),
				"manual assignment starts with fresh matching paper metadata");
			var manualIds = _drawingRenameBatch!.Rows.Take(2).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
			_drawingRenameBatch = _drawingRenameBatch with
			{
				Rows = _drawingRenameBatch.Rows.Select(row => manualIds.Contains(row.Id)
					? row with { Template = null, ManualTemplate = null, Status = DrawingFolderRowStatus.Unmatched } : row).ToArray()
			};
			var query = Find<TextBox>("renameSearch");
			query.Text = "01.pdf";
			await RegionWaitAsync(() => table.Items.Count == 1, "search refreshes the unresolved first row");
			query.Text = "";
			await RegionWaitAsync(() => table.Items.Count == 8 &&
				table.Items.OfType<RenameRowVm>().Take(2).All(row => row.SelectedTemplateChoice == null) &&
				Visuals(table).OfType<TableViewCell>().Any(cell => cell.Slot.Row == 0 && cell.Column is DrawingValueColumn { FieldKey: "$template" }),
				"unresolved rows have empty visible selections and valid paper geometry");
			var templateCell = Visuals(table).OfType<TableViewCell>().First(cell => cell.Slot.Row == 0 &&
				cell.Column is DrawingValueColumn { FieldKey: "$template" });
			var templateColumn = (DrawingValueColumn)templateCell.Column;
			var choice = templateColumn.Choices!(table.Items[0]).OfType<RenameTemplateChoice>().Single();
			RegionCheck(choice.Id == template.Id, "row template choices exclude other schemes");
			table.SelectColumnHeader(0);
			table.SelectColumnHeader(1, ctrl: true);
			string Selection() => string.Join(", ", table.SelectedItems.OfType<RenameRowVm>().Select(row => row.SourceName));
			try
			{
				Invoke(Visuals(templateCell).OfType<DrawingChoiceButton>().Single());
				await RegionWaitAsync(() => table.DraftEditor is ComboBox { IsLoaded: true, IsDropDownOpen: true },
					"row template dropdown opens for the selected rows");
				RegionCheck(table.EditingItems.OfType<RenameRowVm>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(manualIds),
					"the row template dropdown captured both selected rows");
				var editor = (ComboBox)table.DraftEditor!;
				editor.SelectedItem = choice;
				RegionCheck(Equals(editor.SelectedItem, choice), "the editor selects the only in-scope template");
				RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.Enter), "Enter commits the template choice");
				await RegionWaitAsync(() => _drawingRenameBatch!.Rows.Take(2).All(row =>
					row.ManualTemplate?.Id == template.Id && row.Template?.Id == template.Id) &&
					_drawingRenameBatch.Rows[2].ManualTemplate == null && Equals(_drawingRenameBatch.Rows[2].Template, rows[2].Template),
					"manual assignment affected only the selected rows and stayed inside the active scheme");
			}
			catch (Exception error)
			{
				string states = string.Join("; ", _drawingRenameBatch!.Rows.Take(3).Select(row =>
					$"{row.RelativePath}: {row.PaperId} {row.WidthMm:0.##}×{row.HeightMm:0.##}, {row.Status}, " +
					$"template={row.Template?.Id}, manual={row.ManualTemplate?.Id}, match={row.MatchRule}, error={row.Error}"));
				throw new InvalidOperationException($"Expected template {template.Id}; selected rows: {Selection()}; " +
					$"dialog status: {Find<TextBlock>("renameStatus").Text}; row states: {states}", error);
			}
			await VerifySupplementFromFile();
			await VerifyIssuesAndSorting();

			_drawingRenameDialog!.Hide();
			await dialog;
			File.WriteAllText(report, JsonSerializer.Serialize(new
			{
				Passed = true, Model = OcrModels.Current.Manifest.Id, OcrModels.Current.Manifest.Version,
				Rows = rows.Count, SelectedFieldsOnly = true, SourceOrderPreserved = true, AnnotationIgnored = true,
				RightPreview = true, PreviewRotation = true, PreviewFollowsSelection = true, ContextReadSelectedRows = true,
				ContextRotateSelectedRows = true, ContextOutsideSelectionAffectsOnlyClickedDrawing = true,
				TableTheme = tableTheme, TableScrollBarGutters = true, WideScrollBars = true, InlineEditorAligned = true, RotationAssignedToRecognition = true,
				DialogOcrControls = true, RecognitionCommandsFirst = true, SelectedRowsBatchEdit = true, DarkTableTextVerified = tableTheme == 2,
				RequestedWorkers = requestedWorkers, ProcessId = Environment.ProcessId, CursorAnchoredZoom = true, DetailRerender = true,
				ColumnFilters = true, SupplementFromSelectedFile = true, SchemeRequiredBeforeScan = true, ShowsMissingSchemePrompt = true,
				SchemeChangesInvalidateScan = true, MatchesWithinSelectedScheme = true, NoConfirmationButton = true,
				RotatedRowsRematchWithinScheme = true, SharedTemplateShowsSchemeAndLayout = true,
				PreviewSplitterResizesWithinBounds = true, TitleSpaceCleanup = true, TitleSpaceCleanupRedButton = true,
				InputHoverFillUnchanged = true, ButtonHoverFillChanges = true,
				ProgressAlwaysVisible = true, ProgressLayoutStable = true, ScanSuccessMessageRemoved = true,
				IssueRowsFirst = true, IssueRowsRed = true, SourceFilenameSorting = true, DrawingNumberSorting = true,
				ActiveSortingIgnoresIssuePriority = true, IssuesStayRedWhenSorted = true, ClearSortingRestoresIssuePriority = true,
				EditsPreserveRowOrder = true, EditedIssueStaysInPlace = true
			}));
			Environment.Exit(0);

			(double PanelHeight, double BarHeight, double BarTop, double SourceTop) ProgressLayout()
			{
				var root = _drawingRenameWindow!.Root;
				return (progressPanel.ActualHeight, progress.ActualHeight,
					progress.TransformToVisual(root).TransformPoint(default).Y,
					sourceLine.TransformToVisual(root).TransformPoint(default).Y);
			}

			void VerifyProgressLayout(string state)
			{
				workspace.UpdateLayout();
				var current = ProgressLayout();
				RegionCheck(progressPanel.Visibility == Visibility.Visible && progress.Visibility == Visibility.Visible &&
					progressLabel.Visibility == Visibility.Collapsed && string.IsNullOrEmpty(progressLabel.Text) &&
					current.BarHeight >= 3 && current.BarTop + current.BarHeight <= current.SourceTop + .5 &&
					Math.Abs(current.PanelHeight - initialProgress.PanelHeight) < .5 &&
					Math.Abs(current.BarHeight - initialProgress.BarHeight) < .5 &&
					Math.Abs(current.BarTop - initialProgress.BarTop) < .5 &&
					Math.Abs(current.SourceTop - initialProgress.SourceTop) < .5,
					$"progress remains above content and reserves the same space ({state}, initial {initialProgress}, current {current})");
			}

			async Task VerifyInputHoverAsync()
			{
				await VerifyHoverFill(sourceInput, "BorderElement", expectChange: false);
				await VerifyHoverFill(schemes, "Background", expectChange: false);
				await VerifyHoverFill(scan, null, expectChange: true);
			}

			async Task VerifyHoverFill(Control control, string? borderName, bool expectChange, bool expectRed = false)
			{
				control.ApplyTemplate();
				try
				{
					uint before = await Fill("Normal");
					uint after = await Fill("PointerOver");
					if (expectRed)
						RegionCheck(IsRed(before) && IsRed(after), $"{control.Tag} stays red on hover: {before:X8} → {after:X8}");
					RegionCheck((before != after) == expectChange,
						$"{control.Tag} hover fill changes={expectChange}: {before:X8} → {after:X8}");
				}
				finally
				{
					VisualStateManager.GoToState(control, "Normal", useTransitions: false);
				}

				static bool IsRed(uint pixel) => (pixel >> 16 & 255) > (pixel >> 8 & 255) + 4 && (pixel >> 16 & 255) > (pixel & 255) + 4;

				async Task<uint> Fill(string state)
				{
					RegionCheck(VisualStateManager.GoToState(control, state, useTransitions: false), $"{control.Tag} exposes {state}");
					await Task.Delay(35);
					if (borderName != null)
					{
						var color = ((SolidColorBrush)Visuals(control).OfType<Border>().First(part => part.Name == borderName).Background).Color;
						return ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
					}
					var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
					await bitmap.RenderAsync(control);
					byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
					return BitConverter.ToUInt32(pixels, (8 * bitmap.PixelWidth + 8) * 4);
				}
			}

			int DrawingIndex(string name) => Array.FindIndex(table.Items.OfType<RenameRowVm>().ToArray(), row => row.SourceName == name);

			TableViewCell DrawingCell(string name, string elementTag)
			{
				int rowIndex = DrawingIndex(name);
				return Visuals(table).OfType<TableViewCell>().First(cell => cell.Slot.Row == rowIndex &&
					cell.Column is DrawingValueColumn column && column.ElementTag == elementTag);
			}

			void SelectDrawing(string name)
			{
				int index = DrawingIndex(name);
				RegionCheck(index >= 0, "visible row for " + name);
				table.ClearRowAndCellSelection();
				table.SelectedItem = table.Items[index];
				table.CurrentCellSlot = new TableViewCellSlot(index, 1);
			}

			async Task VerifyIssuesAndSorting()
			{
				var nameComposer = Find<DrawingBookmarkComposer>("renameNameTokens");
				foreach (string field in nameComposer.SelectedFields.Where(field => field != "drawingNumber"))
					nameComposer.RemoveField(field);
				RegionCheck(nameComposer.SelectedFields.SequenceEqual(["drawingNumber"]), "the order fixture names drawings only by number");
				var currentBatch = _drawingRenameBatch!;
				string[] numbers = ["A-03", "A-05", "A-08", "A-02", "A-06", "A-07", "A-04", "A-01"];
				_drawingRenameBatch = currentBatch with
				{
					Rows = currentBatch.Rows.Select((row, index) => row with
					{
						Fields = [new DrawingFolderField("drawingNumber", "图号", numbers[index], numbers[index], true, "ocr", false, [])],
						Status = index is 4 or 7 ? DrawingFolderRowStatus.NeedsReview : DrawingFolderRowStatus.Read,
						Error = index is 4 or 7 ? "ocrUnavailable" : "",
						NameIssues = [],
						NameFieldKeys = ["drawingNumber"]
					}).ToArray()
				};
				var search = Find<TextBox>("renameSearch");
				search.Text = "05.pdf";
				await RegionWaitAsync(() => table.Items.Count == 1, "refreshing the seeded review list through the real search field");
				search.Text = "";
				await ExpectOrder(["05.pdf", "08.pdf", "01.pdf", "02.pdf", "03.pdf", "04.pdf", "06.pdf", "07.pdf"],
					"problem rows automatically precede healthy rows");
				SelectDrawing("01.pdf");
				// Filtering updates Items before the virtualized row presenters are recycled.
				// Wait for both issue rows and all three cells before retaining UI references.
				table.ScrollIntoView(table.Items[0]);
				await RegionWaitAsync(() =>
				{
					bool Ready(string name, string field) =>
						Visuals(table).OfType<TableViewCell>().Any(cell => cell.IsLoaded &&
							cell.Slot.Row == DrawingIndex(name) &&
							cell.Column is DrawingValueColumn column && column.ElementTag == field);
					return Ready("05.pdf", "renameSourceFilename") && Ready("05.pdf", "renameField:drawingNumber")
						&& Ready("08.pdf", "renameField:drawingNumber");
				}, "the first two virtualized issue rows are realized after clearing search");
				var issueCell = DrawingCell("05.pdf", "renameSourceFilename");
				var numberCell = DrawingCell("05.pdf", "renameField:drawingNumber");
				var secondIssueCell = DrawingCell("08.pdf", "renameField:drawingNumber");
				var warning = ((SolidColorBrush)table.ValidationForeground(false)!).Color;
				var selectedWarning = ((SolidColorBrush)table.ValidationForeground(true)!).Color;
				RegionCheck(warning.R > warning.G && warning.R > warning.B, "review foreground is red");
				await RegionWaitAsync(() => IsColor(issueCell, warning) && IsColor(numberCell, warning) && IsColor(secondIssueCell, warning),
					"the source name and non-failing recognised number use red across an issue row");
				SelectDrawing("05.pdf");
				await RegionWaitAsync(() => IsColor(issueCell, selectedWarning), "selected issue row retains the theme-specific red foreground");
				await CaptureRenamePreviewProbeAsync(table, Path.Combine(directory, "drawing-table-issue-sorting.png"));

				var sourceHeader = SortHeader("renameSourceFilename", UiText.L("源文件"));
				var numberHeader = SortHeader("renameField:drawingNumber", UiText.L("图号"));
				ClickSortHeader(sourceHeader);
				await ExpectOrder(["01.pdf", "02.pdf", "03.pdf", "04.pdf", "05.pdf", "06.pdf", "07.pdf", "08.pdf"], "source filename ascending across the whole list");
				RegionCheck(sourceHeader.Column.SortDirection == SortDirection.Ascending, "source header shows ascending");
				SelectDrawing("01.pdf");
				await RegionWaitAsync(() => HasIssueColor("05.pdf", "renameSourceFilename"),
					"a problem row remains red when moved below healthy rows by source filename");
				ClickSortHeader(sourceHeader);
				await ExpectOrder(["08.pdf", "07.pdf", "06.pdf", "05.pdf", "04.pdf", "03.pdf", "02.pdf", "01.pdf"], "source filename descending across the whole list");
				RegionCheck(sourceHeader.Column.SortDirection == SortDirection.Descending, "source header shows descending");
				ClickSortHeader(numberHeader);
				await ExpectOrder(["08.pdf", "04.pdf", "01.pdf", "07.pdf", "02.pdf", "05.pdf", "06.pdf", "03.pdf"], "drawing number ascending across the whole list");
				RegionCheck(numberHeader.Column.SortDirection == SortDirection.Ascending && sourceHeader.Column.SortDirection == null,
					"selecting the drawing number clears the old header indicator");
				ClickSortHeader(numberHeader);
				await ExpectOrder(["03.pdf", "06.pdf", "05.pdf", "02.pdf", "07.pdf", "01.pdf", "04.pdf", "08.pdf"], "drawing number descending across the whole list");
				RegionCheck(numberHeader.Column.SortDirection == SortDirection.Descending &&
					_drawingRenameBatch!.Rows.Select(row => row.Id).SequenceEqual(currentBatch.Rows.Select(row => row.Id)),
					"the number header shows descending and visual sorting preserves underlying batch order");
				await EditDrawingNumberWithoutMoving("01.pdf", "Z-99");
				ClickSortHeader(numberHeader);
				await ExpectOrder(["08.pdf", "04.pdf", "07.pdf", "02.pdf", "05.pdf", "06.pdf", "03.pdf", "01.pdf"],
					"the next header click sorts the updated drawing number");
				var clearSort = typeof(TableViewColumnHeader).GetMethod("ClearSortingWithEvent",
					System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
				clearSort.Invoke(numberHeader, null);
				await ExpectOrder(["05.pdf", "08.pdf", "01.pdf", "02.pdf", "03.pdf", "04.pdf", "06.pdf", "07.pdf"],
					"clearing the column sort restores the default problem-first order");
				RegionCheck(numberHeader.Column.SortDirection == null, "clearing the sort removes the direction indicator");
				await EditDrawingNumberWithoutMoving("01.pdf", "A-04");
				RegionCheck(table.Items.OfType<RenameRowVm>().Single(row => row.SourceName == "01.pdf").HasIssues,
					"an edit can mark a duplicate name as a problem without moving the row");

				async Task EditDrawingNumberWithoutMoving(string name, string value)
				{
					SelectDrawing(name);
					var before = table.Items.OfType<RenameRowVm>().Select(row => row.Id).ToArray();
					int rowIndex = DrawingIndex(name);
					table.ScrollIntoView(table.Items[rowIndex]);
					await RegionWaitAsync(() => Visuals(table).OfType<TableViewCell>().Any(cell => cell.Slot.Row == rowIndex &&
						cell.Column is DrawingValueColumn { ElementTag: "renameField:drawingNumber" }), "the number cell is realized for " + name);
					table.CurrentCellSlot = DrawingCell(name, "renameField:drawingNumber").Slot;
					RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.F2) && table.DraftEditor is TextBox, "F2 opens the number editor");
					((TextBox)table.DraftEditor!).Text = value;
					RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.Enter), "the number edit commits");
					await RegionWaitAsync(() => _drawingRenameBatch!.Rows.Single(row => row.RelativePath == name).Value("drawingNumber") == value,
						"the edited drawing number is stored");
					await Task.Delay(125);
					RegionCheck(table.Items.OfType<RenameRowVm>().Select(row => row.Id).SequenceEqual(before),
						"committing a number edit preserves the visual order after deferred refresh");
				}

				bool HasIssueColor(string name, string tag)
				{
					int rowIndex = DrawingIndex(name);
					return Visuals(table).OfType<TableViewCell>().Any(cell => cell.Slot.Row == rowIndex &&
						cell.Column is DrawingValueColumn column && column.ElementTag == tag && IsColor(cell, warning));
				}

				Task ExpectOrder(string[] expected, string description) => RegionWaitAsync(() => table.Items.OfType<RenameRowVm>()
					.Select(row => row.SourceName).SequenceEqual(expected), description);
				static bool IsColor(TableViewCell cell, Windows.UI.Color color) =>
					cell.Foreground is SolidColorBrush brush && brush.Color == color &&
					(cell.Content is not TextBlock text || text.Foreground is SolidColorBrush label && label.Color == color);
				TableViewColumnHeader SortHeader(string tag, string title)
				{
					var header = Visuals(table).OfType<TableViewColumnHeader>().Single(item =>
						item.Column is DrawingValueColumn column && column.ElementTag == tag);
					RegionCheck(header.IsLoaded && header.Column.CanSort && ((DrawingValueColumn)header.Column).HeaderText == title,
						"the actual header is sortable: " + title);
					return header;
				}
				static void ClickSortHeader(TableViewColumnHeader header)
				{
					// Exercise the same TableView header action as a left click without moving the system pointer.
					var sort = typeof(TableViewColumnHeader).GetMethod("DoSort", System.Reflection.BindingFlags.Instance |
						System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!;
					sort.Invoke(header, [null, false]);
				}
			}

			async Task VerifyPreviewSplitter()
			{
				var splitter = Find<DrawingPreviewSplitter>("renamePreviewSplitter");
				RegionCheck(splitter.IsHitTestVisible && splitter.ActualWidth >= 10, "preview splitter has a visible drag target");
				double initialWidth = previewSurface.ActualWidth;
				double initialTableWidth = tableSurface.ActualWidth;
				splitter.ResizeBy(-60);
				await RegionWaitAsync(() => Math.Abs(previewSurface.ActualWidth - initialWidth - 60) <= 1 &&
					Math.Abs(tableSurface.ActualWidth - initialTableWidth + 60) <= 1,
					"dragging left expands the preview and shrinks the table");
				splitter.ResizeBy(-10000);
				await RegionWaitAsync(() => Math.Abs(tableSurface.ActualWidth - 205) <= 1,
					"growing the preview preserves the table minimum");
				splitter.ResizeBy(10000);
				await RegionWaitAsync(() => Math.Abs(previewSurface.ActualWidth - 136) <= 1,
					"dragging right preserves the preview minimum");
				splitter.ResizeBy(previewSurface.ActualWidth - initialWidth);
				await RegionWaitAsync(() => Math.Abs(previewSurface.ActualWidth - initialWidth) <= 1 &&
					filename.Text == "01.pdf" && preview.Source is Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap,
					"the selected drawing stays available when restoring the preview width");
			}

			async Task VerifyTitleSpaceCleanup()
			{
				const string titleKey = "drawingTitle";
				const string spaced = "1- 11轴&A- D轴立面图";
				const string cleaned = "1-11轴&A-D轴立面图";
				const string manualTitle = "人工 保留";
				var strip = Find<Button>("renameStripTitleSpaces");
				var selectNone = Find<Button>("renameSelectNone");
				RegionCheck(strip.Parent is Panel buttons && buttons.Children.IndexOf(strip) == buttons.Children.IndexOf(selectNone) + 1,
					"remove title spaces follows the clear selection button");
				var currentBatch = _drawingRenameBatch!;
				var seeded = currentBatch.Rows.ToArray();
				seeded[0] = WithProbeTitle(seeded[0], spaced);
				seeded[1] = WithProbeTitle(seeded[1], "A-　D轴 立面图");
				seeded[2] = WithProbeTitle(seeded[2], spaced) with
				{
					ManualValues = new System.Collections.Generic.Dictionary<string, string> { [titleKey] = manualTitle }
				};
				seeded[3] = WithProbeTitle(seeded[3], "");
				_drawingRenameBatch = currentBatch with { Rows = seeded };
				var search = Find<TextBox>("renameSearch");
				search.Text = "01.pdf";
				await RegionWaitAsync(() => strip.IsEnabled && table.Items.Count == 1, "cleanup is available for the filtered batch");
				RegionCheck(strip.Background is SolidColorBrush fill && fill.Color.R > fill.Color.G && fill.Color.R > fill.Color.B &&
					strip.Foreground is SolidColorBrush ink && ink.Color.R > ink.Color.G && ink.Color.R > ink.Color.B,
					"the title cleanup button uses a red theme background and foreground");
				await VerifyHoverFill(strip, null, expectChange: true, expectRed: true);
				Invoke(strip);
				await RegionWaitAsync(() => !strip.IsEnabled && _drawingRenameBatch!.Rows[0].Value(titleKey) == cleaned,
					"one action removes all spaces and disables itself when no titles need cleanup");
				var updated = _drawingRenameBatch!.Rows;
				var visible = (RenameRowVm)table.Items[0];
				RegionCheck(visible.Fields[titleKey].Value == cleaned && visible.Fields[titleKey].Raw == spaced &&
					visible.NewName == updated[0].NewFileName, "the visible table shows the cleaned display title and proposed filename");
				RegionCheck(updated[0].NewFileName.Contains(cleaned, StringComparison.Ordinal) &&
					updated[1].NewFileName.Contains("A-D轴立面图", StringComparison.Ordinal) &&
					updated[1].Value(titleKey) == "A-D轴立面图", "filenames refresh including the drawing hidden by search");
				var originalTitleField = seeded[0].Fields.Single(field => field.Key == titleKey);
				RegionCheck(updated[0].Fields.Single(field => field.Key == titleKey) == (originalTitleField with { Value = cleaned }) &&
					updated[0].Fields.Where(field => field.Key != titleKey).SequenceEqual(seeded[0].Fields.Where(field => field.Key != titleKey)) &&
					updated[2].Value(titleKey) == manualTitle && updated[2].Fields.SequenceEqual(seeded[2].Fields) &&
					updated[3].Value(titleKey) == "", "OCR raw text, review data, other fields, manual titles, and blank titles are preserved");
				_drawingRenameBatch = currentBatch;
				search.Text = "";
				await RegionWaitAsync(() => table.Items.Count == currentBatch.Rows.Count, "restore the original recognized titles and row list");

				DrawingFolderRow WithProbeTitle(DrawingFolderRow row, string value) => row with
				{
					Fields = row.Fields.Select(field => field.Key == titleKey ? field with { RawText = value, Value = value } : field).ToArray()
				};
			}

			async Task VerifyColumnFilters()
			{
				var currentBatch = _drawingRenameBatch!;
				var originalRows = currentBatch.Rows;
				var changed = originalRows.ToArray();
				changed[0] = changed[0] with { Template = null, ManualTemplate = null,
					PaperId = "A0", PaperName = "A0", ManualValues = new System.Collections.Generic.Dictionary<string, string> { ["revision"] = "F" } };
				changed[1] = changed[1] with { PaperId = "A0", PaperName = "A0", ManualValues = new System.Collections.Generic.Dictionary<string, string> { ["revision"] = "G" } };
				changed[2] = changed[2] with { ManualValues = new System.Collections.Generic.Dictionary<string, string> { ["revision"] = "F" } };
				_drawingRenameBatch = currentBatch with { Rows = changed };
				await SetFilter("paper", "A0");
				RegionCheck(table.Items.Count == 2, "paper filter shows both A0 drawings");
				await SetFilter("revision", "F");
				RegionCheck(table.Items.Count == 1 && ((RenameRowVm)table.Items[0]).Id == changed[0].Id, "paper and revision intersect");
				await SetFilter("template", "");
				RegionCheck(table.Items.Count == 1 && _drawingRenameBatch.Rows.Count == 8 &&
					_drawingRenameBatch.Rows.All(row => row.Included), "filter choices compose without changing batch scope");
				await SetFilter("paper", null);
				await SetFilter("revision", null);
				RegionCheck(table.Items.Count == 1, "template alone selects the unmatched drawing");
				await SetFilter("template", null);
				RegionCheck(table.Items.Count == 8, "clearing the filters restores the full list");
				_drawingRenameBatch = currentBatch;
				var search = Find<TextBox>("renameSearch");
				search.Text = "01.pdf";
				search.Text = "";
				RegionCheck(table.GetSelectedClipboardContent(true).Contains(UiText.L("图幅 / 纸张尺寸")) ||
					table.Columns.OfType<DrawingValueColumn>().Any(column => column.HeaderText == UiText.L("图幅 / 纸张尺寸")),
					"button headers retain their original clipboard title");
			}

			async Task SetFilter(string key, string? value)
			{
				var button = table.Columns.Select(column => column.Header).OfType<Button>()
					.Single(item => Equals(item.Tag, "renameFilter:" + key));
				RegionCheck(button.IsLoaded, "the filter control appears in the actual column header");
				var flyout = (Flyout)button.Flyout;
				bool closed = false;
				flyout.Closed += (_, _) => closed = true;
				flyout.ShowAt(button);
				var panel = (StackPanel)flyout.Content;
				var options = panel.Children.OfType<ListView>().Single();
				var actions = panel.Children.OfType<StackPanel>().Single();
				await RegionWaitAsync(() => panel.IsLoaded && options.Items.Count > 0, "filter opened: " + key);
				if (value != null)
				{
					options.SelectedItems.Clear();
					options.SelectedItems.Add(options.Items.OfType<ListViewItem>()
						.SingleOrDefault(item => ((DrawingRenameColumnFilter.Option)item.Tag).Key == value)
						?? throw new InvalidDataException("Filter " + key + " has no " + value + " option. Values: " +
							string.Join(", ", options.Items.OfType<ListViewItem>().Select(item => ((DrawingRenameColumnFilter.Option)item.Tag).Key))));
				}
				Invoke(actions.Children.OfType<Button>().Single(item =>
					Equals(item.Tag, (value == null ? "renameFilterClear:" : "renameFilterApply:") + key)));
				await RegionWaitAsync(() => closed, "filter closed: " + key);
			}

			async Task VerifySupplementFromFile()
			{
				SelectRenameProbeScheme(schemes, otherSize.Name);
				Invoke(scan);
				await RegionWaitAsync(() => !_drawingRenameBusy && table.Items.Count == 8, "other-size scheme scanned");
				RegionCheck(!read.IsEnabled && _drawingRenameBatch!.Rows.All(row => row.Template == null),
					"a scheme without the scanned paper never falls back to another scheme");
				table.ClearRowAndCellSelection();
				table.SelectedItem = table.Items[0];
				string targetId = ((RenameRowVm)table.Items[0]).Id;
				var button = Find<Button>("renameSupplementPaper");
				var flyout = (Flyout)button.Flyout;
				flyout.ShowAt(button);
				var panel = (StackPanel)flyout.Content;
				var choices = panel.Children.OfType<ComboBox>().ToArray();
				RegionCheck(!choices[0].IsEnabled && choices[0].SelectedItem is string name &&
					name.StartsWith(otherSize.Name, StringComparison.Ordinal), "supplement uses the already selected scheme");
				choices[1].SelectedIndex = 0;
				Invoke(panel.Children.OfType<Button>().Single());
				await RegionWaitAsync(() => _drawingRenameBatch!.Rows.Single(row => row.Id == targetId).Template is { } selected &&
					DrawingTemplates.List().Any(item => item.Id == selected.Id && item.SharedLayout != null), "selected list PDF gained its own layout");
				string projectionId = _drawingRenameBatch!.Rows.Single(row => row.Id == targetId).Template!.Id;
				var scheme = DrawingTemplates.ReadCatalog().Schemes.Single(item => item.Layouts.Any(layout => layout.Template?.Id == projectionId));
				var layout = scheme.Layouts.Single(item => item.Template?.Id == projectionId);
				var assigned = table.Items.OfType<RenameRowVm>().Single(item => item.Id == targetId);
				RegionCheck(assigned.TemplateName == scheme.Name + " · " + layout.Name,
					"the template cell contains the scheme name and the layout name once each");
				RegionCheck(read.IsEnabled && schemes.SelectedItem is DrawingTemplateStore.Scheme selected && selected.Id == scheme.Id &&
					_drawingRenameBatch!.Rows.All(row => row.Template?.Id == projectionId),
					"supplementing the selected legacy scheme rematches the batch and enables reading without confirmation");
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task VerifyRenameTableLayoutAsync(DrawingTableView table, Grid surface, int theme, string directory)
	{
		var color = ((SolidColorBrush)table.Background).Color;
		var panel = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource PanelBg}' />", surface);
		var panelColor = ((SolidColorBrush)panel.Background).Color;
		var expected = theme == 1 ? Windows.UI.Color.FromArgb(255, 232, 234, 238) : panelColor;
		RegionCheck(color == expected && (theme != 1 || color.R < panelColor.R)
			&& ((SolidColorBrush)surface.Background).Color == color, $"table background {color}, expected {expected}, panel {panelColor}");

		var scroller = Visuals(table).OfType<ScrollViewer>().First(view => view.Name == "ScrollViewer");
		var contents = Visuals(scroller).OfType<ScrollContentPresenter>().First(view => view.Name == "ScrollContentPresenter");
		var appWindow = _drawingRenameWindow?.Window?.AppWindow;
		var initialWindow = appWindow?.Size ?? default;
		double scale = table.XamlRoot.RasterizationScale;
		var availableWork = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow!.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
		RegionCheck(initialWindow.Width >= Math.Min(availableWork.Width, (int)(1520 * scale)) - 1, "the default dialog uses the wider size");
		var workspace = (FrameworkElement)_drawingRenameDialog!.Content;
		var messages = Visuals(workspace).OfType<ScrollViewer>().Single(element => Equals(element.Tag, "renameMessagesScroll"));
		var message = Visuals(messages).OfType<TextBlock>().Single(element => Equals(element.Tag, "renameStatus"));
		var primaryButton = Visuals(_drawingRenameDialog!).OfType<Button>().First(button => button.Name == "PrimaryButton");
		var windowRoot = _drawingRenameWindow!.Root;
		var outerScroll = Visuals(_drawingRenameDialog!).OfType<ScrollViewer>().First(element => element.Name == "ContentScrollViewer");
		bool MessageVisible()
		{
			double bottom = messages.TransformToVisual(windowRoot).TransformPoint(default).Y + messages.ActualHeight;
			double contentBottom = outerScroll.TransformToVisual(windowRoot).TransformPoint(default).Y + outerScroll.ViewportHeight;
			double footerTop = primaryButton.TransformToVisual(windowRoot).TransformPoint(default).Y;
			return messages.ActualHeight >= 24 && bottom <= Math.Min(contentBottom, footerTop) + 1;
		}
		await RegionWaitAsync(MessageVisible, "the real OCR completion message fits above the footer");
		string previousMessage = message.Text;
		message.Text = string.Join(Environment.NewLine, Enumerable.Range(1, 18).Select(index => $"Status line {index}"));
		await RegionWaitAsync(() => MessageVisible() && messages.ScrollableHeight > 10, "long messages fit and can scroll");
		messages.ChangeView(null, messages.ScrollableHeight, null, true);
		await RegionWaitAsync(() => messages.VerticalOffset >= messages.ScrollableHeight - 1, "the last status line is reachable");
		await CaptureRenamePreviewProbeAsync(workspace, Path.Combine(directory, "drawing-rename-messages.png"));
		message.Text = previousMessage;
		await RegionWaitAsync(() => MessageVisible() && messages.ScrollableHeight <= 1, "a short message uses a compact row");
		if (appWindow != null && initialWindow.Height >= 740 * scale)
		{
			RegionCheck(contents.ActualHeight >= 10 * table.RowHeight,
				$"the default window has space for at least 10 full rows, viewport {contents.ActualHeight:F1} DIP");
			double initialListHeight = table.ActualHeight;
			double PrimaryBottom() => primaryButton.TransformToVisual(windowRoot).TransformPoint(default).Y + primaryButton.ActualHeight;
			RegionCheck(PrimaryBottom() <= windowRoot.ActualHeight + 1, "the default window shows the footer command");
			var shorter = new Windows.Graphics.SizeInt32(initialWindow.Width, initialWindow.Height - (int)Math.Round(125 * scale));
			appWindow.Resize(shorter);
			await RegionWaitAsync(() => table.ActualHeight < initialListHeight - 60
				&& MessageVisible() && PrimaryBottom() <= windowRoot.ActualHeight + 1, "the table, message and footer fit a shorter window");
			appWindow.Resize(initialWindow);
			await RegionWaitAsync(() => Math.Abs(table.ActualHeight - initialListHeight) < 3, "the table expands when restoring the window height");
			await CaptureRenamePreviewProbeAsync(surface, Path.Combine(directory, "drawing-table-full-height.png"));
		}
		double previous = table.Height;
		double previousWidth = table.Width;
		table.Width = Math.Min(table.ActualWidth, 760);
		table.Height = 165;
		table.UpdateLayout();
		await RegionWaitAsync(() => scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible &&
			scroller.ComputedHorizontalScrollBarVisibility == Visibility.Visible, "both table scrollbars are visible");
		var vertical = Visuals(scroller).OfType<ScrollBar>().First(bar => bar.Name == "VerticalScrollBar");
		var horizontal = Visuals(scroller).OfType<ScrollBar>().First(bar => bar.Name == "HorizontalScrollBar2");
		await RegionWaitAsync(() => vertical.ActualWidth >= 24 && horizontal.ActualHeight >= 24
			&& Grip(vertical, "VerticalThumb")?.ActualWidth >= 17 && Grip(horizontal, "HorizontalThumb")?.ActualHeight >= 17,
			"both scroll tracks and their visible grips use the widened layout");
		var origin = contents.TransformToVisual(scroller).TransformPoint(default);
		var rightBar = vertical.TransformToVisual(scroller).TransformPoint(default);
		var bottomBar = horizontal.TransformToVisual(scroller).TransformPoint(default);
		RegionCheck(origin.X + contents.ActualWidth <= rightBar.X + 1 && origin.Y + contents.ActualHeight <= bottomBar.Y + 1,
			$"table viewport {(origin.X + contents.ActualWidth):0.0},{(origin.Y + contents.ActualHeight):0.0} ends before scrollbars {rightBar.X:0.0},{bottomBar.Y:0.0}");
		await CaptureRenamePreviewProbeAsync(surface, Path.Combine(directory, "drawing-table-scrollbars.png"));
		var pageDown = Visuals(vertical).OfType<RepeatButton>().First(button => button.Name == "VerticalLargeIncrease");
		var pageRight = Visuals(horizontal).OfType<RepeatButton>().First(button => button.Name == "HorizontalLargeIncrease");
		((IInvokeProvider)new RepeatButtonAutomationPeer(pageDown).GetPattern(PatternInterface.Invoke)).Invoke();
		await RegionWaitAsync(() => scroller.VerticalOffset > 1, "the vertical track scrolls the table");
		RegionCheck(horizontal.LargeChange >= 24, $"horizontal page step {horizontal.LargeChange:F1} DIP");
		((IInvokeProvider)new RepeatButtonAutomationPeer(pageRight).GetPattern(PatternInterface.Invoke)).Invoke();
		await RegionWaitAsync(() => table.HorizontalOffset >= Math.Min(24, horizontal.Maximum) - 1, "the horizontal track scrolls the table");
		var pageLeft = Visuals(horizontal).OfType<RepeatButton>().First(button => button.Name == "HorizontalLargeDecrease");
		((IInvokeProvider)new RepeatButtonAutomationPeer(pageLeft).GetPattern(PatternInterface.Invoke)).Invoke();
		await RegionWaitAsync(() => table.HorizontalOffset < 1, "the horizontal scrollbar can return to the first column");
		double maximumOffset = scroller.ScrollableHeight;
		scroller.ChangeView(null, maximumOffset, null, true);
		await RegionWaitAsync(() => Math.Abs(scroller.VerticalOffset - maximumOffset) < 1, "the vertical scrollbar can reach the last row");
		scroller.ChangeView(null, 0, null, true);
		await RegionWaitAsync(() => scroller.VerticalOffset < 1, "the vertical scrollbar can return to the first row");
		table.Height = previous;
		table.Width = previousWidth;
		table.UpdateLayout();

		var cell = Visuals(table).OfType<TableViewCell>().First(element =>
			element.Slot.Row == 0 && element.Column is DrawingValueColumn { FieldKey: "drawingTitle" });
		if (theme == 2)
		{
			table.SelectOnlyRow(0, cell.Slot);
			await RegionWaitAsync(() => cell.Background is SolidColorBrush brush && brush.Color.A == 255,
				"selected drawing row uses an opaque background");

			var firstRow = (TableViewRow)table.ContainerFromItem(table.Items[0]);
			var header = Visuals(firstRow).OfType<TableViewRowHeader>().First();
			var template = Visuals(firstRow).OfType<TextBlock>().First(element => Equals(element.Tag, "renameTemplateChoice:name"));
			var filename = Visuals(firstRow).OfType<Border>().First(element => Equals(element.Tag, "renameFilenamePreview"));
			CheckLightText(((TextBlock)cell.Content).Foreground, cell.Background, "selected title");
			CheckLightText(header.Foreground, header.Background, "selected row number");
			CheckLightText(template.Foreground, cell.Background, "selected template");
			CheckLightText(((TextBlock)filename.Child).Foreground, filename.Background, "filename highlight");
			CheckLightText(table.ValidationForeground(true)!, cell.Background, "selected validation warning");
			await CaptureRenamePreviewProbeAsync(surface, Path.Combine(directory, "drawing-table-selected-row.png"));

			table.ClearRowAndCellSelection();
			typeof(TableView).GetMethod("SelectCells",
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(table, [cell.Slot, false, false]);
			await RegionWaitAsync(() => table.SelectedCellSlots.Contains(cell.Slot)
				&& cell.Background is SolidColorBrush selected && selected.Color.A == 255,
				"cell selection feedback is visible");
			CheckLightText(((TextBlock)cell.Content).Foreground, cell.Background, "selected title cell");
			table.ClearRowAndCellSelection();
			table.SelectOnlyRow(0, cell.Slot);
		}
		var display = (TextBlock)cell.Content;
		var displayed = display.TransformToVisual(cell).TransformPoint(default);
		table.BeginDraft(cell, table.Items[0], (DrawingValueColumn)cell.Column);
		await RegionWaitAsync(() => table.DraftEditor is TextBox { IsLoaded: true }, "title editor is laid out");
		var editor = (TextBox)table.DraftEditor!;
		var editingBorder = Visuals(cell).OfType<Border>().First(part => part.Name == "SelectionBorder");
		RegionCheck(editingBorder.BorderThickness.Equals(new Thickness(1)), "the edit indicator uses a one-DIP outline");
		var content = Visuals(editor).OfType<ScrollViewer>().First(view => view.Name == "ContentElement");
		var editing = content.TransformToVisual(cell).TransformPoint(default);
		RegionCheck(Math.Abs(displayed.X - editing.X) <= 1.0 && Math.Abs(displayed.Y - editing.Y) <= 1.0 &&
			editor.FontSize == display.FontSize && editor.FontFamily.Source == display.FontFamily.Source,
			$"inline text at {displayed.X:0.0},{displayed.Y:0.0} and editor at {editing.X:0.0},{editing.Y:0.0}");
		if (theme == 2)
		{
			var editorBackground = Visuals(editor).OfType<Border>().FirstOrDefault(part => part.Name == "BorderElement")?.Background ?? editor.Background;
			CheckLightText(editor.Foreground, editorBackground, "inline text editor", cell.Background);
		}
		await CaptureRenamePreviewProbeAsync(surface, Path.Combine(directory, "drawing-table-editor.png"));
		RegionCheck(table.HandleEditingKey(Windows.System.VirtualKey.Escape), "Escape leaves inline title editing");

		static Border? Grip(ScrollBar bar, string thumbName) => Visuals(bar).OfType<Thumb>()
			.Where(thumb => thumb.Name == thumbName && thumb.Visibility == Visibility.Visible && thumb.Opacity == 1)
			.SelectMany(Visuals).OfType<Border>().FirstOrDefault(part => part.Name == "WideScrollGrip");

		static void CheckLightText(Brush foreground, Brush background, string label, Brush? backdrop = null)
		{
			var text = ((SolidColorBrush)foreground).Color;
			var fill = ((SolidColorBrush)background).Color;
			if (fill.A < 255 && backdrop is SolidColorBrush bottom)
			{
				byte Blend(byte top, byte under) => (byte)Math.Round((top * fill.A + under * (255 - fill.A)) / 255.0);
				fill = Windows.UI.Color.FromArgb(255, Blend(fill.R, bottom.Color.R),
					Blend(fill.G, bottom.Color.G), Blend(fill.B, bottom.Color.B));
			}
			double textLevel = Luminance(text);
			double fillLevel = Luminance(fill);
			double contrast = (textLevel + 0.05) / (fillLevel + 0.05);
			RegionCheck(contrast >= 4.5, $"{label}: light text {text} on {fill}, contrast {contrast:F2}");
		}

		static double Luminance(Windows.UI.Color color) =>
			0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

		static double Linear(byte channel)
		{
			double value = channel / 255.0;
			return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
		}
	}

	private static async Task CaptureRenamePreviewProbeAsync(UIElement surface, string path)
	{
		try
		{
			var frame = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
			await frame.RenderAsync(surface);
			var pixels = await frame.GetPixelsAsync();
			using var file = File.Open(path, FileMode.Create, FileAccess.ReadWrite);
			using var stream = file.AsRandomAccessStream();
			var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
			encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
				Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)frame.PixelWidth, (uint)frame.PixelHeight,
				96, 96, pixels.ToArray());
			await encoder.FlushAsync();
		}
		catch (Exception error)
		{
			Logger.Warn("[DRAWING-PREVIEW-PROBE] " + error.Message);
		}
	}

	private static void SelectRenameProbeScheme(ComboBox picker, string name) =>
		picker.SelectedItem = picker.Items.OfType<DrawingTemplateStore.Scheme>()
			.Single(scheme => scheme.Name == name && !scheme.Shared);

	private static void Invoke(Button button) =>
		((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

	private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

	private static System.Collections.Generic.IEnumerable<DependencyObject> Visuals(DependencyObject root)
	{
		yield return root;
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
			foreach (DependencyObject descendant in Visuals(VisualTreeHelper.GetChild(root, i)))
				yield return descendant;
	}
}
