using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Drawings;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunDrawingMultiformatProbeAsync(string directory)
	{
		string evidence = Path.Combine(directory, "drawing-multiformat.json");
		try
		{
			_drawingTemplateProbeDirectory = Path.Combine(directory, "templates");
			var store = DrawingTemplates;
			T Find<T>(object parent, string tag) where T : FrameworkElement =>
				Visuals((FrameworkElement)parent).OfType<T>().First(element => Equals(element.Tag, tag));
			int previousTheme = CmbTheme.SelectedIndex;
			foreach (var (themeIndex, theme) in new[] { (1, "Light"), (2, "Dark"), (3, "CoolGray") })
			{
				ApplyThemeSelection(themeIndex);
				Task empty = ShowDrawingInfoAsync();
				await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded == true, "new drawing template dialog is visible");
				var start = _bookmarkDialog!;
				var fresh = Find<Button>(start.Content, "drawingNewTemplate");
				var fieldEditor = Find<Grid>(start.Content, "drawingTemplateFieldEditor");
				var guide = Find<TextBlock>(start.Content, "drawingTemplateGuide");
				var temporary = Find<ToggleButton>(start.Content, "drawingTemplateTemporaryDraft");
				var maintenance = Find<Expander>(start.Content, "drawingTemplateManage");
				await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(start.XamlRoot), fresh),
					"an empty library starts at New title block scheme");
				RegionCheck(guide.Text == UiText.L("新建图框方案，或导入已有样板。") && !maintenance.IsExpanded &&
					fieldEditor.Visibility == Visibility.Collapsed, "first use shows the next action and groups maintenance");
				await CaptureDialogAsync(start, Path.Combine(directory, $"template-{theme}-empty.png"));
				temporary.IsChecked = true;
				var draftExport = Find<Button>(start.Content, "drawingExportTemplate");
				await RegionWaitAsync(() => fieldEditor.Visibility == Visibility.Visible && draftExport.IsEnabled &&
					draftExport.Visibility == Visibility.Visible, "a temporary draft can still be defined and exported directly");
				temporary.IsChecked = false;
				RegionCheck(fieldEditor.Visibility == Visibility.Collapsed && store.ReadCatalog().Schemes.Count == 0,
					"leaving a temporary draft does not create a saved scheme");
				start.Hide();
				await empty;
			}
			ApplyThemeSelection(previousTheme);
			byte[] sharedBytes = File.ReadAllBytes(Path.Combine(directory, "cross-app-qa.catalog.json"));
			var import = store.ImportWithSelection(sharedBytes);
			var original = store.ReadCatalog().Schemes.Single();
			RegionCheck(original.Id == import.SchemeId && original.Layouts.Count == 4 &&
				original.Layouts.Select(layout => layout.State).SequenceEqual([
					DrawingTemplateStore.LayoutState.Ready, DrawingTemplateStore.LayoutState.Ready,
					DrawingTemplateStore.LayoutState.Undefined, DrawingTemplateStore.LayoutState.StampOnly]),
				"one shared scheme has four independently listed layouts");

			var a0 = store.Save(Source("Local A0", 1189, 841, 1.5, -60));
			var a1 = store.Save(Source("Local A1", 841, 594, 1, -85));
			var a1Duplicate = store.Save(Source("Alternate A1", 842, 594, 1, -95));
			RegionCheck(RejectsOverlap(), "overlapping landscape inputs are rejected");
			byte[] Original(string id) => File.ReadAllBytes(Path.Combine(store.DirectoryPath, id + ".json"));
			byte[] a0Bytes = Original(a0.Id);
			byte[] a1Bytes = Original(a1.Id);

			Task ui = ShowDrawingInfoAsync();
			await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded == true, "drawing template UI loaded");
			var dialog = _bookmarkDialog!;
			var schemes = Find<ComboBox>(dialog.Content, "drawingSavedTemplates");
			var layouts = Find<ComboBox>(dialog.Content, "drawingTemplateLayouts");
			var save = Find<Button>(dialog.Content, "drawingSaveTemplate");
			var export = Find<Button>(dialog.Content, "drawingExportTemplate");
			var createLayout = Find<Button>(dialog.Content, "drawingNewPaperLayout");
			var mainEditor = Find<Grid>(dialog.Content, "drawingTemplateFieldEditor");
			RegionCheck(schemes.Items.Count == 4 && schemes.SelectedIndex == -1, "scheme list keeps the three original inputs and starts unselected");
			await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), schemes),
				"an existing library starts at the empty scheme selector");
			RegionCheck(!createLayout.IsEnabled && layouts.Visibility == Visibility.Collapsed &&
				mainEditor.Visibility == Visibility.Collapsed, "paper and field controls follow the scheme selection");
			schemes.SelectedItem = schemes.Items.Cast<string>().Single(item => item.StartsWith(original.Name, StringComparison.Ordinal));
			RegionCheck(layouts.Items.Count == 4 && layouts.SelectedItem is string item && item.StartsWith("A0", StringComparison.Ordinal),
				"one scheme selector item contains all sizes and the current A0 page picks A0");
			StackPanel? loadedFields = null;
			await RegionWaitAsync(() => (loadedFields = Visuals(mainEditor).OfType<StackPanel>()
				.FirstOrDefault(element => Equals(element.Tag, "drawingFieldsTable"))) is { IsLoaded: true },
				"the field scroll viewer loads as its previously collapsed editor is shown");
			var host = loadedFields!;
			RegionCheck(host.Children.Count == 4 && mainEditor.Visibility == Visibility.Visible, "A0 shows four fields once selected");
			var fieldName = Find<TextBox>(host, "drawingFieldName:drawingNumber");
			await RegionWaitAsync(() => fieldName.ActualWidth > 250, "the field name column fills the available width");
			RegionCheck(((Grid)fieldName.Parent).ColumnDefinitions[1].Width.IsStar &&
				!Visuals(host).OfType<TextBlock>().Any(item => item.Tag as string == "drawingCoordinates:drawingNumber"),
				"field rows have a flexible name column and no coordinates column");
			foreach (var (themeIndex, theme) in new[] { (1, "Light"), (2, "Dark"), (3, "CoolGray") })
			{
				ApplyThemeSelection(themeIndex);
				await CaptureDialogAsync(dialog, Path.Combine(directory, $"field-table-{theme}.png"));
				var (fieldFlyout, editor) = await OpenFieldEditorAsync(host, "drawingNumber");
				RegionCheck(Find<TextBox>(editor, "drawingFieldCoordinateX").Text == "-80" &&
					Find<TextBox>(editor, "drawingFieldCoordinateY").Text == "-82" &&
					Find<TextBox>(editor, "drawingFieldCoordinateWidth").Text == "45" &&
					Find<TextBox>(editor, "drawingFieldCoordinateHeight").Text == "7", "the editor shows the actual millimeter rectangle");
				await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot),
					Find<TextBox>(editor, "drawingFieldCoordinateX")), "keyboard focus starts at X");
				await CaptureDialogAsync(editor, Path.Combine(directory, $"field-editor-{theme}.png"));
				Find<TextBox>(editor, "drawingFieldCoordinateWidth").Text = "0";
				Invoke(Find<Button>(editor, "drawingFieldEditApply"));
				RegionCheck(Find<TextBlock>(editor, "drawingFieldEditError").Visibility == Visibility.Visible, "an invalid width leaves the editor open");
				await ChangeFlyoutAsync(fieldFlyout, opening: false, () => Invoke(Find<Button>(editor, "drawingFieldEditCancel")));
			}
			ApplyThemeSelection(previousTheme);
			layouts.SelectedIndex = 0;
			RegionCheck(save.IsEnabled && host.Children.Count == 2, "A1 shows its own two fields and permits rule edits");
			Find<TextBox>(host, "drawingFieldName:drawingTitle").Text = "Edited A1 title";
			Invoke(save);
			await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id).Revision == 2, "A1 rule edit saved");
			RegionCheck(layouts.SelectedIndex == 0 && save.IsEnabled && host.Children.Count == 2, "save retains the current layout selection");
			layouts.SelectedIndex = 1;
			RegionCheck(host.Children.Count == 4 &&
				Find<TextBox>(host, "drawingFieldName:drawingTitle").Text != "Edited A1 title", "A0 fields remain independent");
			layouts.SelectedIndex = 2;
			RegionCheck(layouts.SelectedItem is string a2Title && a2Title.Contains(UiText.L("未定义识别区")) &&
				host.Children.Count == 0 && !save.IsEnabled && export.IsEnabled, "A2 has a read-only entry and can export the scheme");
			layouts.SelectedIndex = 3;
			RegionCheck(layouts.SelectedItem is string a3Title && a3Title.Contains(UiText.L("仅签章")) &&
				host.Children.Count == 0 && !save.IsEnabled, "A3 has a visible stamping-only entry");
			using var before = JsonDocument.Parse(sharedBytes);
			using var after = JsonDocument.Parse(store.ExportSharedScheme(original.Id, 2));
			var beforeLayouts = before.RootElement.GetProperty("templates")[0].GetProperty("layouts");
			var afterLayouts = after.RootElement.GetProperty("templates")[0].GetProperty("layouts");
			RegionCheck(JsonElement.DeepEquals(beforeLayouts[1], afterLayouts[1]) &&
				JsonElement.DeepEquals(beforeLayouts[2], afterLayouts[2]) && JsonElement.DeepEquals(beforeLayouts[3], afterLayouts[3]),
				"export retains the untouched A0, A2 and A3 definitions and stamps");

			var maintenanceCommands = Find<Expander>(dialog.Content, "drawingTemplateManage");
			maintenanceCommands.IsExpanded = true;
			var combine = Find<Button>(maintenanceCommands.Content, "drawingCombineLayouts");
			await RegionWaitAsync(() => combine.IsLoaded, "expanded template commands are ready");
			var flyout = (Flyout)combine.Flyout;
			flyout.ShowAt(combine);
			var chooser = Find<ListView>(flyout.Content, "drawingCombinedSources");
			await RegionWaitAsync(() => chooser.Items.Count == 3, "combination picker lists the calibrated standalone sources");
			Find<TextBox>(flyout.Content, "drawingCombinedName").Text = "Combined title block";
			foreach (var option in chooser.Items.OfType<ListViewItem>().Where(option => ((DrawingInfoTemplate)option.Tag).Id is var id && (id == a0.Id || id == a1.Id)))
				chooser.SelectedItems.Add(option);
			await ChangeFlyoutAsync(flyout, opening: false, () => Invoke(Find<Button>(flyout.Content, "drawingCreateCombinedScheme")));
			await RegionWaitAsync(() => schemes.Items.Count == 5 && layouts.Items.Count == 2, "new combined scheme was selected in the dialog");
			var combined = store.ReadCatalog().Schemes.Single(candidate => candidate.Name == "Combined title block");
			RegionCheck(combined.Layouts.Select(layout => layout.Template!.Fields[0].RegionFromCornerMm.X).SequenceEqual([-90.0, -85.0]),
				"each source retains its own physical coordinates including non-unit UserUnit");
			RegionCheck(combined.Layouts.All(layout => layout.Template!.RevisionHistory != null) &&
				a0Bytes.SequenceEqual(Original(a0.Id)) && a1Bytes.SequenceEqual(Original(a1.Id)), "source revisions and files retained");
			File.WriteAllBytes(Path.Combine(directory, "combined-scheme.frame.json"), store.ExportSharedScheme(combined.Id, combined.Revision));
			var target = new DrawingTemplatePaper("A4", 297, 210, 297, 210, 0, 1);
			var existing = store.SupplementPaper(combined, combined.Layouts[0].Paper!, null);
			RegionCheck(!existing.Created && existing.Layout.Id == combined.Layouts[0].Id, "existing size is located without creating a duplicate");
			var appended = store.SupplementPaper(combined, target, combined.Layouts[1].Id);
			RegionCheck(appended.Created && appended.Scheme.Layouts.Count == 3 &&
				appended.Layout.Template?.SharedLayout?.Regions["revision"].Millimeters.Equals(combined.Layouts[1].Template!.SharedLayout!.Regions["revision"].Millimeters) == true,
				"new size preserves the selected source coordinates in millimeters");
			var editedA4 = appended.Layout.Template!;
			store.Save(editedA4 with { Fields = editedA4.Fields.Select(item => item with { Required = false }).ToArray() }, editedA4.Revision);
			var reopened = store.ReadCatalog().Schemes.Single(item => item.Id == combined.Id);
			RegionCheck(reopened.Layouts[1].Template!.Fields[0].Required && !reopened.Layouts[2].Template!.Fields[0].Required,
				"the copied layout remains independently editable");

			const string independentSchemeName = "Independent QA scheme";
			var createScheme = Find<Button>(dialog.Content, "drawingNewTemplate");
			var schemeFlyout = (Flyout)FlyoutBase.GetAttachedFlyout(createScheme);
			await ChangeFlyoutAsync(schemeFlyout, opening: true, () => Invoke(createScheme));
			Find<TextBox>(schemeFlyout.Content, "drawingCreateTemplateName").Text = independentSchemeName;
			await ChangeFlyoutAsync(schemeFlyout, opening: false, () => Invoke(Find<Button>(schemeFlyout.Content, "drawingCreateTemplateConfirm")));
			await RegionWaitAsync(() => schemes.SelectedItem is string caption && caption.StartsWith(independentSchemeName, StringComparison.Ordinal),
				"new drawing scheme is selected after confirming its name");
			await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), createLayout),
				"a newly named scheme transfers keyboard focus to New paper layout");
			var independent = store.ReadCatalog().Schemes.Single(candidate => candidate.Name == independentSchemeName);
			RegionCheck(independent.Shared && independent.Layouts.Count == 0 && layouts.Items.Count == 0 && createLayout.IsEnabled,
				"creating a scheme persists an empty independent scheme without using the open A0 sheet");
			RegionCheck(mainEditor.Visibility == Visibility.Collapsed, "the field editor waits until a paper layout is chosen");

			const string blankLayoutName = "Independent QA layout";
			await CreatePaperLayoutAsync(222, 155, blankLayoutName);
			await RegionWaitAsync(() => layouts.SelectedItem is string caption && caption.StartsWith(blankLayoutName, StringComparison.Ordinal),
				"independent layout is selected after creation");
			var blank = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == independent.Id).Layouts.Single();
			RegionCheck(blank.Name == blankLayoutName && blank.State == DrawingTemplateStore.LayoutState.Undefined && blank.Template == null &&
				blank.Paper is { VisibleWidthMm: 222, VisibleHeightMm: 155 }, "blank layout saves the entered dimensions without copy data");
			RegionCheck(!save.IsEnabled, "custom blank layout cannot capture coordinates against a different reference size");

			const string calibratedName = "Current A0 QA layout";
			await CreatePaperLayoutAsync(null, null, calibratedName);
			await RegionWaitAsync(() => layouts.SelectedItem is string caption && caption.StartsWith(calibratedName, StringComparison.Ordinal),
				"layout using current sheet sizes is selected");
			var referenceScheme = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == independent.Id);
			var toCalibrate = referenceScheme.Layouts.Single(layout => layout.Name == calibratedName);
			RegionCheck(toCalibrate.State == DrawingTemplateStore.LayoutState.Undefined && toCalibrate.Paper is { } paper && DrawingFolderPaperCatalog.Recognize(paper.WidthMm, paper.HeightMm).Paper?.Id == "A0" &&
				save.IsEnabled && host.Children.Count == 3, "blank matching A0 layout opens the three default field controls for calibration");
			Invoke(save);
			await RegionWaitAsync(() => Find<InfoBar>(dialog.Content, "drawingTemplateSaveFailure").IsOpen,
				"saving an uncalibrated layout asks for regions");
			RegionCheck(store.ReadCatalog().Schemes.Single(candidate => candidate.Id == independent.Id).Revision == referenceScheme.Revision,
				"failed calibration save leaves the persisted scheme unchanged");
			await PickCalibrationRegionAsync("drawingNumber", 130);
			await PickCalibrationRegionAsync("drawingTitle", 110);
			await PickCalibrationRegionAsync("revision", 90);
			Invoke(save);
			await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(candidate => candidate.Id == independent.Id).Layouts
				.Single(layout => layout.Id == toCalibrate.Id).State == DrawingTemplateStore.LayoutState.Ready,
				"saving selected regions calibrates the same A0 layout");
			var calibrated = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == independent.Id);
			RegionCheck(calibrated.Layouts.Count == 2 && calibrated.Layouts.Single(layout => layout.Id == blank.Id).Template == null &&
				calibrated.Layouts.Single(layout => layout.Id == toCalibrate.Id).Template?.Fields.Length == 3,
				"calibrating A0 keeps the other layout empty and writes all three fields to the existing A0 entry");

			schemes.SelectedItem = schemes.Items.Cast<string>().Single(caption => caption.StartsWith(original.Name, StringComparison.Ordinal));
			var copySourceScheme = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id);
			var copySource = copySourceScheme.Layouts.Single(layout => layout.Name.StartsWith("A0", StringComparison.Ordinal));
			var sourceGeometry = copySource.Template!.SharedLayout!;
			string sourceTitle = copySource.Template.Fields.Single(field => field.Key == "drawingTitle").Name;
			const string copiedLayoutName = "Copied QA layout";
			await CreatePaperLayoutAsync(456, 321, copiedLayoutName, copySource.Name);
			await RegionWaitAsync(() => layouts.SelectedItem is string caption && caption.StartsWith(copiedLayoutName, StringComparison.Ordinal),
				"copied layout is selected after creation");
			var withCopy = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id);
			var copied = withCopy.Layouts.Single(layout => layout.Name == copiedLayoutName);
			var copiedGeometry = copied.Template!.SharedLayout!;
			RegionCheck(withCopy.Layouts.Count == copySourceScheme.Layouts.Count + 1 && copied.Id != copySource.Id &&
				copied.Paper is { VisibleWidthMm: 456, VisibleHeightMm: 321 } && copiedGeometry.Regions.Count == sourceGeometry.Regions.Count &&
				sourceGeometry.Regions.All(field => copiedGeometry.Regions.TryGetValue(field.Key, out var region) && region == field.Value) &&
				copiedGeometry.RevisionRegion == sourceGeometry.RevisionRegion, "copy keeps the source anchors and millimeter rectangles at the entered paper size");
			const string copiedTitle = "Edited copied title";
			Find<TextBox>(host, "drawingFieldName:drawingTitle").Text = copiedTitle;
			Invoke(save);
			await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id).Revision > withCopy.Revision,
				"copied layout is editable and saves independently");
			var editedScheme = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id);
			RegionCheck(editedScheme.Layouts.Single(layout => layout.Id == copySource.Id).Template!.Fields.Single(field => field.Key == "drawingTitle").Name == sourceTitle &&
				editedScheme.Layouts.Single(layout => layout.Id == copied.Id).Template!.Fields.Single(field => field.Key == "drawingTitle").Name == copiedTitle,
				"editing a copy leaves the source field unchanged");

			var renameLayout = Find<Button>(dialog.Content, "drawingRenamePaperLayout");
			var deleteLayout = Find<Button>(dialog.Content, "drawingDeletePaperLayout");
			RegionCheck(renameLayout.IsEnabled && deleteLayout.IsEnabled, "management actions apply to the selected shared layout");
			const string renamedLayoutName = "Renamed QA layout";
			var renameEditor = (Flyout)renameLayout.Flyout;
			await ChangeFlyoutAsync(renameEditor, opening: true, () => renameEditor.ShowAt(renameLayout));
			var layoutName = Find<TextBox>(renameEditor.Content, "drawingRenamePaperLayoutName");
			RegionCheck(layoutName.Text == copiedLayoutName, "rename prepopulates the selected layout name");
			layoutName.Text = renamedLayoutName;
			await ChangeFlyoutAsync(renameEditor, opening: false, () => Invoke(Find<Button>(renameEditor.Content, "drawingRenamePaperLayoutApply")));
			await RegionWaitAsync(() => layouts.SelectedItem is string caption && caption.StartsWith(renamedLayoutName, StringComparison.Ordinal),
				"renamed layout remains selected");
			var renamedScheme = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id);
			var renamedLayout = renamedScheme.Layouts.Single(layout => layout.Id == copied.Id);
			RegionCheck(renamedScheme.Name == editedScheme.Name && renamedScheme.Revision > editedScheme.Revision &&
				renamedLayout.Name == renamedLayoutName && renamedLayout.Template!.Id == copied.Template.Id &&
				renamedLayout.Template.Fields.Single(field => field.Key == "drawingTitle").Name == copiedTitle,
				"rename keeps the scheme name, identifiers and existing recognition fields");

			var deleteEditor = (Flyout)deleteLayout.Flyout;
			await ChangeFlyoutAsync(deleteEditor, opening: true, () => deleteEditor.ShowAt(deleteLayout));
			RegionCheck(store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id).Revision == renamedScheme.Revision,
				"opening the deletion confirmation does not delete the layout");
			await ChangeFlyoutAsync(deleteEditor, opening: false, () => Invoke(Find<Button>(deleteEditor.Content, "drawingDeletePaperLayoutApply")));
			await RegionWaitAsync(() => layouts.Items.Count == renamedScheme.Layouts.Count - 1, "confirmed layout is removed from the list");
			var remaining = store.ReadCatalog().Schemes.Single(candidate => candidate.Id == original.Id);
			RegionCheck(remaining.Revision > renamedScheme.Revision &&
				remaining.Layouts.Select(layout => layout.Id).SequenceEqual(copySourceScheme.Layouts.Select(layout => layout.Id)),
				"deleting the copy retains the original layout identifiers, order and scheme");
			using var afterDelete = JsonDocument.Parse(store.ExportSharedScheme(remaining.Id, remaining.Revision));
			var retainedLayouts = afterDelete.RootElement.GetProperty("templates")[0].GetProperty("layouts");
			RegionCheck(retainedLayouts.EnumerateArray().Zip(afterLayouts.EnumerateArray())
				.All(pair => JsonElement.DeepEquals(pair.First, pair.Second)), "deletion preserves all unrelated layout payloads");
			await ShowDrawingSetDirectoryAsync();
			RegionCheck(TxtStatus.Text == UiText.L("请先结束当前操作，再读取图框信息。"),
				"an active region operation receives the matching status");
			Task? directoryUi = null;
			dialog.Closing += (_, _) => directoryUi = ShowDrawingSetDirectoryAsync();
			dialog.Hide();
			RegionCheck(directoryUi is { IsCompleted: false }, "directory export queues while the template closes");
			await ui;
			await RegionWaitAsync(() => _bookmarkDialog is { IsLoaded: true, Content: FrameworkElement body } &&
				Equals(body.Tag, "drawingDirectoryBody"), "directory export opens as soon as template cleanup completes");
			await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, "CloseButton");
			await directoryUi!;

			bool consumingDialogs = File.Exists(Path.Combine(directory, "multi-format.pdf"));
			if (consumingDialogs)
				await VerifySchemeConsumersAsync(remaining.Id, a1.Id);
			await VerifyAddedFieldAsync(remaining);

			try
			{
				_overlayOn = true;
				await ShowDrawingSetDirectoryAsync();
				RegionCheck(TxtStatus.Text == UiText.L("请先退出对比模式，再读取图框信息。"),
					"a comparison receives its own status");
			}
			finally
			{
				_overlayOn = false;
			}
			foreach (var session in _book.Sessions.ToArray())
				await CloseSessionAsync(session, activateAfter: true);
			await VerifyCoordinatesWithoutReferenceAsync(remaining.Id, a0.Id);
			await VerifyCopyFieldRegionAsync();
			await ShowDrawingSetDirectoryAsync();
			RegionCheck(TxtStatus.Text == UiText.L("请先打开 PDF。"), "an empty reader asks to open a PDF");
			File.WriteAllText(evidence, JsonSerializer.Serialize(new
			{
				Passed = true, SharedLayoutsVisible = 4, LegacySchemesRetained = 3, IndependentEdits = true, StampOnlyVisible = true,
				UndefinedLayoutVisible = true, DuplicateRejected = true, CombinedLayouts = combined.Layouts.Count, FilesUnchanged = true,
				FieldCoordinates = true, FieldEditorThemes = 3, AddedFieldPickAndSave = true, OfflineCoordinatesAndRules = true,
				LegacyReferenceCalibration = true, CrossLayoutFieldRegionCopy = true,
				CopyLayout = true, ExistingLayoutLocated = true, IndependentCopy = true,
				EmptySchemeSaved = true, BlankLayoutFromDialog = true, CopyLayoutFromDialog = true, CopyCoordinatesIdentical = true,
				CopyEditLeavesSourceUnchanged = true, ExistingBlankCalibratedFromCurrentSheet = true,
				LayoutRenameKeepsIdentity = true, LayoutDeleteRequiresConfirmation = true, LayoutDeleteKeepsOtherLayouts = true,
				DirectoryOpensAfterTemplateClose = true, DirectoryBlockersAreSpecific = true,
				EmptyAndExistingLibraryFocus = true, FieldsFollowPaperChoice = true, NewSchemeAdvancesToPaper = true,
				MaintenanceGrouped = true, TemporaryDraftAvailable = true,
				ScopedDirectoryAndBookmarks = consumingDialogs, ThreeThemesAndSchemeFocus = consumingDialogs
			}));
			Environment.Exit(0);

			async Task<(Flyout Flyout, FrameworkElement Panel)> OpenFieldEditorAsync(StackPanel fields, string key)
			{
				var button = Find<Button>(fields, "drawingSettings:" + key);
				var popup = (Flyout)button.Flyout;
				await ChangeFlyoutAsync(popup, opening: true, () => Invoke(button));
				return (popup, (FrameworkElement)popup.Content);
			}

			async Task VerifyAddedFieldAsync(DrawingTemplateStore.Scheme savedScheme)
			{
				DrawingFolderPageGeometry referenceGeometry;
				using (await PdfiumGate.EnterAsync())
					referenceGeometry = DrawingFolderPageGeometryReader.Read(_s.Doc!, _page);
				Task pending = ShowDrawingInfoAsync();
				await RegionWaitAsync(() => _bookmarkDialog is { IsLoaded: true }, "reopen field definition with the A0 sample");
				var window = _bookmarkDialog!;
				var schemePicker = Find<ComboBox>(window.Content, "drawingSavedTemplates");
				await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(window.XamlRoot), schemePicker),
					"the field dialog is ready for another operation");
				schemePicker.SelectedItem = schemePicker.Items.Cast<string>().Single(item => item.StartsWith(savedScheme.Name, StringComparison.Ordinal));
				var paperPicker = Find<ComboBox>(window.Content, "drawingTemplateLayouts");
				RegionCheck(paperPicker.SelectedIndex == 1, "the open PDF matches A0");
				await RegionWaitAsync(() => Visuals((FrameworkElement)window.Content).OfType<StackPanel>()
					.Any(panel => Equals(panel.Tag, "drawingFieldsTable") && panel.IsLoaded), "the A0 field table has loaded");
				var fields = Find<StackPanel>(window.Content, "drawingFieldsTable");
				Invoke(Find<Button>(window.Content, "drawingAddField"));
				var last = (Grid)fields.Children.Last();
				var name = last.Children.OfType<TextBox>().Single();
				name.Text = "Added field";
				string key = ((string)name.Tag)[("drawingFieldName:").Length..];
				var pickField = Find<Button>(last, key);
				RegionCheck(pickField.IsEnabled && fields.Children.Count == 5, "the added field can be picked immediately");
				bool reopened = false;
				window.Opened += (_, _) => reopened = true;
				var previousPick = _bookmarkPick;
				Invoke(pickField);
				await RegionWaitAsync(() => _bookmarkPick != null && !ReferenceEquals(_bookmarkPick, previousPick),
					"clicking the new field starts the page picker");
				var frame = _bookmarkReferenceFrame!.Value;
				var display = new PdfRect(frame.DisplayWidth - 145, frame.DisplayHeight - 55, 90, 12);
				RegionCheck(_bookmarkPick!.TrySetResult(RegionBookmarkLayout.FromDisplay(display, frame)), "the page selection is accepted");
				await RegionWaitAsync(() => reopened && Visuals(fields).OfType<Button>().Any(button =>
					Equals(button.Tag, key) && Equals(button.Content, UiText.L("已选 · 重选"))),
					"the editor reopens with the new field selected");
				Invoke(Find<Button>(window.Content, "drawingSaveTemplate"));
				await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(item => item.Id == savedScheme.Id).Revision > savedScheme.Revision,
					"the shared scheme saves with the new field");
				var updated = store.ReadCatalog().Schemes.Single(item => item.Id == savedScheme.Id);
				var oldA0 = savedScheme.Layouts[1].Template!;
				var newA0 = updated.Layouts[1].Template!;
				RegionCheck(newA0.Fields.Any(item => item.Key == key && item.Name == "Added field") &&
					newA0.SharedLayout!.StandardRevision > oldA0.SharedLayout!.StandardRevision &&
					newA0.SharedLayout.Regions[key].Anchor == "bottomRight" &&
					Math.Abs(newA0.SharedLayout.Regions[key].Millimeters.X - (-145 * referenceGeometry.UserUnit / DrawingTemplateRules.PointsPerMm)) < 0.001 &&
					oldA0.SharedLayout.Regions.All(item => newA0.SharedLayout.Regions[item.Key] == item.Value),
					"only the new field is added to the scheme and its original anchors are retained");
				paperPicker.SelectedIndex = 0;
				Invoke(Find<Button>(window.Content, "drawingAddField"));
				var blocked = (Grid)fields.Children.Last();
				string blockedKey = ((string)blocked.Children.OfType<TextBox>().Single().Tag)[("drawingFieldName:").Length..];
				var unavailable = Find<Button>(blocked, blockedKey);
				RegionCheck(unavailable.IsEnabled, "a nonmatching PDF can show a reason instead of disabling the button");
				Invoke(unavailable);
				await RegionWaitAsync(() => Find<TextBlock>(window.Content, "drawingTemplateStatus").Text.Contains(UiText.L("当前 PDF 页的尺寸或方向与所选图幅不匹配。请打开匹配的 PDF 页面后再框选。")),
					"the nonmatching PDF is explained in place");

				schemePicker.SelectedItem = schemePicker.Items.Cast<string>().Single(item => item.StartsWith(a1.Name, StringComparison.Ordinal));
				reopened = false;
				previousPick = _bookmarkPick;
				var originalRevisionButton = Find<Button>(fields, "revision");
				Invoke(originalRevisionButton);
				await RegionWaitAsync(() => _bookmarkPick != null && !ReferenceEquals(_bookmarkPick, previousPick),
					"an older one-size template can pick a new reference region");
				RegionCheck(_bookmarkPick!.TrySetResult(RegionBookmarkLayout.FromDisplay(display, frame)), "the legacy template accepts the selection");
				await RegionWaitAsync(() => reopened && Visuals(fields).OfType<Button>().Any(button =>
					Equals(button.Tag, "revision") && !ReferenceEquals(button, originalRevisionButton) && button.IsLoaded),
					"the legacy template returns from region picking with the updated editor loaded");
				Invoke(Find<Button>(window.Content, "drawingSaveTemplate"));
				await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(item => item.Id == a1.Id).Revision > a1.Revision,
					"the legacy template saves the reference it was recalibrated against");
				var revised = store.ReadCatalog().Schemes.Single(item => item.Id == a1.Id).Layouts.Single().Template!;
				RegionCheck(revised.DefinitionPaper == DrawingTemplatePaper.FromGeometry(referenceGeometry) &&
					Math.Abs(revised.Fields.Single().RegionFromCornerMm.X + 145 / DrawingTemplateRules.PointsPerMm) < 0.001,
					"legacy selection stores the reference paper and its scaled coordinate");
				window.Hide();
				await pending;
			}

			async Task VerifyCoordinatesWithoutReferenceAsync(string sharedId, string legacyId)
			{
				Task pending = ShowDrawingInfoAsync();
				await RegionWaitAsync(() => _bookmarkDialog is { IsLoaded: true }, "open the field editor with no reference PDF");
				var window = _bookmarkDialog!;
				var picker = Find<ComboBox>(window.Content, "drawingSavedTemplates");
				var layouts = Find<ComboBox>(window.Content, "drawingTemplateLayouts");
				var notice = Find<TextBlock>(window.Content, "drawingTemplateStatus");
				foreach (var (id, key, coordinate, storedX) in new[]
				{
					(sharedId, "drawingNumber", "-67.25", -67.25),
					(legacyId, "revision", "-88.5", -59.0)
				})
				{
					var old = store.ReadCatalog().Schemes.Single(item => item.Id == id);
					picker.SelectedItem = picker.Items.Cast<string>().Single(item => item.StartsWith(old.Name, StringComparison.Ordinal));
					layouts.SelectedIndex = 0;
					await RegionWaitAsync(() => Visuals((FrameworkElement)window.Content).OfType<Button>()
						.Any(button => button.IsLoaded && Equals(button.Tag, key)),
						"the saved fields are available without a reference");
					var fields = Find<StackPanel>(window.Content, "drawingFieldsTable");
					Invoke(Find<Button>(fields, key));
					await RegionWaitAsync(() => notice.Text.Contains(UiText.L("请先打开参考 PDF 页面，再框选读取区域。")),
						"an empty reader explains why page picking is unavailable");
					var (popup, pop) = await OpenFieldEditorAsync(fields, key);
					Find<TextBox>(pop, "drawingFieldCoordinateX").Text = coordinate;
					const string rule = "^[A-Za-z0-9-]+$";
					Find<TextBox>(pop, "drawingPattern:" + key).Text = rule;
					await ChangeFlyoutAsync(popup, opening: false, () => Invoke(Find<Button>(pop, "drawingFieldEditApply")));
					Invoke(Find<Button>(window.Content, "drawingSaveTemplate"));
					await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(item => item.Id == id).Revision > old.Revision,
						"the manually edited coordinates save without an opened document");
					var markup = store.ReadCatalog().Schemes.Single(item => item.Id == id).Layouts[0].Template!;
					var field = markup.Fields.Single(item => item.Key == key);
					RegionCheck(Math.Abs(field.RegionFromCornerMm.X - storedX) < 0.001 && field.Pattern == rule,
						"read back the saved millimeter coordinate and validation rule");
				}
				window.Hide();
				await pending;
			}

			async Task VerifyCopyFieldRegionAsync()
			{
				// A0 has one top-left region that fits A1 and one that needs adjustment.
				var sample = JsonNode.Parse(sharedBytes)!["templates"]![0]!.AsObject();
				string standardId = Guid.NewGuid().ToString("N");
				const string name = "Field region copy";
				const string newFieldName = "Copied sheet field";
				const string targetRule = "^[A-Z]{2}$";
				const double sourceX = 50.123456789;
				sample["id"] = Guid.NewGuid().ToString("N");
				sample["standardRef"]!["id"] = standardId;
				sample["standard"]!["id"] = standardId;
				sample["name"] = name;
				var sourceLayoutNode = sample["layouts"]!.AsArray().OfType<JsonObject>()
					.Single(item => item["name"]!.GetValue<string>() == "A0");
				var sourceFieldNodes = sourceLayoutNode["recognition"]!["fields"]!.AsArray().OfType<JsonObject>().ToArray();
				SetSourceRegion("drawingNumber", sourceX);
				SetSourceRegion("drawingTitle", 900);
				var importCopy = store.ImportWithSelection(JsonSerializer.SerializeToUtf8Bytes(sample));
				var scheme = store.ReadCatalog().Schemes.Single(item => item.Id == importCopy.SchemeId);
				var source = scheme.Layouts.Single(item => item.Name == "A0").Template!;
				var target = scheme.Layouts.Single(item => item.Name == "A1");
				var paper = target.Paper!;

				Task pending = ShowDrawingInfoAsync();
				await RegionWaitAsync(() => _bookmarkDialog is { IsLoaded: true }, "open the field copy example without a PDF");
				var window = _bookmarkDialog!;
				var picker = Find<ComboBox>(window.Content, "drawingSavedTemplates");
				await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(window.XamlRoot), picker), "the scheme picker is ready");
				picker.SelectedItem = picker.Items.Cast<string>().Single(item => item.StartsWith(name, StringComparison.Ordinal));
				var layouts = Find<ComboBox>(window.Content, "drawingTemplateLayouts");
				layouts.SelectedItem = layouts.Items.Cast<string>().Single(item => item.StartsWith("A1", StringComparison.Ordinal));
				await RegionWaitAsync(() => Visuals((FrameworkElement)window.Content).OfType<Button>()
					.Any(button => button.IsLoaded && Equals(button.Tag, "drawingNumber")), "the target A1 has loaded");
				var fields = Find<StackPanel>(window.Content, "drawingFieldsTable");

				var (existingPopup, existing) = await OpenFieldEditorAsync(fields, "drawingNumber");
				var sourceLayout = Find<ComboBox>(existing, "drawingFieldCopyLayout");
				var sourceField = Find<ComboBox>(existing, "drawingFieldCopySource");
				var copy = Find<Button>(existing, "drawingFieldCopyApply");
				RegionCheck(sourceLayout.Items.Count == 1 && sourceLayout.SelectedIndex == 0 &&
					sourceLayout.SelectedItem?.ToString()?.StartsWith("A0", StringComparison.Ordinal) == true &&
					Equals(sourceField.SelectedItem, FieldName("drawingNumber")) && copy.IsEnabled,
					"the source picker excludes the current, undefined and stamp-only layouts and preselects the same field by ID");
				Invoke(copy);
				var x = Find<TextBox>(existing, "drawingFieldCoordinateX");
				await RegionWaitAsync(() => TryReadCoordinate(x.Text, out double value) &&
					Math.Abs(value - (sourceX - paper.VisibleWidthMm)) < 0.000001, "the source corner maps into the target coordinate system");
				await ChangeFlyoutAsync(existingPopup, opening: false, () => Invoke(Find<Button>(existing, "drawingFieldEditCancel")));
				(existingPopup, existing) = await OpenFieldEditorAsync(fields, "drawingNumber");
				RegionCheck(Find<TextBox>(existing, "drawingFieldCoordinateX").Text == "-70", "cancel restores the existing field coordinate");
				await ChangeFlyoutAsync(existingPopup, opening: false, () => Invoke(Find<Button>(existing, "drawingFieldEditCancel")));

				Invoke(Find<Button>(window.Content, "drawingAddField"));
				var fieldName = ((Grid)fields.Children.Last()).Children.OfType<TextBox>().Single();
				fieldName.Text = newFieldName;
				string key = ((string)fieldName.Tag)[("drawingFieldName:").Length..];
				await RegionWaitAsync(() => Find<Button>(fields, "drawingSettings:" + key).IsLoaded, "the newly added field can be edited");
				var (popup, edit) = await OpenFieldEditorAsync(fields, key);
				sourceField = Find<ComboBox>(edit, "drawingFieldCopySource");
				copy = Find<Button>(edit, "drawingFieldCopyApply");
				var confirm = Find<Button>(edit, "drawingFieldEditApply");
				var error = Find<TextBlock>(edit, "drawingFieldEditError");
				var rule = Find<TextBox>(edit, "drawingPattern:" + key);
				RegionCheck(sourceField.SelectedIndex == -1 && !copy.IsEnabled, "a new field can select any defined source field explicitly");
				rule.Text = targetRule;
				sourceField.SelectedItem = FieldName("drawingTitle");
				Invoke(copy);
				await RegionWaitAsync(() => error.Visibility == Visibility.Visible && error.Text.Contains(UiText.L("复制的区域超出当前图幅或允许的尺寸，请调整坐标。")),
					"a copied area beyond the smaller target is shown for editing");
				Invoke(confirm);
				await RegionWaitAsync(() => error.Text == UiText.L("读取区域超出图幅或允许的尺寸。请检查坐标与宽高。"),
					"the editor refuses to apply coordinates that still fall outside the target");
				sourceField.SelectedItem = FieldName("drawingNumber");
				Invoke(copy);
				var y = Find<TextBox>(edit, "drawingFieldCoordinateY");
				await RegionWaitAsync(() => error.Visibility == Visibility.Collapsed && TryReadCoordinate(y.Text, out double value) &&
					Math.Abs(value - (80 - paper.VisibleHeightMm)) < 0.000001, "the new field takes the mapped physical rectangle");
				RegionCheck(rule.Text == targetRule, "copying preserves the target field's validation rule");
				await CaptureDialogAsync(edit, Path.Combine(directory, "field-copy-preview.png"));
				y.Text = (85 - paper.VisibleHeightMm).ToString(System.Globalization.CultureInfo.CurrentCulture);
				await ChangeFlyoutAsync(popup, opening: false, () => Invoke(confirm));
				Invoke(Find<Button>(window.Content, "drawingSaveTemplate"));
				await RegionWaitAsync(() => store.ReadCatalog().Schemes.Single(item => item.Id == scheme.Id).Revision > scheme.Revision,
					"save the copied region after a manual adjustment");
				var updated = store.ReadCatalog().Schemes.Single(item => item.Id == scheme.Id);
				var saved = updated.Layouts.Single(item => item.Id == target.Id).Template!;
				var region = saved.SharedLayout!.Regions[key];
				RegionCheck(saved.Fields.Single(item => item.Key == key).Pattern == targetRule &&
					region.Anchor == "bottomRight" &&
					Math.Abs(region.Millimeters.X - (sourceX - paper.VisibleWidthMm)) < 0.00000001 &&
					Math.Abs(region.Millimeters.Y - (85 - paper.VisibleHeightMm)) < 0.00000001 &&
					region.Millimeters.Width == 45 && region.Millimeters.Height == 7 &&
					target.Template!.Fields.All(field => saved.Fields.Contains(field)) &&
					updated.Layouts.Single(item => item.Id == source.SharedLayout!.LayoutId).Template!.Fields.SequenceEqual(source.Fields),
					"the edited region saves with its physical size and precision, while all source and existing target fields stay intact");
				window.Hide();
				await pending;

				string FieldName(string id) => source.Fields.Single(item => item.Key == id).Name;
				void SetSourceRegion(string fieldId, double x)
				{
					sourceFieldNodes.Single(item => item["fieldId"]!.GetValue<string>() == fieldId)["region"] = new JsonObject
					{
						["anchor"] = "topLeft", ["xMm"] = x, ["yMm"] = 80, ["widthMm"] = 45, ["heightMm"] = 7
					};
				}
			}

			async Task VerifySchemeConsumersAsync(string schemeId, string otherSchemeId)
			{
				RegionCheck(await OpenPdfAsync(Path.Combine(directory, "multi-format.pdf")), "open a mixed A0, A1 and unmatched A3 PDF");
				var mixed = _s;
				foreach (var (themeIndex, theme) in new[] { (1, "Light"), (2, "Dark"), (3, "CoolGray") })
				{
					ApplyThemeSelection(themeIndex);
					Task directoryTask = ShowDrawingSetDirectoryAsync();
					await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded == true, "directory dialog shown");
					var directoryDialog = _bookmarkDialog!;
					var picker = Find<ComboBox>(directoryDialog.Content, "drawingDirectoryScheme");
					var match = Find<Button>(directoryDialog.Content, "drawingDirectoryMatch");
					var read = Find<Button>(directoryDialog.Content, "drawingReadDirectory");
					var table = Find<DrawingTableView>(directoryDialog.Content, "drawingDirectoryRows");
					var items = (IList<DrawingSetDirectoryRow>)table.ItemsSource;
					RegionCheck(picker.SelectedIndex == -1 && match.IsEnabled && !read.IsEnabled && items.Count == 0,
						"directory waits for a scheme before starting");
					Invoke(match);
					await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(directoryDialog.XamlRoot), picker),
						"checking without a scheme focuses the scheme selector");
					picker.SelectedItem = picker.Items.OfType<DrawingTemplateStore.Scheme>().Single(item => item.Id == schemeId);
					Find<ComboBox>(directoryDialog.Content, "drawingDirectoryStrategy").SelectedIndex = 1;
					Invoke(match);
					await RegionWaitAsync(() => read.IsEnabled && items.Count == 3,
						"directory matches the selected scheme");
					var directoryRows = items.ToArray();
					RegionCheck(directoryRows[0].Definition?.SharedLayout != null && directoryRows[1].Definition?.SharedLayout != null &&
						directoryRows[2].Definition == null && directoryRows[0].Assignment.Paper.PaperId == "A0" &&
						directoryRows[1].Assignment.Paper.PaperId == "A1", "only matching layouts of the chosen scheme are used");
					Invoke(read);
					await RegionWaitAsync(() => directoryDialog.IsPrimaryButtonEnabled && directoryRows.Take(2).All(row => row.HasRead),
						"directory reads the two matched pages");
					RegionCheck(directoryRows.Take(2).Select(row => row.Current.Fields.Single(field => field.Key == "drawingNumber").Value)
						.SequenceEqual(["D-A0", "D-A1"]), "the directory reads each layout's independently calibrated fields");
					await CaptureDialogAsync(directoryDialog, Path.Combine(directory, $"directory-{theme}.png"));
					picker.SelectedItem = picker.Items.OfType<DrawingTemplateStore.Scheme>().Single(item => item.Id == otherSchemeId);
					RegionCheck(!directoryDialog.IsPrimaryButtonEnabled && !read.IsEnabled && items.Count == 0,
						"switching the scheme clears previous assignments and output readiness");
					Invoke(match);
					await RegionWaitAsync(() => read.IsEnabled && items.Count == 3,
						"directory checks the narrower scheme");
					RegionCheck(items.Select(row => row.Definition != null)
						.SequenceEqual([false, true, false]), "other saved templates cannot fill unmatched pages");
					await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, "CloseButton");
					await directoryTask;

					Task bookmarkTask = ShowDrawingDirectoryAsync(forBookmarks: true);
					await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded == true, "bookmark entry opens the directory dialog");
					var bookmarkDialog = _bookmarkDialog!;
					var bookmarkPicker = Find<ComboBox>(bookmarkDialog.Content, "drawingDirectoryScheme");
					var bookmarkMatch = Find<Button>(bookmarkDialog.Content, "drawingDirectoryMatch");
					var bookmarkRead = Find<Button>(bookmarkDialog.Content, "drawingReadDirectory");
					var bookmarkRows = (IList<DrawingSetDirectoryRow>)Find<DrawingTableView>(bookmarkDialog.Content, "drawingDirectoryRows").ItemsSource;
					RegionCheck(Visuals((FrameworkElement)bookmarkDialog.Title).OfType<TextBlock>()
						.Any(text => text.Text == UiText.L("使用图框样板生成书签")) &&
						Visuals((FrameworkElement)directoryDialog.Title).OfType<TextBlock>()
						.Any(text => text.Text == UiText.L("导出图纸集目录")), "the entry points differ in their titles");
					string[] sharedControls = ["drawingDirectoryPreview", "drawingDirectoryParallelOcr", "drawingDirectoryOcrThreads",
						"drawingDirectorySupplementPaper", "drawingDirectoryStripTitleSpaces", "drawingDirectoryExportCsv"];
					RegionCheck(sharedControls.All(tag =>
						Find<FrameworkElement>(bookmarkDialog.Content, tag).GetType() == Find<FrameworkElement>(directoryDialog.Content, tag).GetType()) &&
						bookmarkDialog.PrimaryButtonText == directoryDialog.PrimaryButtonText &&
						bookmarkDialog.SecondaryButtonText == directoryDialog.SecondaryButtonText, "both entries use the same preview, OCR and output controls");
					RegionCheck(bookmarkPicker.SelectedIndex == -1 && !bookmarkRead.IsEnabled && !bookmarkDialog.IsPrimaryButtonEnabled,
						"both entries wait for a chosen scheme");
					Invoke(bookmarkMatch);
					await RegionWaitAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(bookmarkDialog.XamlRoot), bookmarkPicker),
						"matching without a scheme focuses the same selector");
					bookmarkPicker.SelectedItem = bookmarkPicker.Items.OfType<DrawingTemplateStore.Scheme>().Single(item => item.Id == schemeId);
					Find<ComboBox>(bookmarkDialog.Content, "drawingDirectoryStrategy").SelectedIndex = 1;
					Invoke(bookmarkMatch);
					await RegionWaitAsync(() => bookmarkRead.IsEnabled && bookmarkRows.Count == 3, "bookmarks match the same layouts");
					Invoke(bookmarkRead);
					await RegionWaitAsync(() => bookmarkDialog.IsPrimaryButtonEnabled &&
						bookmarkRows.Take(2).All(row => row.HasRead), "bookmarks use the same directory reading");
					RegionCheck(bookmarkRows.Take(2).All(row => row.Included && row.Current.Fields.Select(field => field.Key)
						.ToHashSet().SetEquals(row.Definition!.Fields.Select(field => field.Key))) &&
						bookmarkRows[0].Current.Fields.Any(field => field.Key == "revision") &&
						!bookmarkRows[2].Included && !bookmarkRows[2].CanGenerateName,
						"all defined fields are read and unmatched pages remain unchecked");
					await CaptureDialogAsync(bookmarkDialog, Path.Combine(directory, $"bookmarks-{theme}.png"));
					await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, "PrimaryButton");
					await RegionWaitAsync(() => FindDrawingDirectoryNameOutput() != null, "bookmark field composition opens on top of the shared dialog");
					var popup = FindDrawingDirectoryNameOutput()!;
					var composer = Find<DrawingBookmarkComposer>(popup, "drawingDirectoryNameComposer");
					var example = Find<TextBlock>(popup, "drawingNamePreview");
					var separator = Find<ComboBox>(popup, "drawingNameSeparator");
					var add = Find<Button>(popup, "drawingAddToken:drawingNumber");
					var selected = Find<ToggleButton>(popup, "drawingPart:0");
					var preview = Find<Border>(popup, "drawingNamePreviewSurface");
					RegionCheck(composer.SelectedSeparator == "_" && example.Text.EndsWith("D-A0_B_Long Plan", StringComparison.Ordinal),
						"bookmark uses underscores but leaves the drawing number intact");
					RegionCheck(add.Background is SolidColorBrush fill && fill.Color.G > fill.Color.R &&
						!Equals(fill.Color, (selected.Background as SolidColorBrush)?.Color) &&
						!Equals(fill.Color, (preview.Background as SolidColorBrush)?.Color), "add buttons differ from selected fields and the name example");
					bool Added(Button field) => field.Background is SolidColorBrush color &&
						color.Color == UiThemePalette.For(RootGrid).Color("DrawingFieldAddBg");
					var discipline = Find<Button>(popup, "drawingAddToken:discipline");
					RegionCheck(Added(add) && !Added(discipline), "only included fields start highlighted");
					await CaptureDialogAsync(popup, Path.Combine(directory, $"bookmark-default-{theme}.png"));
					var firstPosition = discipline.TransformToVisual(popup).TransformPoint(default);
					Invoke(discipline);
					await RegionWaitAsync(() => Added(discipline), "added field is highlighted");
					Invoke(discipline);
					await RegionWaitAsync(() => composer.SelectedFields.Count(k => k == "discipline") == 2, "field added twice");
					var removePart = Find<Button>(popup, "drawingPartRemove");
					Invoke(removePart);
					await RegionWaitAsync(() => composer.SelectedFields.Count(k => k == "discipline") == 1, "one repeated field removed");
					popup.UpdateLayout();
					RegionCheck(Added(discipline) && discipline.TransformToVisual(popup).TransformPoint(default).Equals(firstPosition),
						"one remaining occurrence keeps the same button highlighted in place");
					Invoke(removePart);
					await RegionWaitAsync(() => !Added(discipline), "last removal clears the highlight");
					separator.SelectedIndex = 3;
					RegionCheck(composer.SelectedSeparator == "-" && example.Text.EndsWith("D-A0-B-Long Plan", StringComparison.Ordinal),
						"explicit hyphen remains available in the preview");
					Invoke(Find<Button>(popup, "drawingPartsDefault"));
					await RegionWaitAsync(() => composer.SelectedSeparator == "_" && example.Text.EndsWith("D-A0_B_Long Plan", StringComparison.Ordinal),
						"restoring defaults restores the separator and example");
					composer.RemoveField("revision");
					RegionCheck(example.Text.EndsWith("D-A0_Long Plan", StringComparison.Ordinal) &&
						Find<Border>(popup, "drawingDirectoryNameSurface").Background is Microsoft.UI.Xaml.Media.SolidColorBrush,
						"customized bookmark composition shows a real name on a themed surface");
					await CaptureDialogAsync(popup, Path.Combine(directory, $"bookmark-composer-{theme}.png"));
					if (themeIndex == 3)
					{
						Invoke(Find<Button>(popup, "drawingDirectoryNameApply"));
						await RegionWaitAsync(() => _bookmarks.Select(item => (item.Page, item.Title))
							.SequenceEqual([(0, "D-A0_Long Plan"), (1, "D-A1_Short Plan")]),
							"the customized combination generates bookmarks on the matched physical pages");
					}
					else
					{
						Invoke(Find<Button>(popup, "drawingDirectoryNameCancel"));
					}
					await RegionWaitAsync(() => FindDrawingDirectoryNameOutput() == null, "the composition closes without refreshing the parent");
					RegionCheck(bookmarkRows.Count == 3 && bookmarkRows[0].HasRead, "read rows are retained after composing");
					await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, "SecondaryButton");
					await RegionWaitAsync(() => FindDrawingDirectoryNameOutput() != null, "page label composition opens");
					var labels = FindDrawingDirectoryNameOutput()!;
					var labelComposer = Find<DrawingBookmarkComposer>(labels, "drawingDirectoryNameComposer");
					var labelAdd = Find<Button>(labels, "drawingAddToken:page");
					var labelTitle = Find<Button>(labels, "drawingAddToken:drawingTitle");
					RegionCheck(labelComposer.SelectedSeparator == "_" && !Added(labelAdd) && Added(labelTitle),
						"page labels start with only the default fields highlighted");
					Invoke(Find<Button>(labels, "drawingPartsClear"));
					await RegionWaitAsync(() => !Find<Button>(labels, "drawingDirectoryNameApply").IsEnabled, "empty composition disables output");
					RegionCheck(!Added(labelTitle), "clear resets field highlights");
					Invoke(labelAdd);
					await RegionWaitAsync(() => !labelAdd.IsEnabled, "page number can be inserted only once");
					RegionCheck(Added(labelAdd), "the single-use page field stays highlighted");
					Invoke(labelTitle);
					await RegionWaitAsync(() => Find<TextBlock>(labels, "drawingNamePreview").Text.EndsWith("1_Long Plan", StringComparison.Ordinal),
						"page label preview uses the chosen order");
					await CaptureDialogAsync(labels, Path.Combine(directory, $"label-composer-{theme}.png"));
					Invoke(Find<Button>(labels, "drawingDirectoryNameCancel"));
					await RegionWaitAsync(() => FindDrawingDirectoryNameOutput() == null, "cancel page labels");
					await ClickDocumentProbeDialogAsync(() => _bookmarkDialog, "CloseButton");
					await bookmarkTask;
				}
				ApplyThemeSelection(previousTheme);
				await RegionWaitAsync(() => mixed.BookmarkReadOperations == 0, "bookmarks are ready to save");
				RegionCheck(await SaveCurrentPdfAsync(), "save the generated bookmarks in the test PDF");
				await CloseSessionAsync(mixed, activateAfter: true);
			}

			bool RejectsOverlap()
			{
				try { store.CombineCalibratedLayouts("Overlapping", [a1, a1Duplicate]); }
				catch (InvalidDataException) { return true; }
				return false;
			}

			async Task ChangeFlyoutAsync(Flyout editor, bool opening, Action action)
			{
				bool completed = false;
				void OnStateChanged(object? _, object __) => completed = true;
				if (opening)
					editor.Opened += OnStateChanged;
				else
					editor.Closed += OnStateChanged;
				try
				{
					action();
					await RegionWaitAsync(() => completed, opening ? "editor opened" : "editor closed");
				}
				finally
				{
					if (opening)
						editor.Opened -= OnStateChanged;
					else
						editor.Closed -= OnStateChanged;
				}
			}

			async Task CreatePaperLayoutAsync(double? width, double? height, string name, string? source = null)
			{
				var editor = (Flyout)createLayout.Flyout;
				await ChangeFlyoutAsync(editor, opening: true, () => editor.ShowAt(createLayout));
				if (width is double widthMm && height is double heightMm)
				{
					Find<NumberBox>(editor.Content, "drawingNewPaperWidth").Value = widthMm;
					Find<NumberBox>(editor.Content, "drawingNewPaperHeight").Value = heightMm;
				}
				else
				{
					var useCurrent = Find<Button>(editor.Content, "drawingNewPaperUseCurrent");
					RegionCheck(useCurrent.Visibility == Visibility.Visible, "drawing layout can adopt the currently opened sheet dimensions");
					Invoke(useCurrent);
					await RegionWaitAsync(() => Find<NumberBox>(editor.Content, "drawingNewPaperWidth").Value > 0, "current sheet dimensions populated");
				}
				Find<TextBox>(editor.Content, "drawingNewPaperName").Text = name;
				if (source != null)
				{
					var sourcePicker = Find<ComboBox>(editor.Content, "drawingNewPaperSource");
					sourcePicker.SelectedItem = sourcePicker.Items.Cast<string>().Single(option => option.StartsWith(source, StringComparison.Ordinal));
				}
				await ChangeFlyoutAsync(editor, opening: false, () => Invoke(Find<Button>(editor.Content, "drawingNewPaperApply")));
			}

			async Task PickCalibrationRegionAsync(string key, double bottomOffset)
			{
				var previous = _bookmarkPick;
				bool reopenedDialog = false;
				void OnReopened(ContentDialog _, ContentDialogOpenedEventArgs __) => reopenedDialog = true;
				dialog.Opened += OnReopened;
				try
				{
					Invoke(Find<Button>(host, key));
					await RegionWaitAsync(() => _bookmarkPick != null && !ReferenceEquals(_bookmarkPick, previous), "calibration picker started for " + key);
					var frame = _bookmarkReferenceFrame!.Value;
					var region = new PdfRect(frame.DisplayWidth - 220, frame.DisplayHeight - bottomOffset, 90, 12);
					RegionCheck(_bookmarkPick!.TrySetResult(RegionBookmarkLayout.FromDisplay(region, frame)), "calibration picker accepted " + key);
					await RegionWaitAsync(() => reopenedDialog, "editor reopened after positioning " + key);
				}
				finally
				{
					dialog.Opened -= OnReopened;
				}
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(evidence, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static DrawingInfoTemplate Source(string name, double width, double height, double unit, double x)
			=> new()
			{
				Name = name, DefinitionPaper = new DrawingTemplatePaper(width > 1000 ? "A0" : "A1", width, height, width, height, 0, unit),
				Fields = [new DrawingInfoField("revision", "版本", new PdfRect(x, -30, 20, 7), Pattern: "^[A-Z]$")],
				RevisionHistory = new DrawingRevisionHistoryTemplate(new PdfRect(-75, -65, 25, 15))
			};
	}
}
