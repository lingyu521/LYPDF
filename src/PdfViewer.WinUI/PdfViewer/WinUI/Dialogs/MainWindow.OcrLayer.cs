// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private async Task<int> ChangeOcrTextLayerAsync(TabSession session, PdfDocument doc, int version,
        int page, OcrResult? result, CancellationToken token, Action committed, IProgress<int>? progress = null)
    {
        if (doc.HasSignatures || _saveRunning || _historyRunning || _pageEditInFlight || _documentOutputBusy ||
            _stagedEdits.ContainsKey(doc) || _shutdownRequested)
            throw new OperationCanceledException();
        DocumentHistoryFrame before;
        byte[] updated;
        int changes = 0;
        await _gate.WaitAsync(token);
        try
        {
            if (doc.IsDisposed || session != _s || session.Doc != doc || doc.ContentVersion != version)
                throw new OperationCanceledException();
            byte[] original = await Task.Run(() => SnapshotBytes(doc) ??
                throw new IOException(UiText.L("无法建立撤销快照。")), token);
            before = CaptureDocumentHistoryFrame(session, original);
            updated = await Task.Run(() =>
            {
                using var copy = new PdfDocument(original, doc.FilePath);
                int start = page < 0 ? 0 : page;
                int end = page < 0 ? copy.PageCount : page + 1;
                for (int i = start; i < end; ++i)
                {
                    changes += PdfOcrTextLayer.Edit(copy, i, result, token);
                    progress?.Report(i - start + 1);
                }
                if (changes == 0) return original;
                token.ThrowIfCancellationRequested();
                return SnapshotBytes(copy) ?? throw new IOException(UiText.L("无法保存 OCR 文字层。"));
            }, token);
        }
        finally { _gate.Release(); }

        token.ThrowIfCancellationRequested();
        if (changes == 0) return 0;
        var after = before with { Pdf = updated };
        string label = result == null ? UiText.L("删除 OCR 文字层") : UiText.L("添加 OCR 文字层");
        await RestoreDocumentHistoryFrameAsync(session, after, doc, version, () =>
        {
            committed();
            session.Undo.RegisterHeavyType(typeof(DocumentSnapshotCommand));
            session.Undo.Push(new DocumentSnapshotCommand(label,
                () => RestoreOcrAsync(after), () => RestoreOcrAsync(before)));
            SyncTabs();
        }, cancellation: token, preserveCurrentPage: true);
        await RefreshPageTextAsync();
        return changes;

        async Task RestoreOcrAsync(DocumentHistoryFrame frame)
        {
            await RestoreDocumentHistoryFrameAsync(session, frame, preserveCurrentPage: true);
            await RefreshPageTextAsync();
        }

        async Task RefreshPageTextAsync()
        {
            if (!_shutdownRequested && _s == session && CursorModeNow == CursorMode.Select)
                await EnsureTextSnapshotAsync();
        }
    }

    private async Task DeleteOcrLayerAsync()
    {
        if (_doc == null || _ocrCancel != null || _saveRunning || _shutdownRequested || _overlayOn ||
            DialogHost.IsOpen || SignedDocumentEditingBlocked()) return;
        var session = _s;
        var doc = _doc;
        int page = _page, version = doc.ContentVersion;
        var scope = OutputChoice(UiText.L("应用页面"), UiText.L("当前页"), UiText.L("所有页"));
        scope.SelectedIndex = 0;
        var bar = new ProgressBar { Visibility = Visibility.Collapsed };
        var message = new TextBlock
        {
            MaxWidth = 410, TextWrapping = TextWrapping.Wrap,
            Text = UiText.L("仅移除 LYPDF 生成的隐形 OCR 文字，保留原图、原生文字和批注。可撤销，保存后写入文件。")
        };
        var dialog = new ContentDialog
        {
            Title = UiText.L("删除 OCR 文字层"), PrimaryButtonText = UiText.L("删除"),
            CloseButtonText = UiText.L("取消"), DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel { Spacing = 12, Children = { message, scope, bar } }
        };
        using var cancel = new CancellationTokenSource();
        bool done = false;
        Task? work = null;
        dialog.Closing += (_, _) => { if (!done) cancel.Cancel(); };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            e.Cancel = true;
            if (work != null) return;
            dialog.IsPrimaryButtonEnabled = scope.IsEnabled = false;
            bar.Visibility = Visibility.Visible;
            bar.Maximum = scope.SelectedIndex == 0 ? 1 : doc.PageCount;
            _ocrCancel = cancel;
            _ocrTask = work = DeleteAsync();
        };
        _ocrProgressDialog = dialog;
        try { await DialogHost.ShowAsync(dialog, RootGrid); }
        finally
        {
            try { if (work != null) await work; }
            finally
            {
                if (_ocrCancel == cancel) _ocrCancel = null;
                if (_ocrTask == work) _ocrTask = null;
                _ocrProgressDialog = null;
            }
        }

        async Task DeleteAsync()
        {
            try
            {
                var count = await ChangeOcrTextLayerAsync(session, doc, version, scope.SelectedIndex == 0 ? page : -1,
                    null, cancel.Token, () => done = true, new Progress<int>(n => bar.Value = n));
                TxtStatus.Text = count == 0 ? UiText.L("未找到 LYPDF 生成的 OCR 文字层。")
                    : UiText.L("已移除 OCR 文字层，可撤销。");
            }
            catch (OperationCanceledException) { TxtStatus.Text = UiText.L("操作已取消。"); }
            finally
            {
                done = true;
                if (dialog.IsLoaded) dialog.Hide();
            }
        }
    }
}
