// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private sealed record ReaderShortcut(string Id, string Group, string Title, string Default,
        Action Run, List<MenuFlyoutItem> Menus);

    private readonly Dictionary<string, ReaderShortcut> _shortcutCommands = new();
    private Dictionary<string, string> _activeKeys = new();
    private readonly Dictionary<string, Func<bool>> _keysByGesture = new();
    private readonly List<KeyboardAccelerator> _readerKeys = new();

    private void RegisterKey(string id, MenuBarItem group, MenuFlyoutItem item, Action run, string initial)
    {
        if (_shortcutCommands.TryGetValue(id, out var existing))
            existing.Menus.Add(item);
        else
            _shortcutCommands.Add(id, new ReaderShortcut(id, group.Title, item.Text, initial, run, [item]));
    }

    private void InitializeReaderShortcuts()
    {
        void Bind(string id, MenuBarItem group, MenuFlyoutItem item, RoutedEventHandler handler, string initial)
        {
            RegisterKey(id, group, item, () =>
            {
                if (item is ToggleMenuFlyoutItem toggle) toggle.IsChecked = !toggle.IsChecked;
                handler(item, new RoutedEventArgs());
            }, initial);
        }

        void Extra(MenuBarItem menu, string id, string text, string initial, Action run)
        {
            var item = new MenuFlyoutItem { Text = UiText.L(text) };
            if (id.StartsWith("QuickFind", StringComparison.Ordinal)) Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, "Menu" + id);
            if (id is "MenuIssueTracker" or "MenuRevisionReview" or "MenuRecoverTextDrafts" or "MenuRecoveryCenter")
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
            if (id == "MenuPdfSearch")
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
                menu.Items.Insert(menu.Items.IndexOf(CmdMenuOpen) + 1, item);
            }
            else if (id == "MenuRecoveryCenter") menu.Items.Insert(menu.Items.IndexOf(MenuCloseFile), item);
            else menu.Items.Add(item);
            item.Click += (_, _) => run();
            RegisterKey(id, menu, item, run, initial);
        }

        MenuPrint.Text = UiText.L("打印 PDF…");
        MenuAnnotationPasteInPlace.Text = UiText.L("原位粘贴批注");
        CmdMenuCopy.KeyboardAcceleratorTextOverride = "Ctrl+C";
        MenuAnnotationPaste.KeyboardAcceleratorTextOverride = "Ctrl+V";
        MenuAnnotationPasteInPlace.KeyboardAcceleratorTextOverride = "Ctrl+Shift+V";
        Bind("MenuNewBlankPdf", FileCommands, MenuNewBlankPdf, MenuNewBlankPdf_Click, "Ctrl+N");
        Bind("MenuOpen", FileCommands, CmdMenuOpen, MenuOpen_Click, "Ctrl+O");
        Extra(FileCommands, "MenuPdfSearch", "快速搜索 PDF…", "Ctrl+Shift+F", () => ShowPdfSearch(null));
        Bind("MenuSave", FileCommands, MenuSave, MenuSave_Click, "Ctrl+S");
        Bind("MenuSaveAsPdf", FileCommands, MenuSaveAsPdf, MenuSaveAsPdf_Click, "Ctrl+Shift+S");
        Bind("MenuRepackAnnotationCopy", FileCommands, CmdMenuRepackAnnotationCopy, MenuRepackAnnotationCopy_Click, "");
        Bind("MenuLegacyAnnotationCopy", FileCommands, CmdMenuLegacyAnnotationCopy, MenuLegacyAnnotationCopy_Click, "");
        Bind("MenuCloseFile", FileCommands, MenuCloseFile, MenuCloseFile_Click, "Ctrl+W");
        Bind("MenuCombine", FileCommands, MenuCombine, MenuCombine_Click, "");
        Bind("MenuSplit", FileCommands, MenuSplit, MenuSplit_Click, "");
        Bind("MenuReplacePages", FileCommands, MenuReplacePages, MenuReplacePages_Click, "");
        Bind("MenuPrint", FileCommands, MenuPrint, MenuPrint_Click, "Ctrl+P");
        Bind("MenuExportImages", FileCommands, CmdMenuExportImages, MenuExportImages_Click, "");
        Bind("MenuRasterPdf", FileCommands, CmdMenuRasterPdf, MenuRasterPdf_Click, "");
        Bind("MenuExportCad", FileCommands, MenuExportCad, MenuExportCad_Click, "");
        Bind("MenuSettings", FileCommands, MenuSettings, MenuSettings_Click, "Ctrl+K");
        Bind("MenuExit", FileCommands, CmdMenuExit, MenuExit_Click, "Ctrl+Q");
        Bind("MenuUndo", EditCommands, CmdMenuUndo, MenuUndo_Click, "Ctrl+Z");
        Bind("MenuRedo", EditCommands, CmdMenuRedo, MenuRedo_Click, "Ctrl+Y");
        Bind("FormatPainter", EditCommands, MenuFormatPainter, FormatPainter_Click, "Ctrl+Shift+C");
        Bind("MenuToggleContentEditing", AdvancedEditMenu, CmdMenuToggleContentEditing, MenuToggleContentEditing_Click, "Ctrl+Shift+E");
        Bind("MenuInsertImage", AdvancedEditMenu, MenuInsertImageAdvanced, MenuInsertImage_Click, "");
        Bind("MenuEraseRectangle", AdvancedEditMenu, CmdMenuEraseRectangle, MenuEraseRectangle_Click, "");
        Bind("MenuErasePolygon", AdvancedEditMenu, CmdMenuErasePolygon, MenuErasePolygon_Click, "");
        Bind("MenuColorProcess", AdvancedEditMenu, CmdMenuColorProcess, MenuColorProcess_Click, "Ctrl+Alt+C");
        Bind("RegionColorWithin", AdvancedEditMenu, CmdRegionColorWithin, RegionColorWithin_Click, "");
        Bind("RegionColor", AdvancedEditMenu, CmdRegionColor, RegionColor_Click, "");
        Bind("MenuSnapshot", AdvancedEditMenu, CmdMenuSnapshot, MenuSnapshot_Click, "G");
        Bind("MenuSinglePage", ViewMenu, MenuSinglePage, MenuSinglePage_Click, "Ctrl+4");
        Bind("MenuFacingPages", ViewMenu, MenuFacingPages, MenuFacingPages_Click, "Ctrl+5");
        Bind("MenuContinuousReading", ViewMenu, MenuContinuousReading, MenuContinuousReading_Click, "Ctrl+6");
        Bind("MenuFitW", ViewMenu, CmdMenuFitW, MenuFitW_Click, "Ctrl+1");
        Bind("MenuFitPage", ViewMenu, CmdMenuFitPage, MenuFitPage_Click, "Ctrl+2");
        Bind("MenuRotate", ViewMenu, CmdMenuRotate, MenuRotate_Click, "Ctrl+R");
        Bind("MenuRotateCcw", ViewMenu, CmdMenuRotateCcw, MenuRotateCcw_Click, "Ctrl+Shift+R");
        Bind("MenuDisableLineWeights", ViewMenu, MenuDisableLineWeights, MenuDisableLineWeights_Click, "");
        Bind("DocRotateLeft", DocumentMenu, MenuDocRotateLeft, DocRotateLeft_Click, "");
        Bind("DocRotateRight", DocumentMenu, MenuDocRotateRight, DocRotateRight_Click, "");
        Bind("BtnBookmarkPageLabels", DocumentMenu, CmdBtnBookmarkPageLabels, BtnBookmarkPageLabels_Click, "");
        Bind("MenuPageNumbers", DocumentMenu, CmdMenuPageNumbers, MenuPageNumbers_Click, "");
        Bind("MenuHeaderFooter", DocumentMenu, CmdMenuHeaderFooter, MenuHeaderFooter_Click, "");
        Bind("MenuRemoveHeaderFooter", DocumentMenu, CmdMenuRemoveHeaderFooter, MenuRemoveHeaderFooter_Click, "");
        Bind("MenuWatermark", DocumentMenu, CmdMenuWatermark, MenuWatermark_Click, "");
        Bind("MenuRemoveWatermark", DocumentMenu, CmdMenuRemoveWatermark, MenuRemoveWatermark_Click, "");
        Bind("MenuSignatures", DocumentMenu, CmdMenuSignatures, MenuSignatures_Click, "");
        Bind("MenuCompareB", DocumentMenu, CmdMenuCompareB, MenuCompareB_Click, "Ctrl+Shift+O");
        Bind("MenuCycleOverlayMode", DocumentMenu, CmdMenuCycleOverlayMode, MenuCycleOverlayMode_Click, "");
        Bind("MenuExportOverlay", DocumentMenu, CmdMenuExportOverlay, MenuExportOverlay_Click, "Ctrl+E");
        Bind("MenuExportOverlayVector", DocumentMenu, CmdMenuExportOverlayVector, MenuExportOverlayVector_Click, "");
        Bind("MenuExitOverlay", DocumentMenu, CmdMenuExitOverlay, MenuExitOverlay_Click, "");
        Extra(DrawingMenu, "MenuRevisionReview", "整册换版核对…", "", () => RunWindowCommand(ShowRevisionReviewAsync));
        Extra(AnnotationMenu, "MenuIssueTracker", "问题清单…", "", () => RunWindowCommand(ShowIssueTrackerAsync));
        Extra(FileCommands, "MenuRecoveryCenter", DraftText("恢复中心…", "Recovery center…"), "", () => RunWindowCommand(() => ShowRecoveryCenterAsync()));
        Extra(HelpCommands, "MenuRecoverTextDrafts", "找回原文草稿…", "", () => RunWindowCommand(() => ShowRecoveryCenterAsync(RecoveryPage.Drafts)));
        Bind("MenuDrawingInfo", DrawingMenu, MenuDrawingTemplate, MenuDrawingInfo_Click, "");
        Bind("DrawingRename", DrawingMenu, MenuDrawingRename, DrawingRename_Click, "");
        Bind("MenuDrawingDirectory", DrawingMenu, MenuDrawingDirectory, MenuDrawingDirectory_Click, "");
        Bind("MenuInsertImage", AnnotationMenu, MenuInsertImageAnnotation, MenuInsertImage_Click, "");
        Bind("FormatPainter", AnnotationMenu, MenuAnnotationFormatPainter, FormatPainter_Click, "Ctrl+Shift+C");
        NameReviewCommand(MenuReviewSplit, BtnReviewSplit, ReviewMode.Split);
        Bind("MenuReviewSplit", DrawingMenu, MenuReviewSplit, DrawingReview_Click, "");
        NameReviewCommand(MenuReviewLens, BtnReviewLens, ReviewMode.Lens);
        Bind("MenuReviewLens", DrawingMenu, MenuReviewLens, DrawingReview_Click, "");
        NameReviewCommand(MenuReviewOverlay, BtnReviewOverlay, ReviewMode.Overlay);
        Bind("MenuReviewOverlay", DrawingMenu, MenuReviewOverlay, DrawingReview_Click, "");
        NameLayerCommand(MenuLayerOn, BtnLayerOn, DraftText("图层全开", "Show all layers"));
        Bind("MenuLayerOn", DrawingMenu, MenuLayerOn, LayerTool_Click, "");
        NameLayerCommand(MenuLayerOff, BtnLayerOff, DraftText("图层全关", "Hide all layers"));
        Bind("MenuLayerOff", DrawingMenu, MenuLayerOff, LayerTool_Click, "");
        NameLayerCommand(MenuLayerHide, BtnLayerHide, DraftText("点选对象关闭图层", "Pick object to hide layer"));
        Bind("MenuLayerHide", DrawingMenu, MenuLayerHide, LayerTool_Click, "");
        NameLayerCommand(MenuLayerIsolate, BtnLayerIsolate, DraftText("点选对象隔离图层", "Pick object to isolate layer"));
        Bind("MenuLayerIsolate", DrawingMenu, MenuLayerIsolate, LayerTool_Click, "");
        NameLayerCommand(MenuLayerTint, BtnLayerTint, DraftText("点选对象染色图层", "Pick object to recolor layer"));
        Bind("MenuLayerTint", DrawingMenu, MenuLayerTint, LayerTool_Click, "");
        Bind("MenuConvertShx", DrawingMenu, MenuConvertShx, MenuConvertShx_Click, "");
        Bind("MenuCleanShx", DrawingMenu, MenuCleanShx, MenuCleanShx_Click, "");
        CmdMenuMigrateAnnotations.Text = DraftText("批注迁移…", "Migrate annotations…");
        Bind("MenuMigrateAnnotations", AnnotationMenu, CmdMenuMigrateAnnotations, MenuMigrateAnnotations_Click, "");
        Bind("MenuFlattenPage", AnnotationMenu, CmdMenuFlattenPage, MenuFlattenPage_Click, "");
        Bind("MenuFlattenBatch", AnnotationMenu, CmdMenuFlattenBatch, MenuFlattenBatch_Click, "");
        Bind("MenuFlattenAll", AnnotationMenu, CmdMenuFlattenAll, MenuFlattenAll_Click, "");
        Bind("BtnClearAnnots", AnnotationMenu, CmdBtnClearAnnots, BtnClearAnnots_Click, "");
        Bind("MenuSnapContent", AnnotationMenu, MenuSnapContent, MenuSnapContent_Click, "");
        Bind("MeasurementCalibrate", MeasureCommands, CmdMeasurementCalibrate, MeasurementCalibrate_Click, "");
        Bind("MeasurementScale", MeasureCommands, MenuMeasureScale, MeasurementScale_Click, "");
        Bind("MeasurementSettings", MeasureCommands, CmdMeasurementSettings, MeasurementSettings_Click, "");
        Bind("MeasurementStartLength", MeasureCommands, CmdMeasurementStartLength, MeasurementStart_Click, "M");
        Bind("MeasurementStartHorizontal", MeasureCommands, CmdMeasurementStartHorizontal, MeasurementStart_Click, "");
        Bind("MeasurementStartVertical", MeasureCommands, CmdMeasurementStartVertical, MeasurementStart_Click, "");
        Bind("MeasurementStartPolylength", MeasureCommands, MenuMeasurePolylength, MeasurementStart_Click, "");
        Bind("MeasurementStartPerimeter", MeasureCommands, MenuMeasurePerimeter, MeasurementStart_Click, "");
        Bind("MeasurementStartArea", MeasureCommands, MenuMeasureArea, MeasurementStart_Click, "Shift+M");
        Bind("MeasurementStartAngle", MeasureCommands, MenuMeasureAngle, MeasurementStart_Click, "");
        Bind("MeasurementEdit", MeasureCommands, CmdMeasurementEdit, MeasurementEdit_Click, "");
        Bind("MenuNewWindow", WindowMenu, CmdMenuNewWindow, MenuNewWindow_Click, "Ctrl+Shift+N");
        Bind("MenuDocList", WindowMenu, MnuDocList, MenuDocList_Click, "Ctrl+Shift+W");
        Bind("MenuPrevTab", WindowMenu, CmdMenuPrevTab, MenuPrevTab_Click, "Ctrl+Shift+Tab");
        Bind("MenuNextTab", WindowMenu, CmdMenuNextTab, MenuNextTab_Click, "Ctrl+Tab");
        Bind("MenuOpenLogFolder", HelpCommands, CmdMenuOpenLogFolder, MenuOpenLogFolder_Click, "");
        Bind("MenuRecoverDocuments", HelpCommands, CmdMenuRecoverDocuments, MenuRecoverDocuments_Click, "");
        Bind("MenuCheckUpdates", HelpCommands, MenuCheckUpdates, MenuCheckUpdates_Click, "");
        Bind("MenuAbout", HelpCommands, CmdMenuAbout, MenuAbout_Click, "");
        EditCommands.Items.Add(new MenuFlyoutSeparator());
        Extra(EditCommands, "SelectPageText", "全选本页文字", "Ctrl+A", () => RunWindowCommand(async () =>
        {
            if (DocumentKeyboardEditingFocus() || ClipboardListFocus()) return;
            var doc = _doc;
            int page = _page;
            SetCursorMode(CursorMode.Select);
            await EnsureTextSnapshotAsync();
            if (_doc != doc || _page != page) return;
            if (_textSnap is { Count: > 0 } text) ApplySelection(text, 0, text.Count);
            else if (OcrSelectableLines().LastOrDefault() is { } last)
            {
                _ocrTextAnchor = 0;
                _ocrTextCursor = last.Start + last.Elements.Length - 1;
                BtnCopy.IsEnabled = true;
                RedrawOcrOverlay();
            }
        }));
        Extra(EditCommands, "Find", "查找文本", "Ctrl+F", FocusFindInput);
        Extra(EditCommands, "FindNext", "查找下一个", "F3", () => BtnFindNext_Click(null, null));
        Extra(EditCommands, "FindPrevious", "查找上一个", "Shift+F3", () => BtnFindPrevious_Click(null, null));
        ViewMenu.Items.Add(new MenuFlyoutSeparator());
        Extra(ViewMenu, "ZoomIn", "放大", "Ctrl++", () => BtnZoomIn_Click(null, null));
        Extra(ViewMenu, "ZoomOut", "缩小", "Ctrl+-", () => BtnZoomOut_Click(null, null));
        Extra(ViewMenu, "ActualSize", "实际大小", "Ctrl+0", () => SetZoom(1));
        Extra(ViewMenu, "PrevPage", "上一页", "PgUp", () => BtnPrev_Click(null, null));
        Extra(ViewMenu, "NextPage", "下一页", "PgDn", () => BtnNext_Click(null, null));
        Extra(ViewMenu, "FirstPage", "第一页", "Home", () => JumpDocumentBoundary(false));
        Extra(ViewMenu, "LastPage", "最后一页", "End", () => JumpDocumentBoundary(true));
        Extra(DocumentMenu, "InsertPages", "插入 PDF 页面…", "Insert", () => RunWindowCommand(InsertDocumentByKeyboardAsync));
        Extra(ViewMenu, "GoToPage", "跳转到页码", "Ctrl+J", () =>
        {
            if (_doc == null) return;
            PageJumpBox.Focus(FocusState.Keyboard);
            PageJumpBox.SelectAll();
        });
        ViewMenu.Items.Add(new MenuFlyoutSeparator());
        Extra(ViewMenu, "QuickFind", "快速找图…", "Ctrl+Shift+J", () => RunWindowCommand(ShowQuickFindAsync));
        Extra(ViewMenu, "QuickFindBack", "后退", "", () => MoveQuickFindHistory(false));
        Extra(ViewMenu, "QuickFindForward", "前进", "", () => MoveQuickFindHistory(true));
        Extra(ViewMenu, "Select", "选择指针", "V", () => SetCursorMode(CursorMode.Select));
        Extra(ViewMenu, "Hand", "抓手", "B", () => SetCursorMode(CursorMode.Hand));
        AnnotationMenu.Items.Add(new MenuFlyoutSeparator());
        Extra(AnnotationMenu, "Group", "组合批注", "Ctrl+G", () => GroupSelectedAnnotations());
        Extra(AnnotationMenu, "Ungroup", "取消组合", "Ctrl+Shift+G", () => UngroupSelectedAnnotations());
        for (int i = 1; i <= 9; i++)
        {
            int index = i - 1;
            string id = "Tab" + i;
            _shortcutCommands.Add(id, new ReaderShortcut(id, WindowMenu.Title, UiText.LF($"第 {i} 个标签页"),
                "Alt+" + i, () => ActivateTabByIndex(index), []));
        }
        ApplyReaderShortcuts();
    }

    private string ShortcutLabel(string id) => _activeKeys.GetValueOrDefault(id, "");

    private void ApplyReaderShortcuts()
    {
        foreach (var old in _readerKeys) RootGrid.KeyboardAccelerators.Remove(old);
        _readerKeys.Clear();
        _keysByGesture.Clear();
        _activeKeys = ShortcutKey.Resolve(_shortcutCommands.ToDictionary(p => p.Key, p => p.Value.Default),
            _viewerPreferences.Shortcuts);
        foreach (var command in _shortcutCommands.Values)
        {
            string label = ShortcutLabel(command.Id);
            foreach (var menu in command.Menus) menu.KeyboardAcceleratorTextOverride = label;
            if (!ShortcutKey.TryParse(label, out var key)) continue;
            Add(command, key);
            if (key.Key is 187 or 189) Add(command, key with { Key = key.Key == 187 ? 107 : 109 });
        }
        var lasso = ShortcutLabel("Lasso");
        ToolTipService.SetToolTip(TglAnnotationLasso, UiText.L("套索选择") + (lasso == "" ? "" : $" ({lasso})"));

        void Add(ReaderShortcut command, ShortcutKey key)
        {
            var binding = new KeyboardAccelerator { Key = (VirtualKey)key.Key, Modifiers = (VirtualKeyModifiers)key.Modifiers };
            bool Run()
            {
                if (_shutdownRequested || DialogHost.IsOpen || _saveRunning || _historyRunning ||
                    _pageEditInFlight || _restoreInFlight > 0 || _documentOutputBusy ||
                    (command.Menus.Count > 0 && !command.Menus.Any(item => item.IsEnabled))) return false;
                if (command.Id == "SelectPageText" && (ClipboardListFocus() ||
                    FocusManager.GetFocusedElement(RootGrid.XamlRoot) is ListViewBase or Microsoft.UI.Xaml.Controls.Primitives.SelectorItem)) return false;
                if (DocumentKeyboardEditingFocus() &&
                    ((key.Modifiers & (ShortcutKey.Ctrl | ShortcutKey.Alt)) == 0 ||
                     command.Id is "SelectPageText" or "MenuUndo" or "MenuRedo" or "FormatPainter" or "Group" or "Ungroup" or "QuickFind" or "QuickFindBack" or "QuickFindForward" or "MenuIssueTracker" or "MenuRevisionReview" or "MenuRecoverTextDrafts" or "MenuRecoveryCenter" ||
                     command.Id.StartsWith("Tool.", StringComparison.Ordinal))) return false;
                if (_doc == null && command.Id is not ("MenuNewBlankPdf" or "MenuPdfSearch" or "MenuOpen" or "MenuSettings" or
                    "MenuExit" or "MenuNewWindow" or "MenuCombine" or "MenuFlattenBatch" or "MenuCheckUpdates" or "MenuAbout" or "MenuIssueTracker" or
                    "MenuRecoverDocuments" or "MenuRecoverTextDrafts" or "MenuRecoveryCenter" or "MenuOpenLogFolder" or "MenuNextTab" or "MenuPrevTab" or "MenuDocList")
                    && !command.Id.StartsWith("Tab", StringComparison.Ordinal)) return false;
                ClearCopiedSnapshotOutline();
                command.Run();
                return true;
            }
            if (key.Key is not (107 or 109)) _keysByGesture[key.ToString()] = Run;
            if (key.Key is 33 or 34 or 35 or 36 or 45) return;
            binding.Invoked += (_, args) =>
            {
                if (!args.Handled && Run()) args.Handled = true;
            };
            RootGrid.KeyboardAccelerators.Add(binding);
            _readerKeys.Add(binding);
        }
    }
}
