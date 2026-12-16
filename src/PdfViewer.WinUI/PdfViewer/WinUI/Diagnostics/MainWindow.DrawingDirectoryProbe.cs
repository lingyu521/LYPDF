using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services.Drawings;
using PdfViewer.WinUI.Dialogs;
using WinUI.TableView;
using Windows.Foundation;
using Windows.Graphics;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunDrawingDirectoryProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "drawing-directory.json");
		string source = Path.Combine(directory, "directory-source.pdf");
		string edited = Path.Combine(directory, "directory-output-copy.pdf");
		string output = Path.Combine(directory, "drawing-index.csv");
		string preferences = Path.Combine(directory, "directory-preferences.json");
		List<string> steps = [];
		try
		{
			byte[] originalHash = SHA256.HashData(File.ReadAllBytes(source));
			File.Copy(source, edited);
			var originalLabels = new[] { "1", "2", "保留-A3", "4", "5", "6" };
			RegionCheck(PdfPageLabels.WritePageLabels(edited, originalLabels.Select((label, index) =>
				new PageLabelRule { PageIndex = index, Prefix = label }).ToList(), 6), "seed a custom label in the editable test copy");
			byte[] beforeSave = SHA256.HashData(File.ReadAllBytes(edited));
			_drawingTemplateProbeDirectory = Path.Combine(directory, "templates");
			var store = DrawingTemplates;
			var imported = store.ImportWithSelection(File.ReadAllBytes(Path.Combine(directory, "cross-app-qa.catalog.json")));
			ApplyThemeSelection(3);
			RegionCheck(await OpenPdfAsync(edited) && _doc!.PageCount == 6 && _doc.GetPageRotation(3) == 1,
				"open the mixed A0, A1, A3 and sideways-page source");
			DrawingPagePreview? preview = null;
			Task workflow = ShowDrawingSetDirectoryAsync(preferences, output, created => preview = created);
			await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded == true && preview != null, "directory dialog opens with a preview pane");
			var dialog = _bookmarkDialog!;
			var picker = Control<ComboBox>("drawingDirectoryScheme");
			var strategy = Control<ComboBox>("drawingDirectoryStrategy");
			var parallel = Control<CheckBox>("drawingDirectoryParallelOcr");
			var threads = Control<ComboBox>("drawingDirectoryOcrThreads");
			var match = Control<Button>("drawingDirectoryMatch");
			var read = Control<Button>("drawingReadDirectory");
			var stop = Control<Button>("drawingStopDirectory");
			var strip = Control<Button>("drawingDirectoryStripTitleSpaces");
			var supplement = Control<Button>("drawingDirectorySupplementPaper");
			var table = Control<DrawingTableView>("drawingDirectoryRows");
			var status = Control<TextBlock>("drawingDirectoryStatus");
			var image = Control<Image>("drawingDirectoryPreviewImage");
			var caption = Control<TextBlock>("drawingDirectoryPreviewFilename");
			var previewSurface = Control<Border>("drawingDirectoryPreview");
			RegionCheck(threads.Items.Cast<int>().SequenceEqual([2, 4, 8]) && !read.IsEnabled && !supplement.IsEnabled,
				"OCR controls offer 2, 4 and 8 workers before matching any pages");
			picker.SelectedItem = picker.Items.OfType<DrawingTemplateStore.Scheme>().Single(item => item.Id == imported.SchemeId);
			strategy.SelectedIndex = (int)OcrStrategy.NativeOnly;
			RegionCheck(!parallel.IsEnabled && !threads.IsEnabled, "only-native reading disables the parallel OCR controls");
			InvokeRegionButton(match);
			var items = (IList<DrawingSetDirectoryRow>)table.ItemsSource;
			await RegionWaitAsync(() => read.IsEnabled && items.Count == 6, "match within the selected scheme");
			RegionCheck(items[2].Definition == null && items[3].Definition == null, "A3 and the sideways page begin unmatched");
			InvokeRegionButton(read);
			await RegionWaitAsync(() => read.IsEnabled && !stop.IsEnabled && items[0].HasRead && items[1].HasRead,
				"native reading fills the matched pages");
			RegionCheck(Value(items[0], "drawingTitle") == "Long Plan" && Value(items[1], "drawingTitle") == "Short Plan",
				"the fixture contains known names with whitespace");
			var titleColumn = table.Columns.OfType<DrawingValueColumn>().Single(column =>
				column.FieldKey == "drawingTitle" && column.CanEdit?.Invoke(items[1]) == true);
			table.ApplyCellEdits?.Invoke([new DrawingTableView.CellEdit(items[1], titleColumn, "Manual Title")]);
			await RegionWaitAsync(() => Visuals(table).OfType<TableViewCell>().Any(cell => cell.Column == titleColumn &&
				cell.Content is TextBlock { Text: "Manual Title", ActualWidth: > 0, IsTextTrimmed: false }),
				"the edited title fits its content-sized column");
			InvokeRegionButton(strip);
			await RegionWaitAsync(() => Value(items[0], "drawingTitle") == "LongPlan", "strip whitespace from recognized titles");
			RegionCheck(Value(items[1], "drawingTitle") == "Manual Title" &&
				items[0].Original.Fields.Single(field => field.Key == "drawingTitle").RawText.Contains("Long Plan"),
				"the cleanup retains manually edited and original evidence text");
			steps.Add("cleaned recognized titles and retained manual edits");

			Select(items[2]);
			await RegionWaitAsync(() => caption.Text == UiText.LF($"第 {3} 页") && image.Source is WriteableBitmap && supplement.IsEnabled,
				"selection previews an unmatched page before a layout is added");
			RegionCheck(preview!.ZoomAt(new Point(40, 60), 120), "the drawing preview accepts anchored wheel zoom");
			var splitter = Control<DrawingPreviewSplitter>("drawingDirectoryPreviewSplitter");
			double oldWidth = previewSurface.ActualWidth;
			splitter.ResizeBy(-36);
			await RegionWaitAsync(() => previewSurface.ActualWidth > oldWidth + 10, "the preview splitter widens the preview without changing pages");

			var flyout = (Flyout)supplement.Flyout;
			flyout.ShowAt(supplement);
			var copyFrom = (ComboBox)((StackPanel)flyout.Content).Children[2];
			await RegionWaitAsync(() => copyFrom.IsLoaded && copyFrom.IsEnabled, "add the selected A3 using coordinates from the current scheme");
			copyFrom.SelectedItem = copyFrom.Items.Cast<string>().First(item => item.StartsWith("A1", StringComparison.Ordinal));
			var apply = (Button)((StackPanel)flyout.Content).Children[4];
			InvokeRegionButton(apply);
			await RegionWaitAsync(() => items[2].Definition != null && items[2].Assignment.Paper.PaperId == "A3", "adding a layout rematches the selected page");
			RegionCheck(Value(items[0], "drawingTitle") == "LongPlan" && Value(items[1], "drawingTitle") == "Manual Title",
				"supplement preserves data and corrections from existing layouts");
			await RereadAsync(items[2]);
			RegionCheck(Value(items[2], "drawingNumber") == "D-A3" && Value(items[2], "drawingTitle") == "Small Plan",
				"the copied A3 coordinates read the expected fields");
			steps.Add("added the A3 layout, retained earlier edits and reread just that page");

			Select(items[3]);
			var rotate = Control<Button>("drawingDirectoryPreviewLeft");
			await RegionWaitAsync(() => rotate.IsEnabled && caption.Text == UiText.LF($"第 {4} 页"), "select sideways page for correction");
			InvokeRegionButton(rotate);
			await RegionWaitAsync(() => items[3].Assignment.Paper.ReadRotationQuarterTurns == 3 && items[3].Definition != null,
				"preview rotation corrects orientation and rematches A0");
			await RereadAsync(items[3]);
			RegionCheck(Value(items[3], "drawingNumber") == "D-A0" && _doc!.GetPageRotation(3) == 1,
				"rotated recognition reads the corrected drawing while keeping the PDF page rotation");
			steps.Add("preview rotation and recognition use the same orientation");

			var csvButton = Control<Button>("drawingDirectoryExportCsv");
			InvokeRegionButton(csvButton);
			await RegionWaitAsync(() => File.Exists(output) && status.Text.StartsWith(UiText.L("已导出目录；人工修订值仅用于本次结果。")), "export a CSV from the actual directory dialog");
			string csv = File.ReadAllText(output);
			RegionCheck(csv.Contains("LongPlan") && csv.Contains("Manual Title") && csv.Contains("D-A3"), "CSV keeps the verified cleaned and manual values");

			var chosen = items.Take(2).ToArray();
			RegionCheck(chosen.All(row => row.Included), "available rows start checked and a correction does not clear the check");
			InvokeRegionButton(Control<Button>("drawingDirectorySelectNone"));
			await RegionWaitAsync(() => !dialog.IsPrimaryButtonEnabled && !dialog.IsSecondaryButtonEnabled &&
				items.All(row => !row.Included) && csvButton.IsEnabled, "clear the output checkboxes without disabling CSV");
			foreach (var row in chosen)
				row.Included = true;
			await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && dialog.IsSecondaryButtonEnabled,
				"both name commands use the checked pages");

			var bookmarkPopup = await OpenOutputAsync("PrimaryButton");
			var bookmarkComposer = FindOutput<DrawingBookmarkComposer>(bookmarkPopup, "drawingDirectoryNameComposer");
			RegionCheck(bookmarkComposer.SelectedSeparator == "_" &&
				FindOutput<TextBlock>(bookmarkPopup, "drawingNamePreview").Text.EndsWith("D-A0_B_LongPlan", StringComparison.Ordinal),
				"the default bookmark preview retains the hyphen within the drawing number");
			await CaptureDialogAsync(bookmarkPopup, Path.Combine(directory, "drawing-directory-bookmark-composer.png"));
			bookmarkComposer.RemoveField("revision");
			var expectedBookmarks = new[] { (0, "D-A0_LongPlan"), (1, "D-A1_Manual Title") };
			InvokeRegionButton(FindOutput<Button>(bookmarkPopup, "drawingDirectoryNameApply"));
			await RegionWaitAsync(() => _bookmarks.Select(item => (item.Page, item.Title)).SequenceEqual(expectedBookmarks),
				"generate bookmarks using cleaned and corrected table values");

			bookmarkPopup = await OpenOutputAsync("PrimaryButton");
			FindOutput<DrawingBookmarkComposer>(bookmarkPopup, "drawingDirectoryNameComposer").RemoveField("revision");
			InvokeRegionButton(FindOutput<Button>(bookmarkPopup, "drawingDirectoryNameApply"));
			await RegionWaitAsync(() => status.Text == UiText.L("所选页面已有相同书签。") && _bookmarks.Count == 2,
				"the same batch cannot duplicate existing bookmarks");

			var labelPopup = await OpenOutputAsync("SecondaryButton");
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingPartsClear"));
			RegionCheck(!FindOutput<Button>(labelPopup, "drawingDirectoryNameApply").IsEnabled, "an empty combination cannot write labels");
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingAddToken:page"));
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingAddToken:drawingTitle"));
			await RegionWaitAsync(() => FindOutput<TextBlock>(labelPopup, "drawingNamePreview").Text.EndsWith("1_LongPlan", StringComparison.Ordinal),
				"label preview follows the selected field order and reviewed title");
			await CaptureDialogAsync(labelPopup, Path.Combine(directory, "drawing-directory-label-composer.png"));
			var titleSlot = FindOutput<ToggleButton>(labelPopup, "drawingPart:1");
			titleSlot.Focus(FocusState.Keyboard);
			((IToggleProvider)new ToggleButtonAutomationPeer(titleSlot).GetPattern(PatternInterface.Toggle)).Toggle();
			RegionCheck(ReferenceEquals(titleSlot, FindOutput<ToggleButton>(labelPopup, "drawingPart:1")) &&
				titleSlot.FocusState != FocusState.Unfocused && titleSlot.IsChecked == true, "keep the selected field and keyboard focus");
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingPartLeft"));
			await RegionWaitAsync(() => FindOutput<TextBlock>(labelPopup, "drawingNamePreview").Text.EndsWith("LongPlan_1", StringComparison.Ordinal),
				"moving a field updates the name immediately");
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingPartRight"));
			await RegionWaitAsync(() => FindOutput<TextBlock>(labelPopup, "drawingNamePreview").Text.EndsWith("1_LongPlan", StringComparison.Ordinal),
				"restoring the field order also restores the name");
			InvokeRegionButton(FindOutput<Button>(labelPopup, "drawingDirectoryNameApply"));
			string[] expectedLabels = ["1_LongPlan", "2_Manual Title", .. originalLabels.Skip(2)];
			await RegionWaitAsync(() => csvButton.IsEnabled && Labels().SequenceEqual(expectedLabels),
				"labels update only the checked physical pages and the same dialog remains usable");
			await RegionWaitAsync(() => _bookmarks.Select(item => (item.Page, item.Title)).SequenceEqual(expectedBookmarks),
				"label updates preserve previous unsaved bookmarks");
			RegionCheck(beforeSave.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(edited))),
				"PDF output commands stay in the active session until Save");
			steps.Add("CSV, bookmarks and page labels use the same reviewed rows, preserve unrelated labels and avoid duplicate bookmarks");

			strategy.SelectedIndex = (int)OcrStrategy.PreferNative;
			parallel.IsChecked = false;
			double serialMs = await ReadAllAsync("read with a single OCR worker");
			var serialValues = items.SelectMany(row => row.Current.Fields.Select(field => (row.Page, field.Key, field.Value))).ToArray();
			parallel.IsChecked = true;
			threads.SelectedItem = 4;
			double parallelMs = await ReadAllAsync("read with four OCR workers");
			string workers = UiText.LF($"OCR 并行工作器 {4}/{4}。");
			RegionCheck(status.Text.Contains(workers) && serialValues.SequenceEqual(items.SelectMany(row =>
				row.Current.Fields.Select(field => (row.Page, field.Key, field.Value)))), "four active workers keep the serial field values and order");
			steps.Add("one and four OCR workers agree in original page order");

			RegionCheck(await _gate.WaitAsync(TimeSpan.FromSeconds(20)), "hold the native gate to test a queued read cancellation");
			try
			{
				InvokeRegionButton(read);
				await RegionWaitAsync(() => stop.IsEnabled, "queued read can be stopped");
				InvokeRegionButton(stop);
				await RegionWaitAsync(() => read.IsEnabled && !stop.IsEnabled, "cancellation clears the busy state before the gate is released");
			}
			finally { _gate.Release(); }
			RegionCheck(serialValues.SequenceEqual(items.SelectMany(row => row.Current.Fields.Select(field => (row.Page, field.Key, field.Value)))),
				"cancellation retains the latest results");

			await CaptureDialogAsync(dialog, Path.Combine(directory, "drawing-directory.png"));
			double scale = RootGrid.XamlRoot.RasterizationScale;
			AppWindow.Resize(new SizeInt32((int)(790 * scale), (int)(680 * scale)));
			await RegionWaitAsync(() => RootGrid.XamlRoot.Size.Width < 800 && previewSurface.ActualWidth >= 136 &&
				Visuals(dialog).OfType<Button>().Any(button => button.Name == "SecondaryButton" && button.ActualHeight > 20),
				"the preview and export action fit in a smaller window");
			var scroller = Visuals(table).OfType<ScrollViewer>().First();
			var scrollbar = Visuals(scroller).OfType<ScrollBar>().First(bar => bar.Name == "HorizontalScrollBar2");
			await RegionWaitAsync(() => scroller.ComputedHorizontalScrollBarVisibility == Visibility.Visible &&
				scrollbar.Visibility == Visibility.Visible && scrollbar.ActualHeight >= 24 && scrollbar.Maximum > 1,
				"the compact directory shows a wide horizontal scrollbar for overflowing columns");
			RegionCheck(table.Columns.Last().Width.IsStar && table.Columns.Take(table.Columns.Count - 1).All(column => column.Width.IsAbsolute),
				"only the final validation column stretches to fill the available space");
			await CaptureDialogAsync(dialog, Path.Combine(directory, "drawing-directory-compact-left.png"));
			table.ReleaseViewportPreservation(); // A pointer press on the track also releases the previous edit's scroll hold.
			var pageRight = Visuals(scrollbar).OfType<RepeatButton>().First(button => button.Name == "HorizontalLargeIncrease");
			var advance = (IInvokeProvider)new RepeatButtonAutomationPeer(pageRight).GetPattern(PatternInterface.Invoke);
			double before = table.HorizontalOffset;
			advance.Invoke();
			await RegionWaitAsync(() => table.HorizontalOffset > before, "the horizontal track reveals additional fields");
			int settled = 0;
			await RegionWaitAsync(() =>
			{
				if (table.HorizontalOffset >= scrollbar.Maximum - 1)
					return ++settled >= 6;

				settled = 0;
				advance.Invoke();
				return false;
			}, "reach the end of the scrollbar after the resized layout settles");
			var lastColumn = table.Columns.Last();
			await CaptureDialogAsync(dialog, Path.Combine(directory, "drawing-directory-compact.png"));
			var lastHeader = Visuals(table).OfType<TableViewColumnHeader>().First(item => item.Column == lastColumn);
			var lastCell = Visuals(table).OfType<TableViewCell>().First(item => item.Column == lastColumn && item.Slot.Row == 0);
			double headerX = lastHeader.TransformToVisual(table).TransformPoint(default).X;
			double cellX = lastCell.TransformToVisual(table).TransformPoint(default).X;
			RegionCheck(table.HorizontalOffset >= scrollbar.Maximum - 1 && Math.Abs(headerX - cellX) <= 2 &&
				headerX >= 0 && cellX + lastCell.ActualWidth <= table.ActualWidth + 1,
				$"the scroll track reaches the aligned final column (header {headerX:F2}, cell {cellX:F2}, right {cellX + lastCell.ActualWidth:F2}, " +
				$"table {table.ActualWidth:F2}, offset {table.HorizontalOffset:F2}/{scrollbar.Maximum:F2}, native {scroller.HorizontalOffset:F2})");
			steps.Add("the compact table shows a horizontal track and keeps the final heading aligned with its cells");
			dialog.Hide();
			await workflow;
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Labels().SequenceEqual(originalLabels), "undo the whole generated label batch");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && _bookmarks.Count == 0, "undo the whole generated bookmark batch");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && _bookmarks.Count == 2, "redo the generated bookmarks");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Labels().SequenceEqual(expectedLabels), "redo the generated labels");
			RegionCheck(await SaveCurrentPdfAsync(), "save reviewed labels and bookmarks to the test copy");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(edited), "reopen the actual saved copy");
			await LoadBookmarksForDocAsync();
			RegionCheck(Labels().SequenceEqual(expectedLabels) && _doc.GetPageRotation(3) == 1 &&
				_bookmarks.Select(item => (item.Page, item.Title)).SequenceEqual(expectedBookmarks),
				"both outputs round-trip through PDF with page order and rotation retained");
			RegionCheck(originalHash.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "directory operations leave the input PDF bytes intact");
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Steps = steps, PdfPages = items.Count,
				SerialMs = serialMs, ParallelMs = parallelMs, ParallelWorkers = 4, ComparedFields = serialValues.Length,
				CsvExport = true, CancelKeepsPriorResults = true, OriginalPdfUnchanged = true,
				HorizontalScrollbar = true, BookmarksAndPageLabelsRoundTrip = true }));
			Environment.Exit(0);

			string[] Labels() => Enumerable.Range(0, _doc.PageCount).Select(_doc.GetPageLabel).ToArray();

			T Control<T>(string tag) where T : FrameworkElement => Visuals((FrameworkElement)dialog.Content).OfType<T>()
				.First(element => Equals(element.Tag, tag));

			async Task<FrameworkElement> OpenOutputAsync(string button)
			{
				await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, button);
				await RegionWaitAsync(() => FindDrawingDirectoryNameOutput() != null, "open the requested field combination");
				return FindDrawingDirectoryNameOutput()!;
			}

			void Select(DrawingSetDirectoryRow row)
			{
				table.DeselectAll();
				table.CurrentCellSlot = null;
				table.SelectedItem = row;
				table.ScrollIntoView(row);
			}

			async Task RereadAsync(DrawingSetDirectoryRow row)
			{
				Select(row);
				await RegionWaitAsync(() => table.ContainerFromItem(row) is FrameworkElement, "the selected row can open its context menu");
				var anchor = (FrameworkElement)table.ContainerFromItem(row);
				var method = typeof(DrawingTableView).GetMethod("ContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
				var menu = (MenuFlyout)method.Invoke(table, [row, anchor, null])!;
				menu.ShowAt(anchor);
				var action = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Name == "DirectoryRereadRow");
				await RegionWaitAsync(() => action.IsLoaded && action.IsEnabled, "single-page reread is available from the context menu");
				((IInvokeProvider)new MenuFlyoutItemAutomationPeer(action).GetPattern(PatternInterface.Invoke)).Invoke();
				await RegionWaitAsync(() => row.HasRead && read.IsEnabled && !stop.IsEnabled, "read the chosen page from its context menu");
			}

			async Task<double> ReadAllAsync(string reason)
			{
				var watch = Stopwatch.StartNew();
				InvokeRegionButton(read);
				await RegionWaitAsync(() => stop.IsEnabled, reason + " starts");
				await WaitForZoomProbeAsync(() => read.IsEnabled && !stop.IsEnabled && items.All(row => row.HasRead), reason + " completes", 60);
				return watch.Elapsed.TotalMilliseconds;
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Steps = steps, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static string Value(DrawingSetDirectoryRow row, string key) => row.Current.Fields.Single(field => field.Key == key).Value;
		static T FindOutput<T>(FrameworkElement popup, string tag) where T : FrameworkElement =>
			Visuals(popup).OfType<T>().First(element => Equals(element.Tag, tag));
	}

	private FrameworkElement? FindDrawingDirectoryNameOutput() =>
		VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Where(popup => popup.IsOpen && popup.Child != null)
			.SelectMany(popup => Visuals(popup.Child)).OfType<FrameworkElement>()
			.FirstOrDefault(element => Equals(element.Tag, "drawingDirectoryNameOutput"));
}
