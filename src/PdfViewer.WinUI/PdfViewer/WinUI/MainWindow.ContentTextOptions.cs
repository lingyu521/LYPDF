// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private ComboBox? _widthMode;
    private Button? _finishText;
    private Border? _widthGrip;
    private (uint Id, PdfPoint Start, double Width)? _widthDrag;
    private string? _fallbackFamily;
    private string? _missingGlyphs;
    private PdfTextLayoutWarning _layoutWarning;
    private PdfTextWidthMode WidthChoice => (PdfTextWidthMode)(_widthMode?.SelectedIndex ?? 0);
    private string? DraftFont => _fallbackFamily ?? (_contentFontChanged ? _contentEditFont?.SelectedItem as string : null);

    private sealed class LayoutReview(PdfTextLayoutWarning flags) : Exception
    {
        public PdfTextLayoutWarning Flags => flags;
    }

    private ContentDraftHistory? _draftHistory;
    private Button? _asTextAnnotation;
    private Button? _nextContentText;

    private void SelectNextVisibleText()
    {
        if (_contentEditBusy || _contentTextLoading || _contentTextEditor != null || _contentEditDrag != null ||
            _saveRunning || _historyRunning || _pageEditInFlight || _documentOutputBusy || _closePromptActive ||
            _pendingOpenRequests != 0 || DialogHost.IsOpen || _contentIndex == null || !ContentEditTargetCurrent() ||
            _contentEditFilter?.SelectedIndex > 1 || SignedDocumentEditingBlocked()) return;
        var r = Scroller.TransformToVisual(SelectionLayer).TransformBounds(
            new Windows.Foundation.Rect(0, 0, Scroller.ViewportWidth, Scroller.ViewportHeight));
        var view = new PdfRect(r.X * .75, r.Y * .75, r.Width * .75, r.Height * .75);
        var next = _contentIndex.NextText(view, _contentEditSelected);
        if (next == null)
        {
            TxtStatus.Text = FlatText("当前视口没有可选择的原文。", "No selectable page text in this view.");
            return;
        }
        _previousContentClick = null;
        ResetContentTransform();
        _contentEditSelected = next;
        UpdateContentEditButtons();
        RefreshContentEditGeometry();
        TxtStatus.Text = _contentEditSelectionText.Text;
    }

    private TextBlock? _draftReadout;

    // Native editor foreground is transparent. While the PDF preview cannot be
    // shown, echo only the vicinity of the caret, never the full document.
    private void ShowDraftReadout(bool visible)
    {
        if (_draftReadout == null) return;
        if (!visible || _contentTextEditor is not { } editor)
        {
            _draftReadout.Text = "";
            _draftReadout.Visibility = Visibility.Collapsed;
            return;
        }
        string text = editor.Text;
        int caret = Math.Clamp(editor.SelectionStart + editor.SelectionLength, 0, text.Length);
        int start = Math.Max(0, caret - 32), end = Math.Min(text.Length, caret + 24);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        _draftReadout.Text = UiText.L("草稿") + "  " + (start > 0 ? "…" : "") +
            text[start..end].Replace('\r', ' ').Replace('\n', ' ') + (end < text.Length ? "…" : "");
        _draftReadout.Visibility = Visibility.Visible;
    }
    private bool _replayingDraft;
    private bool _draftPrompt;

    private bool BlockDraftNavigation()
    {
        if (_contentTextEditor == null && !_contentTextLoading && !_draftPrompt) return false;
        TxtStatus.Text = FlatText("原文尚在编辑。请先完成或取消，当前草稿已保留在编辑框中。",
            "Finish or cancel text editing first. Your draft remains in the editor.");
        return true;
    }

    private enum DraftChoice { Apply, Discard, Delete, Save }

    private async Task<bool> ConfirmDraftAsync(DraftChoice choice)
    {
        if (_contentTextEditor is not { } editor || _contentTextIme?.IsActive == true ||
            !ContentEditTargetCurrent() || _contentEditBusy || _widthDrag != null || _draftPrompt || DialogHost.IsOpen) return false;
        var generation = _contentEditGeneration;
        var text = editor.Text;
        var dialog = new ContentDialog
        {
            Title = FlatText("原文编辑尚未完成", "Unfinished text edit"),
            Content = choice switch
            {
                DraftChoice.Discard => FlatText("放弃本次草稿及其恢复记录？原文不变。", "Discard this draft and its recovery record? The original text will not change."),
                DraftChoice.Delete => FlatText("文字已清空。确认后将删除所选原文对象，可撤销。", "The text is empty. Delete the selected text object? You can undo this."),
                DraftChoice.Save => FlatText("将本次原文修改应用到当前文档并继续保存？", "Apply the text edit to this document and continue saving?"),
                _ => FlatText("将本次原文修改应用到当前文档后继续？仍需保存 PDF。", "Apply the edit to this document and continue? The PDF will still need saving.")
            },
            PrimaryButtonText = choice switch
            {
                DraftChoice.Discard => FlatText("放弃草稿", "Discard draft"),
                DraftChoice.Delete => FlatText("删除原文", "Delete text"),
                DraftChoice.Save => FlatText("应用并保存", "Apply and save"),
                _ => FlatText("应用并继续", "Apply and continue")
            },
            CloseButtonText = FlatText("继续编辑", "Keep editing"),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, "ContentDraftConfirm");
        _draftPrompt = true;
        try
        {
            var result = await DialogHost.ShowAsync(dialog, RootGrid);
            if (!ReferenceEquals(editor, _contentTextEditor) || !ContentEditTargetCurrent(generation) ||
                _contentEditBusy || _contentTextIme?.IsActive == true || text != editor.Text) return false;
            if (result == ContentDialogResult.Primary) return true;
            editor.Focus(FocusState.Programmatic);
            return false;
        }
        finally { _draftPrompt = false; }
    }

    private async Task CancelOriginalDraftAsync()
    {
        if (_contentTextEditor == null || _contentTextIme?.IsActive == true || _contentEditBusy || _draftPrompt ||
            _widthDrag != null || (ContentTextHasChanges() && !await ConfirmDraftAsync(DraftChoice.Discard))) return;
        DiscardTextDraftProtection();
        CancelContentText();
        Scroller.Focus(FocusState.Programmatic);
    }

    private async Task<bool> LeaveOriginalDraftAsync(bool saving, Action<PdfDocument>? committed = null)
    {
        if (_contentTextEditor is not { } editor || _draftPrompt || _contentTextIme?.IsActive == true ||
            _widthDrag != null || _contentEditBusy || !ContentEditTargetCurrent()) return false;
        if (ContentTextHasChanges())
        {
            if (string.IsNullOrWhiteSpace(editor.Text))
            {
                TxtStatus.Text = FlatText("原文已清空。请点「完成文字编辑」确认删除，或继续输入。",
                    "Text is empty. Use Finish text editing to confirm deletion, or keep typing.");
                return false;
            }
            if (_imageIntegrityBlocked || _layoutWarning != 0)
            {
                if (_imageIntegrityBlocked) TxtStatus.Text = _contentTextPreviewError ?? ImageIntegrityNotice();
                else ShowLayoutWarning(_layoutWarning);
                return false;
            }
            if (!await ConfirmDraftAsync(saving ? DraftChoice.Save : DraftChoice.Apply)) return false;
        }
        return await FinishReviewedTextAsync(0, committed: committed);
    }

    private void RecordDraft()
    {
        if (_draftHistory == null || _replayingDraft || _widthDrag != null || _contentTextIme?.IsActive == true ||
            _contentTextEditor is not { } editor || _contentPropertyUpdating) return;
        _draftHistory.Record(new(editor.Text, editor.SelectionStart, editor.SelectionLength,
            WidthChoice, _contentParagraphWidth.Value, _contentTextActiveCaret < _contentTextFixedAnchor));
        UpdateTextDraftProtection(editor);
    }

    private void ChangeDraftHistory(TextBox editor, bool redo)
    {
        if (_contentTextIme?.IsActive == true || editor.IsReadOnly || _widthDrag != null || _contentEditBusy) return;
        RecordDraft();
        if (_draftHistory?.Step(redo) is not { } state) return;
        _replayingDraft = _contentPropertyUpdating = true;
        try
        {
            _widthMode.SelectedIndex = (int)state.Mode;
            _contentParagraphWidth.Value = state.Width;
            if (editor.Text != state.Text) editor.Text = state.Text;
            var (anchor, caret) = state.Selection();
            editor.Focus(FocusState.Programmatic);
            editor.Select(Math.Min(anchor, caret), Math.Abs(caret - anchor));
            _contentTextFixedAnchor = anchor;
            _contentTextActiveCaret = caret;
            _contentTextPreferredLine = -1;
        }
        finally { _replayingDraft = _contentPropertyUpdating = false; }
        UpdateTextWidth();
        ContentTextSelectionChanged();
        ScheduleContentTextPreview();
    }

    private void EndWidthDrag()
    {
        if (_widthDrag == null) return;
        _widthDrag = null;
        RecordDraft();
        ScheduleContentTextPreview();
    }

    private void BeginAlternativeAnnotation()
    {
        if (!ContentEditTargetCurrent() || _contentEditBusy || _contentTextLoading || _contentEditDrag != null ||
            _widthDrag != null || _contentTextIme?.IsActive == true || _inlineTextEditor != null ||
            _saveRunning || _pageEditInFlight || _historyRunning || _shutdownRequested || DialogHost.IsOpen ||
            SignedDocumentEditingBlocked() || _contentEditSelected is not { Kind: PdfContentKind.Text } selected) return;
        var (width, height) = _doc.GetPageSize(_page);
        var bounds = selected.Bounds;
        var spec = new AnnotSpec { Type = "text", Color = _annotStroke };
        ApplyAnnoDefault(spec);
        spec.Text = _contentTextEditor?.Text ?? (selected.TextRestriction == PdfTextEditRestriction.UnicodeMapping ? "" : selected.Text);
        double w = Math.Min(width, Math.Max(180, bounds.Width));
        double h = Math.Max(20, spec.TextBoxMinHeight);
        double y = bounds.Y + bounds.Height + 4;
        var start = new PdfPoint(Math.Clamp(bounds.X, 0, Math.Max(0, width - w)),
            Math.Clamp(y + h <= height ? y : bounds.Y - h - 4, 0, Math.Max(0, height - h)));
        spec.Pts = [start, start.Offset(w, h)];
        // Keep the original draft until the annotation editor accepts ownership.
        if (_contentTextEditor is { } editor) UpdateTextDraftProtection(editor);
        BeginInlineText(spec);
        if (!ReferenceEquals(_inlineTextSpec, spec) || _inlineTextEditor == null) return;
        _alternativeDraft = spec;
        BeginTextDraftAnnotation(spec);
        ExitContentEditing();
        TxtStatus.Text = UiText.L("原文未变。请编辑文字批注，Ctrl+Enter 完成，Esc 取消。");
    }

    private static double InitialTextWidth(PdfContentObject item)
    {
        if (item.TextBlockWidth > 0) return item.TextBlockWidth;
        double width = item.TextPlacement is { } p ? p.InkWidth * double.Hypot(p.XAxis.X, p.XAxis.Y) : 0;
        return Math.Max(.1, width > 0 ? width : item.Bounds.Width);
    }

    private static PdfContentObject DraftSource(PdfContentObject source, PdfTextWidthMode mode,
        double width, bool fallback) => source with
    {
        WidthMode = mode, FallbackOnly = fallback,
        TextBlockWidth = mode == PdfTextWidthMode.Fixed ? width : source.TextBlockWidth,
        ReflowText = mode == PdfTextWidthMode.Fixed
    };

    private void InitWidthChoice()
    {
        _widthMode = new ComboBox
        {
            Width = 100, Height = 32, MinHeight = 32, SelectedIndex = -1,
            ItemsSource = new[] { UiText.L("自动"), UiText.L("延伸"), UiText.L("固定") }
        };
        _widthMode.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(_widthMode, "ContentWidthMode");
        AutomationProperties.SetAutomationId(_contentParagraphWidth, "ContentWidth");
        ToolTipService.SetToolTip(_widthMode, UiText.L("自动按原段落排版。延伸仅手动换行，固定按给定宽度换行。"));
        _contentEditTextProperties.Children.Add(_widthMode);
        _widthMode.SelectionChanged += (_, _) =>
        {
            if (_contentPropertyUpdating || _contentTextEditor == null) return;
            UpdateTextWidth();
        };
        _contentParagraphWidth.ValueChanged += (_, _) =>
        {
            if (_contentPropertyUpdating || _contentTextEditor == null) return;
            if (WidthChoice != PdfTextWidthMode.Fixed) _widthMode.SelectedIndex = (int)PdfTextWidthMode.Fixed;
            else UpdateTextWidth();
        };
    }

    private void UpdateTextWidth()
    {
        if (_contentTextEditor == null || _contentTextDetail == null) return;
        ShowLayoutWarning(0);
        bool fixedWidth = WidthChoice == PdfTextWidthMode.Fixed;
        _contentParagraphWidthOverride = fixedWidth && double.IsFinite(_contentParagraphWidth.Value) && _contentParagraphWidth.Value > 0 ? _contentParagraphWidth.Value : null;
        _contentTextEditor.TextWrapping = fixedWidth ||
            (WidthChoice == PdfTextWidthMode.Auto && _contentTextDetail.TextLines.Count > 0)
            ? TextWrapping.Wrap : TextWrapping.NoWrap;
        RecordDraft();
        PositionContentTextEditor();
        if (_widthDrag == null) ScheduleContentTextPreview();
    }

    private void PositionWidthGrip(PdfContentObject detail)
    {
        if (detail.TextPlacement is not { } p || _contentTextCanvas == null) return;
        if (_widthGrip == null)
        {
            var grip = _widthGrip = new Border
            {
                Width = 10, Height = 18, CornerRadius = new CornerRadius(3),
                Background = ContractBrush("Accent")
            };
            Canvas.SetZIndex(grip, 5);
            AutomationProperties.SetAutomationId(grip, "ContentWidthGrip");
            ToolTipService.SetToolTip(grip, UiText.L("拖动调整宽度并自动换行"));
            _contentTextCanvas.Children.Add(grip);
            grip.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                if (_contentEditBusy || _contentTextIme?.IsActive == true ||
                    !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || !grip.CapturePointer(e.Pointer)) return;
                var (x, y) = ToPagePt(e.GetCurrentPoint(ContentHost).Position);
                _widthDrag = (e.Pointer.PointerId, new PdfPoint(x,y), _contentParagraphWidth.Value);
            };
            grip.PointerMoved += (_, e) =>
            {
                if (_widthDrag is not { } drag || drag.Id != e.Pointer.PointerId ||
                    _contentTextDetail?.TextPlacement is not { } placement || _contentEditBusy) return;
                var axis = placement.XAxis;
                var (x,y) = ToPagePt(e.GetCurrentPoint(ContentHost).Position);
                double change = ((x - drag.Start.X) * axis.X + (y - drag.Start.Y) * axis.Y) /
                    Math.Max(.00001, double.Hypot(axis.X, axis.Y));
                if (double.IsFinite(change)) _contentParagraphWidth.Value = Math.Clamp(
                    Math.Round(drag.Width + change, 2), _contentParagraphWidth.Minimum, _contentParagraphWidth.Maximum);
                e.Handled = true;
            };
            grip.PointerReleased += (_, e) =>
            {
                if (_widthDrag?.Id != e.Pointer.PointerId) return;
                EndWidthDrag();
                grip.ReleasePointerCapture(e.Pointer);
                _contentTextEditor?.Focus(FocusState.Programmatic);
                e.Handled = true;
            };
            grip.PointerCaptureLost += (_, _) => EndWidthDrag();
        }
        double factor = (_contentParagraphWidthOverride ?? InitialTextWidth(detail)) /
            Math.Max(.00001, double.Hypot(p.XAxis.X, p.XAxis.Y));
        var end = ToDip(new PdfPoint(p.Baseline.X + factor * p.XAxis.X, p.Baseline.Y + factor * p.XAxis.Y));
        var start = ToDip(p.Baseline);
        double length = Math.Max(.00001, double.Hypot(end.X - start.X, end.Y - start.Y));
        Canvas.SetLeft(_widthGrip, end.X + 12 * (end.X - start.X) / length - 5);
        Canvas.SetTop(_widthGrip, end.Y + 12 * (end.Y - start.Y) / length - 9);
    }

    private static PdfTextLayoutWarning CheckDraftLayout(ContentPageIndex? index,
        PdfContentObject source, PdfTextEditGeometry geometry, double size, PdfPageBox page)
    {
        bool limited = index == null;
        var nearby = index?.Nearby(geometry, out limited) ?? Array.Empty<PdfContentObject>();
        var flags = PdfContentEditing.CheckTextLayout(source, geometry, size,
            new PdfRect(0, 0, page.Width, page.Height), nearby);
        return limited ? flags | PdfTextLayoutWarning.NearbyContent : flags;
    }

    private void ShowLayoutWarning(PdfTextLayoutWarning warning)
    {
        // Text, font, size, width and cancel all invalidate the last verified layout.
        if (warning == 0) _imageIntegrityBlocked = false;
        _layoutWarning = warning;
        if (_finishText == null) return;
        _finishText.Content = warning == 0 ? UiText.L("完成文字编辑") : UiText.L("确认应用");
        if (warning == 0) { ToolTipService.SetToolTip(_finishText, null); return; }
        var messages = new List<string>();
        if (warning.HasFlag(PdfTextLayoutWarning.OutsidePage)) messages.Add(UiText.L("超出页面"));
        if (warning.HasFlag(PdfTextLayoutWarning.ExceedsWidth)) messages.Add(UiText.L("超过设定宽度"));
        if (warning.HasFlag(PdfTextLayoutWarning.NearbyContent)) messages.Add(UiText.L("可能遮挡附近图文"));
        string message = string.Join(" · ", messages) + UiText.L("。请调整或点击「确认应用」。");
        ToolTipService.SetToolTip(_finishText, message);
        TxtStatus.Text = message;
    }
}
