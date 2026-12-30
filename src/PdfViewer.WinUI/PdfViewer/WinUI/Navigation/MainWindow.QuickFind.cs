// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Navigation;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    // A history belongs to one tab and one physical page order. Undo and
    // replacement may change that order even when the page count stays equal.
    private sealed class QuickFindVisits(PdfDocument document)
    {
        private readonly WeakReference<PdfDocument> _document = new(document);
        private readonly int _version = document.ContentVersion;
        internal readonly QuickFindHistory History = new(document.PageCount);

        internal bool Matches(PdfDocument current) =>
            _document.TryGetTarget(out var doc) && doc == current && current.ContentVersion == _version;
    }

    private readonly ConditionalWeakTable<TabSession, QuickFindVisits> _quickFindVisits = new();
    private bool _quickFindReplay;

    private QuickFindHistory QuickFindHistoryFor(TabSession session, PdfDocument document)
    {
        if (_quickFindVisits.TryGetValue(session, out var visits) && visits.Matches(document)) return visits.History;
        _quickFindVisits.Remove(session);
        visits = new QuickFindVisits(document);
        _quickFindVisits.Add(session, visits);
        return visits.History;
    }

    private void RecordQuickFindJump(int fromPage, int toPage)
    {
        if (_quickFindReplay || _shutdownRequested || _historyRunning || _pageEditInFlight ||
            _restoreInFlight > 0 || _overlayOn || EditingReview != null || _viewSession != _book.Active ||
            _book.Active is not { Doc: { IsDisposed: false } doc } session) return;
        QuickFindHistoryFor(session, doc).Record(fromPage, toPage);
    }

    private void SetQuickFindScrolledPage(int page)
    {
        // Passive scroll updates must not flood the back stack.
        bool previous = _quickFindReplay;
        _quickFindReplay = true;
        try { _page = page; }
        finally { _quickFindReplay = previous; }
    }

    private bool CanQuickFindHistory(bool forward) =>
        _book.Active is { Doc: { IsDisposed: false } doc } session && _viewSession == session &&
        !_overlayOn && EditingReview == null && _quickFindVisits.TryGetValue(session, out var visits) &&
        visits.Matches(doc) && visits.History.Target(session.CurrentPage, forward).HasValue;

    private bool QuickFindAvailable()
    {
        if (_shutdownRequested || DialogHost.IsOpen) return false;
        if (_book.Active?.Doc is not { IsDisposed: false, PageCount: > 0 })
        {
            TxtStatus.Text = UiText.L("请先打开 PDF。");
            return false;
        }
        // In particular, navigating must never accept a text draft, composition
        // or unfinished bookmark rename, even when invoked through a menu.
        if (_viewSession != _book.Active || _overlayOn || EditingReview != null || ContinuousInteractionInProgress ||
            _inlineTextEditor != null || _contentTextEditor != null || _bookmarkEditingItem != null ||
            _bookmarkPick != null || _documentInsertPending || _annotationAlignmentBusy || _closePromptActive ||
            _saveRunning || _historyRunning || _saveRecoveryActive || _restoreInFlight > 0 || _pageEditInFlight ||
            _contentEditBusy || _eraseInFlight || _flattenInFlight || _colorWorkflowRunning || _documentOutputBusy ||
            _layerEditBusy || _annotationApplyBusy || _pendingOpenRequests > 0)
        {
            TxtStatus.Text = UiText.L("请先完成或取消当前操作。");
            return false;
        }
        return true;
    }

    private bool QuickFindGoTo(int page)
    {
        var session = _s;
        var doc = session.Doc;
        if (doc == null || (uint)page >= (uint)doc.PageCount || _quickFindReplay) return false;
        _quickFindReplay = true;
        try
        {
            GoToPage(page);
            if (_s != session || session.Doc != doc || _page != page) return false;
            Scroller.Focus(FocusState.Programmatic);
            return true;
        }
        finally { _quickFindReplay = false; }
    }

    private void MoveQuickFindHistory(bool forward)
    {
        if (QuickFindAvailable() && CanQuickFindHistory(forward))
            QuickFindHistoryFor(_s, _doc!).Move(_page, forward, QuickFindGoTo);
    }

    private async Task ShowQuickFindAsync()
    {
        if (!QuickFindAvailable()) return;
        var session = _s;
        var document = session.Doc!;
        var history = QuickFindHistoryFor(session, document);
        var picker = new QuickFindDialog(this, session, document, history);
        await picker.ShowAsync();
        if (picker.Target is not int page || !picker.Current() || !QuickFindAvailable()) return;
        if (picker.Forward is bool forward)
        {
            if (history.Target(_page, forward) == page) MoveQuickFindHistory(forward);
            return;
        }
        int from = _page;
        if (QuickFindGoTo(page)) history.Record(from, page);
    }

    private sealed partial class QuickFindDialog(MainWindow owner, TabSession session, PdfDocument document,
        QuickFindHistory history)
    {
        private readonly int _activation = owner._tabActivationGeneration;
        private readonly int _version = document.ContentVersion;
        private readonly long _revision = session.AnnotationPreviewRevision;
        private readonly int _pageAtOpen = session.CurrentPage;
        private readonly List<OutlineItem>? _pending = session.PendingBookmarks;
        private List<BmItem>? _bookmarkSource;

        internal int? Target { get; private set; }
        internal bool? Forward { get; private set; }

        // Only managed identity checks here. The render worker calls this too.
        internal bool Current() => !owner._shutdownRequested && owner._book.Active == session &&
            owner._viewSession == session && owner._tabActivationGeneration == _activation &&
            session.Doc == document && !document.IsDisposed && document.ContentVersion == _version &&
            session.CurrentPage == _pageAtOpen && session.AnnotationPreviewRevision == _revision &&
            session.PendingBookmarks == _pending && (_bookmarkSource == null || owner._bookmarks == _bookmarkSource);

        private async Task<QuickFindIndex> ReadIndexAsync(CancellationToken token)
        {
            // Opening and switching tabs already load the bookmark tree. Wait
            // for that bounded reader instead of cloning a PDF or loading it again.
            for (int i = 0; session.BookmarkReadOperations > 0 && i < 50; i++)
            {
                await Task.Delay(40, token);
                if (!Current()) throw new OperationCanceledException();
            }
            var bookmarks = new List<QuickFindBookmark>();
            if (session.BookmarkReadOperations == 0 && (session.PendingBookmarks != null ||
                (session.BookmarkLoadError == null && session.SavedBookmarks != null)))
            {
                _bookmarkSource = owner._bookmarks;
                ReadLevel(_bookmarkSource, 0);
            }
            else _partial = true;

            var fields = new List<(int Page, string Text)>();
            int inspected = 0;
            const int maxInspected = 200_000;
            foreach (var (page, annotations) in session.AnnotsByPage)
            {
                foreach (var annotation in annotations)
                {
                    if (++inspected > maxInspected || fields.Count == QuickFindIndex.MaxFields) break;
                    if (QuickFindIndex.DrawingText(annotation) is { Length: > 0 } text) fields.Add((page, text));
                }
                if (inspected > maxInspected || fields.Count == QuickFindIndex.MaxFields)
                {
                    _partial = true;
                    break;
                }
            }

            // GetPageLabel reads a managed string array populated at open.
            // No page loads, text extraction, OCR, file access or native calls.
            return await Task.Run(() => QuickFindIndex.Build(document.PageCount, document.GetPageLabel,
                bookmarks, fields, token), token);

            void ReadLevel(List<BmItem> nodes, int depth)
            {
                if (depth > QuickFindIndex.MaxDepth) { _partial = true; return; }
                foreach (var item in nodes)
                {
                    if (bookmarks.Count == QuickFindIndex.MaxBookmarks) { _partial = true; return; }
                    bookmarks.Add(new(depth, item.Page, item.Title, item.ActionType));
                    if (item.Children.Count > 0) ReadLevel(item.Children, depth + 1);
                }
            }
        }

        private ImageSource? ExistingThumbnail(int page)
        {
            if (owner._thumbSourceDoc != document || owner._thumbs is not { } items ||
                (uint)page >= (uint)items.Count) return null;
            var item = items[page];
            return item.Page == page && item.Image != null && item.RenderVersion == owner._thumbContentVersion &&
                owner._thumbnailRenderAnnotationState.TryGetValue(item, out var state) &&
                state.DocumentVersion == _version && state.Fingerprint == ThumbnailAnnotationFingerprint(session, page)
                ? item.Image : null;
        }

        private async Task<RenderedBitmap> ReadPreviewAsync(int page, CancellationToken token)
        {
            bool Active() => !token.IsCancellationRequested && Current();
            if (!await owner.WaitForBackgroundRasterGateAsync(Active).ConfigureAwait(false)) return default;
            try
            {
                bool Stop() => !Active() || owner.BackgroundRasterDeferred || owner._continuousWheelInProgress;
                if (Stop()) return default;
                var (w, h) = document.GetPageSize(page);
                const int edge = 320;
                int width = (int)Math.Floor(edge * Math.Min(1, w / h));
                if (width < 1 || width > edge || !double.IsFinite(w + h) || w <= 0 || h <= 0 ||
                    Math.Round(width * h / w) > edge) return default;
                // A cache miss only needs a locator preview. Never build a
                // document snapshot to mirror unsaved annotations for it.
                return document.RenderThumbnailInteractive(page, width, Stop, showAnnotations: false);
            }
            finally { owner._gate.Release(); }
        }
    }
}
