using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using WinRT.Interop;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAssemblyPreviewProbeAsync(string directory)
	{
		directory = Path.GetFullPath(directory);
		string proof = Path.Combine(directory, "assembly-preview.json");
		try
		{
			foreach (var tab in _book.Sessions.ToArray())
				await CloseSessionAsync(tab, activateAfter: true);
			string source = Path.Combine(directory, "三页源图.pdf");
			string other = Path.Combine(directory, "另一张图.pdf");
			PdfBlankDocument.WriteNew(source, 620, 810, 3);
			using (await PdfiumGate.EnterAsync())
			{
				using var bytes = new MemoryStream();
				using (var document = new PdfDocument(source))
				{
					document.SetPageRotation(1, 1);
					RegionCheck(PdfiumSave.SaveTo(document.DocPtr, bytes).ok, "fixture native page rotation");
				}
				AtomicFile.Write(source, bytes.ToArray());
			}
			var labels = new[] { "A-1", "A-2", "A-3" };
			RegionCheck(PdfPageLabels.WritePageLabels(source, [new PageLabelRule { PageIndex = 0, Prefix = "A-", Style = "D" }], 3),
				"fixture has sequential page labels");
			PdfBlankDocument.WriteNew(other, 450, 550, 1);
			var extra = Enumerable.Range(1, 10).Select(i => Path.Combine(directory, $"追加-{i}.pdf")).ToArray();
			foreach (string path in extra)
				File.Copy(other, path);
			byte[] before = File.ReadAllBytes(source);
			var reservedHeights = new List<double>();
			var dialogWidths = new List<double>();
			var outputNameWidths = new List<double>();
			foreach (bool raster in new[] { false, true })
				await VerifyMergeAsync(raster);
			RegionCheck(before.SequenceEqual(File.ReadAllBytes(source)), "both exports leave the source unchanged");
			await VerifySplitNamesAsync();

			string invalidSource = Path.Combine(directory, "损坏的源文件.pdf");
			string signedSource = Path.Combine(directory, "证书签名源文件.pdf");
			File.WriteAllText(invalidSource, "not a PDF");
			var failureWarnings = new List<string>
			{
				await VerifyFailureAsync(invalidSource, split: false, raster: false, replaceExisting: false)
			};
			if (File.Exists(signedSource))
			{
				failureWarnings.Add(await VerifyFailureAsync(signedSource, split: false, raster: false, replaceExisting: true));
				failureWarnings.Add(await VerifyFailureAsync(signedSource, split: false, raster: true, replaceExisting: false));
				failureWarnings.Add(await VerifyFailureAsync(signedSource, split: true, raster: false, replaceExisting: false));
			}

			RegionCheck(await OpenPdfAsync(source), "open the page label fixture");
			SelectPanelTab(0);
			var session = _s;
			await RegionWaitAsync(() => session.BookmarkReadOperations == 0, "read initial bookmarks");
			var annotation = new AnnotSpec { Type = "rect", Pts = [new PdfPoint(40, 40), new PdfPoint(100, 80)] };
			CommitSpec(annotation);
			ApplyBookmarkEdit(() => { _bookmarks.Add(new BmItem { Title = "测试书签", Page = 0 }); return true; }, "test");
			RestoreThumbnailSelection(session, [0, 2]);
			await RenameAsync("屋面-修订");
			var expected = new[] { "A-1", "屋面-修订", "A-3" };
			RegionCheck(_thumbs.Select(item => item.Label).SequenceEqual(expected) && before.SequenceEqual(File.ReadAllBytes(source)),
				"right-click renames only its target and leaves the disk copy untouched");
			await session.Undo.UndoAsync();
			RegionCheck(Enumerable.Range(0, 3).Select(_doc.GetPageLabel).SequenceEqual(labels), "undo label change");
			await session.Undo.RedoAsync();
			RegionCheck(await SaveCurrentPdfAsync(), "save renamed label");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(source);
				RegionCheck(Enumerable.Range(0, 3).Select(saved.GetPageLabel).SequenceEqual(expected) &&
					saved.GetBookmarksTree().Any(item => item.Title == "测试书签") &&
					AnnotPdfReader.Read(saved).Values.SelectMany(items => items).Any(item => item.Id == annotation.Id),
					"on-disk labels, pending annotations and bookmarks survive save");
			}
			await RenameAsync("");
			RegionCheck(_doc.GetPageLabel(1) == "2", "empty label restores the physical page number");
			await session.Undo.UndoAsync();
			RegionCheck(_doc.GetPageLabel(1) == expected[1], "undo reset");
			await VerifyGridIconsAsync();
			await CloseSessionAsync(session, activateAfter: true);

			File.WriteAllText(proof, JsonSerializer.Serialize(new
			{
				Passed = true, DefaultRowBudget = 10, MeasuredListHeights = reservedHeights,
				DialogWidths = dialogWidths, OutputNameWidths = outputNameWidths,
				CancelThenRetry = true, KeepOrReplaceExistingOutput = true,
				LocalScroll = true, Resize = true, VisibleStatus = true, PageCountAndMixedRotationColumns = true,
				FullSourceMerge = true, Preview = true, Reorder = true,
				VectorAndRasterRotations = true, OriginalPreserved = true, RightClickLabel = true,
				UndoRedoAndSave = true, PendingAnnotationsAndBookmarks = true, FailureWarnings = failureWarnings,
				PageLabelOnlyFileNames = true, LiteralLabelsAndCollisions = true, OtherSplitModesKeepPrefix = true,
				AssemblyPrimaryActionAccented = true, EnterRequiresActionFocus = true,
				GridAndSnapStatusIconsInThreeThemes = true
			}));
			Environment.Exit(0);

			async Task VerifyMergeAsync(bool raster)
			{
				Task merge = ShowAssemblyDialogAsync(split: false);
				await RegionWaitAsync(() => _assemblyDialog?.IsLoaded == true, "open merge dialog");
				var dialog = _assemblyDialog!;
				VerifyPrimaryAction(dialog);
				var list = Control<ListView>("assemblyTableList");
				var header = Control<Grid>("assemblyTableHeader");
				var image = Control<Image>("assemblyPreviewImage");
				var position = Control<TextBlock>("assemblyPreviewPosition");
				await RegionWaitAsync(() => list.ActualHeight >= 33 && list.ActualHeight <= 341 &&
					Math.Abs(list.Height - list.ActualHeight) <= 1, "empty list viewport arranged");
				await Task.Delay(250);
				double reservedHeight = list.ActualHeight;
				reservedHeights.Add(reservedHeight);
				var surface = MovableDialog.Ensure(dialog).Surface!;
				var outputName = Control<TextBox>("assemblyOutputName");
				var outputFolder = Control<TextBox>("assemblyOutputFolder");
				dialogWidths.Add(surface.ActualWidth);
				outputNameWidths.Add(outputName.ActualWidth);
				RegionCheck(surface.ActualWidth + 2 >= Math.Clamp(RootGrid.XamlRoot.Size.Width - 96, 560, 1060) &&
					outputName.ActualWidth > outputFolder.ActualWidth * 1.18,
					$"wider merge dialog and filename field ({surface.ActualWidth:0}, {outputName.ActualWidth:0}, {outputFolder.ActualWidth:0})");
				RegionCheck(header.Children.OfType<TextBlock>().Select(text => text.Text).SequenceEqual(
					["#", UiText.L("文件名"), UiText.L("页数"), UiText.L("文档旋转角度")]), "merge columns show page count and effective rotation");
				var status = Control<TextBlock>("assemblyStatus");
				await CaptureDialogAsync(dialog, Path.Combine(directory, raster ? "assembly-raster.png" : "assembly-vector.png"));
				RegionCheck(StatusVisible(surface),
					$"status is visible when the dialog opens (height={status.ActualHeight}, dialog={surface.ActualHeight})");
				_assemblyDropReceiver!([source]);
				await RegionWaitAsync(() => image.Source != null && position.Text == "1 / 3", "first file displays its first page");
				RegionCheck(Math.Abs(list.ActualHeight - reservedHeight) <= 1, "a single file keeps the reserved height");
				_assemblyDropReceiver!([other, .. extra]);
				await RegionWaitAsync(() => list.Items.Count == 12 && ScrollViewer.GetVerticalScrollBarVisibility(list) == ScrollBarVisibility.Auto,
					"overflow stays inside the list");

				if (!raster)
				{
					var size = MovableDialog.Ensure(dialog);
					RegionCheck(size.Surface != null, "dialog has a resizing surface");
					double previousHeight = list.ActualHeight;
					size.BeginResize(new Point(0, 0), MovableDialog.ResizeEdges.Bottom);
					size.Move(new Point(0, -120));
					size.End();
					await Task.Delay(250);
					RegionCheck(list.ActualHeight < previousHeight - 24,
						$"list adapts to resizing (before {previousHeight:0.0}, after {list.ActualHeight:0.0}, dialog {size.Surface!.ActualHeight:0.0})");
					RegionCheck(Control<Button>("assemblyPreviewRight").ActualHeight > 0 && outputName.ActualHeight > 0 && StatusVisible(size.Surface) &&
						outputName.TransformToVisual(size.Surface).TransformPoint(default).Y + outputName.ActualHeight <= size.Surface.ActualHeight,
						"preview and output controls remain inside the dialog");
				}

				var rows = (ObservableCollection<AssemblyRow>)list.ItemsSource;
				foreach (var row in rows.Skip(2).ToArray())
					rows.Remove(row);
				await RegionWaitAsync(() => list.ContainerFromIndex(0) is DependencyObject item &&
					!TypographyVisuals(item).OfType<TextBox>().Any(box => Equals(box.Tag, "assemblyRowRange")) &&
					TypographyVisuals(item).OfType<TextBlock>().Any(c => Equals(c.Tag, "assemblyRowPageCount") && c.Text == "3") &&
					TypographyVisuals(item).OfType<TextBlock>().Any(c => Equals(c.Tag, "assemblyRowDocumentRotation") && c.Text == UiText.L("混合")) &&
					rows[0].DocumentRotationDetails == "0° / 90°" && rows[1].DocumentRotationDisplay == "0°",
					"rows show metadata for each file, including mixed PDF rotations");
				var next = Control<Button>("assemblyPreviewNext");
				InvokeRegionButton(next);
				await RegionWaitAsync(() => position.Text == "2 / 3", "preview moves to the second physical page");
				InvokeRegionButton(next);
				await RegionWaitAsync(() => image.Source != null && position.Text == "3 / 3", "preview reaches the third physical page");
				InvokeRegionButton(Control<Button>("assemblyPreviewRight"));
				await RegionWaitAsync(() => rows[0].PageRotations.GetValueOrDefault(2) == 1, "rotate the previewed page");
				Control<CheckBox>("assemblyPreviewRotateFile").IsChecked = true;
				InvokeRegionButton(Control<Button>("assemblyPreviewRight"));
				await RegionWaitAsync(() => rows[0].Rotation == 1 && rows[0].DocumentRotationDetails == "90° / 180°",
					"rotate the whole selected file and update the summary");
				InvokeRegionButton(Control<Button>("assemblyMoveDown"));
				await RegionWaitAsync(() => rows[1].Path == source && rows[1].Rotation == 1 &&
					rows[1].PageRotations.GetValueOrDefault(2) == 1 && rows[1].PageCountDisplay == "3", "reorder keeps metadata and page rotations");
				// Switching the selected file must replace a pending or previously displayed preview.
				list.SelectedIndex = 1;
				list.SelectedIndex = 0;
				await RegionWaitAsync(() => image.Source != null && position.Text == "1 / 1", "selection shows the new source only");

				string name = raster ? "raster-merged" : "vector-merged";
				outputFolder.Text = directory;
				outputName.Text = name;
				Control<CheckBox>("assemblyOpenAfter").IsChecked = false;
				if (raster)
				{
					Control<ComboBox>("assemblyOutputMode").SelectedIndex = 1;
					Control<ComboBox>("assemblyRasterDpi").SelectedIndex = 0;
				}
				string outputPath = Path.Combine(directory, name + ".pdf");
				if (!raster)
				{
					string cancelledPath = Path.Combine(directory, "cancelled-merge.pdf");
					outputName.Text = Path.GetFileNameWithoutExtension(cancelledPath);
					await ClearAssemblyPreviewBeforeGateAsync();
					using (await PdfiumGate.EnterAsync())
					{
						await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
						await RegionWaitAsync(() => _assemblyTask is { IsCompleted: false }, "merge task started");
						await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "CloseButton");
						await RegionWaitAsync(() => _assemblyCancel == null, "cancelled merge released its operation");
					}
					RegionCheck(_assemblyDialog == dialog && dialog.IsPrimaryButtonEnabled && outputName.IsEnabled &&
						!File.Exists(cancelledPath) && rows.Count == 2 && rows[1].PageRotations.GetValueOrDefault(2) == 1,
						"cancel leaves the same settings editable and does not publish");
					outputName.Text = name;
					File.Copy(other, outputPath);
					byte[] existing = File.ReadAllBytes(outputPath);
					await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
					var replace = Control<Border>("assemblyReplacePrompt");
					await RegionWaitAsync(() => replace.Visibility == Visibility.Visible, "existing output offers both choices");
					RegionCheck(Control<TextBlock>("assemblyReplacePath").Text.Contains(outputPath, StringComparison.OrdinalIgnoreCase),
						"overwrite prompt displays the exact destination");
					InvokeRegionButton(Control<Button>("assemblyReplaceCancel"));
					await RegionWaitAsync(() => !_assemblyBusy && dialog.IsPrimaryButtonEnabled, "keeping output restores the editor");
					RegionCheck(_assemblyDialog == dialog && File.ReadAllBytes(outputPath).SequenceEqual(existing),
						"keep preserves existing output bytes");
					await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
					await RegionWaitAsync(() => replace.Visibility == Visibility.Visible, "retry asks again before replacing");
					InvokeRegionButton(Control<Button>("assemblyReplaceConfirm"));
				}
				else
				{
					await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
				}
				await ClickDocumentProbeDialogAsync(() => _assemblyCompletionDialog, "CloseButton");
				await merge;
				using (await PdfiumGate.EnterAsync())
				{
					using var output = new PdfDocument(outputPath);
					RegionCheck(output.PageCount == 4 && Enumerable.Range(1, 3).Select(output.GetPageLabel).SequenceEqual(labels),
						"output follows file order and contains full sources in physical page order");
					if (raster)
						RegionCheck(output.GetPageSize(1) == (810, 620) && output.GetPageSize(2) == (620, 810) &&
							output.GetPageSize(3) == (620, 810), "raster output applies page and whole-file rotations");
					else
						RegionCheck(Enumerable.Range(0, 4).Select(output.GetPageRotation).SequenceEqual([0, 1, 2, 2]),
							"vector output applies native, page and whole-file rotations");
				}

				T Control<T>(string tag) where T : FrameworkElement => RegionControls<T>((DependencyObject)dialog.Content)
					.Single(control => Equals(control.Tag, tag));

				bool StatusVisible(FrameworkElement surface)
				{
					double bottom = status.TransformToVisual(surface).TransformPoint(default).Y + status.ActualHeight;
					double actions = TypographyVisuals(dialog).OfType<Button>().Single(button => button.Name == "PrimaryButton")
						.TransformToVisual(surface).TransformPoint(default).Y;
					return status.ActualHeight >= status.FontSize && bottom <= actions;
				}

				async Task ClearAssemblyPreviewBeforeGateAsync()
				{
					list.SelectedIndex = -1;
					await RegionWaitAsync(() => image.Source == null, "clear preview before holding the render gate");
				}
			}

			async Task VerifyGridIconsAsync()
			{
				int previousTheme = CmbTheme.SelectedIndex;
				try
				{
					var expected = new (ButtonBase Button, string Key)[]
					{
						(TglCrosshair, "DrawingCrosshair"),
						(TglGridView, "DrawingGrid"), (TglGridSnap, "DrawingGridSnap"),
						(BtnGridSettings, "DrawingGridSettings"), (BtnSnapSettings, "ContentSnapSettings")
					};
					foreach (var (themeIndex, theme) in new[] { (1, "Light"), (2, "Dark"), (3, "CoolGray") })
					{
						ApplyThemeSelection(themeIndex);
						await ApplyViewToggleIconsAsync(force: true);
						await RegionWaitAsync(() => expected.All(item => item.Button.Content is Image
							{ Source: Microsoft.UI.Xaml.Media.Imaging.SvgImageSource, Tag: string tag } &&
							tag.StartsWith(item.Key + "|", StringComparison.Ordinal)), "all four new SVGs bind to their intended status controls");
						await CaptureDialogAsync((FrameworkElement)TglGridView.Parent, Path.Combine(directory, $"grid-{theme}.png"));
					}
				}
				finally
				{
					ApplyThemeSelection(previousTheme);
				}
			}

			async Task RenameAsync(string value)
			{
				PdfDocument beforeRename = _doc;
				var menu = BuildThumbnailContextMenu(session, 1);
				var item = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Text == UiText.L("重命名页面标签…"));
				menu.ShowAt(ThumbList);
				await RegionWaitAsync(() => item.IsLoaded, "thumbnail context menu loaded");
				((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
				ContentDialog? dialog = null;
				await RegionWaitAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
					.FirstOrDefault(candidate => Equals(candidate.Tag, "renameThumbnailLabel"))) != null, "page label dialog opened");
				RegionControls<TextBox>((DependencyObject)dialog!.Content).Single().Text = value;
				await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
				await RegionWaitAsync(() => !ReferenceEquals(_doc, beforeRename) && !_pageEditInFlight, "renamed label applied");
			}

			async Task VerifySplitNamesAsync()
			{
				string splitSource = Path.Combine(directory, "合并后图纸.pdf");
				string[] pageLabels = ["A-01", "A-01", "CON", "{序号}", "机房/平面图"];
				PdfBlankDocument.WriteNew(splitSource, 620, 810, pageLabels.Length);
				RegionCheck(PdfPageLabels.WritePageLabels(splitSource, pageLabels.Select((label, index) =>
					new PageLabelRule { Prefix = label, PageIndex = index }).ToList(), pageLabels.Length),
					"label split fixture created");
				byte[] original = File.ReadAllBytes(splitSource);
				string labelOutput = Directory.CreateDirectory(Path.Combine(directory, "by-page-label")).FullName;
				string prefixOutput = Directory.CreateDirectory(Path.Combine(directory, "by-page-count")).FullName;
				File.Copy(other, Path.Combine(labelOutput, "A-01.pdf"));
				Directory.CreateDirectory(Path.Combine(labelOutput, "_CON.pdf"));
				string[] expected =
					["A-01 (2).pdf", "A-01 (3).pdf", "_CON (2).pdf", "{序号}.pdf", "机房_平面图.pdf"];
				await SplitAsync(splitSource, labelOutput, 0, expected);
				RegionCheck(File.ReadAllBytes(Path.Combine(labelOutput, "A-01.pdf")).SequenceEqual(File.ReadAllBytes(other)),
					"page label collisions preserve existing documents");
				RegionCheck(original.SequenceEqual(File.ReadAllBytes(splitSource)), "splitting keeps the original PDF intact");
				await SplitAsync(source, prefixOutput, 3, ["三页源图_1.pdf", "三页源图_2.pdf", "三页源图_3.pdf"]);
				using (await PdfiumGate.EnterAsync())
				{
					for (int index = 0; index < expected.Length; index++)
					{
						using var page = new PdfDocument(Path.Combine(labelOutput, expected[index]));
						RegionCheck(page.PageCount == 1 && page.GetPageLabel(0) == pageLabels[index],
							"each label-only output preserves the PDF page label");
					}
				}
			}

			async Task SplitAsync(string input, string folder, int mode, string[] expected)
			{
				Task editing = ShowAssemblyDialogAsync(split: true);
				await RegionWaitAsync(() => _assemblyDialog?.IsLoaded == true, "split dialog opened");
				var dialog = _assemblyDialog!;
				VerifyPrimaryAction(dialog);
				T Control<T>(string tag) where T : FrameworkElement => RegionControls<T>((DependencyObject)dialog.Content)
					.Single(control => Equals(control.Tag, tag));
				_assemblyDropReceiver!([input]);
				Control<ComboBox>("assemblySplitMode").SelectedIndex = mode;
				Control<TextBox>("assemblyOutputFolder").Text = folder;
				Control<CheckBox>("assemblyOpenAfter").IsChecked = false;
				int existingFileCount = Directory.EnumerateFiles(folder).Count();
				await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
				await RegionWaitAsync(() => !_assemblyBusy && expected.All(name => File.Exists(Path.Combine(folder, name))),
					"split reports completed with the expected filenames");
				RegionCheck(Directory.EnumerateFiles(folder).Count() == existingFileCount + expected.Length,
					"split published exactly the expected number of PDFs");
				await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "CloseButton");
				await editing;
			}

			static void VerifyPrimaryAction(ContentDialog dialog)
			{
				RegionCheck(ReferenceEquals(dialog.PrimaryButtonStyle, Application.Current.Resources["AccentButtonStyle"]) &&
					dialog.CloseButtonStyle != dialog.PrimaryButtonStyle && dialog.DefaultButton == ContentDialogButton.None,
					"assembly highlights the primary action and leaves Enter scoped to the focused control");
			}

			async Task<string> VerifyFailureAsync(string input, bool split, bool raster, bool replaceExisting)
			{
				bool signed = input == signedSource;
				string title = split ? UiText.L("拆分 PDF") : UiText.L("合并 PDF");
				string folder = Directory.CreateDirectory(Path.Combine(directory, $"failed-output-{Guid.NewGuid():N}")).FullName;
				string target = Path.Combine(folder, "output.pdf");
				byte[] original = File.ReadAllBytes(input);
				byte[]? existing = replaceExisting ? File.ReadAllBytes(other) : null;
				if (existing != null)
					File.WriteAllBytes(target, existing);

				Task editing = ShowAssemblyDialogAsync(split);
				await RegionWaitAsync(() => _assemblyDialog?.IsLoaded == true, "open assembly error scenario");
				ContentDialog dialog = _assemblyDialog!;
				T Control<T>(string tag) where T : FrameworkElement => RegionControls<T>((DependencyObject)dialog.Content)
					.Single(control => Equals(control.Tag, tag));
				_assemblyDropReceiver!([input]);
				Control<TextBox>("assemblyOutputFolder").Text = folder;
				if (!split)
					Control<TextBox>("assemblyOutputName").Text = Path.GetFileNameWithoutExtension(target);
				if (raster)
					Control<ComboBox>("assemblyOutputMode").SelectedIndex = 1;

				nint owner = WindowNative.GetWindowHandle(this);
				Task<string> alert = Task.Run(() => ReadAssemblyWarning(owner, title, Path.GetFileName(input)));
				await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "PrimaryButton");
				if (replaceExisting)
				{
					await RegionWaitAsync(() => Control<Border>("assemblyReplacePrompt").Visibility == Visibility.Visible,
						"existing destination asks for approval before checking the source");
					InvokeRegionButton(Control<Button>("assemblyReplaceConfirm"));
				}
				string message = await alert;
				try
				{
					await RegionWaitAsync(() => !_assemblyBusy && dialog.IsPrimaryButtonEnabled, "dismissal restores the assembly editor");
				}
				catch (InvalidOperationException error)
				{
					throw new InvalidOperationException(
						$"Assembly editor state after dismissal: busy={_assemblyBusy}, primary={dialog.IsPrimaryButtonEnabled}, ownerEnabled={SaveWindowIsEnabled(owner)}.", error);
				}
				RegionCheck(_assemblyDialog == dialog && SaveWindowIsEnabled(owner) && Control<TextBox>("assemblyOutputFolder").Text == folder &&
					Control<ListView>("assemblyTableList").Items.Count == 1 && Control<TextBlock>("assemblyStatus").Text == message,
					"error stays readable in the same editable dialog after dismissal");
				RegionCheck(original.SequenceEqual(File.ReadAllBytes(input)) &&
					(existing == null ? !Directory.EnumerateFiles(folder).Any() :
						Directory.EnumerateFiles(folder).Count() == 1 && existing.SequenceEqual(File.ReadAllBytes(target))),
					"failing assembly preserves both source and destination");
				if (signed)
					RegionCheck(message.Contains(UiText.L("含证书签名的来源暂不支持合并或拆分；请先准备确认过外观的静态副本。"), StringComparison.Ordinal),
						"certificate warning gives the reason and next step");
				await ClickDocumentProbeDialogAsync(() => _assemblyDialog, "CloseButton");
				await editing;
				return message;
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private static string ReadAssemblyWarning(nint owner, string title, string source)
	{
		const uint OwnerWindow = 4;
		const uint CommandMessage = 0x0111;
		DateTime deadline = DateTime.UtcNow.AddSeconds(12);
		do
		{
			for (nint warning = FindAssemblyProbeWindow(0, 0, "#32770", title); warning != 0;
				warning = FindAssemblyProbeWindow(0, warning, "#32770", title))
			{
				if (GetAssemblyProbeWindow(warning, OwnerWindow) != owner || !IsAssemblyProbeWindowVisible(warning))
					continue;
				nint ok = FindAssemblyProbeWindow(warning, 0, "Button", null);
				if (ok == 0 || !IsAssemblyProbeWindowVisible(ok))
					continue;
				try
				{
					RegionCheck(!SaveWindowIsEnabled(owner), "the warning is modal to the reader window");
					for (nint label = FindAssemblyProbeWindow(warning, 0, "Static", null); label != 0;
						label = FindAssemblyProbeWindow(warning, label, "Static", null))
					{
						var text = new StringBuilder(2048);
						GetAssemblyProbeText(label, text, text.Capacity);
						string message = text.ToString();
						if (message.StartsWith(UiText.L("未完成："), StringComparison.Ordinal) && message.Contains(source, StringComparison.Ordinal))
							return message;
					}
					throw new InvalidOperationException("The modal warning omitted the failure and its source.");
				}
				finally
				{
					RegionCheck(PostAssemblyProbeMessage(warning, CommandMessage, (nuint)GetAssemblyProbeControlId(ok), ok),
						"invoke the warning's confirmation button");
				}
			}
			System.Threading.Thread.Sleep(35);
		}
		while (DateTime.UtcNow < deadline);
		throw new InvalidOperationException("An owned modal warning did not appear: " + title);
	}

	[DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern nint FindAssemblyProbeWindow(nint parent, nint after, string className, string? title);

	[DllImport("user32.dll", EntryPoint = "GetWindow", ExactSpelling = true)]
	private static extern nint GetAssemblyProbeWindow(nint window, uint command);

	[DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern int GetAssemblyProbeText(nint window, StringBuilder text, int capacity);

	[DllImport("user32.dll", EntryPoint = "IsWindowVisible", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool IsAssemblyProbeWindowVisible(nint window);

	[DllImport("user32.dll", EntryPoint = "GetDlgCtrlID", ExactSpelling = true)]
	private static extern int GetAssemblyProbeControlId(nint window);

	[DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool PostAssemblyProbeMessage(nint window, uint message, nuint command, nint parameter);
}
