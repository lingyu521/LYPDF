// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT.Interop;
using Windows.Storage;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private static bool ExtractEnglish => UiText.CurrentLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    private static string ExtractText(string zh, string en) => ExtractEnglish ? en : zh;
    private void MenuExtract_Click(object sender, RoutedEventArgs e) => RunWindowCommand(() => ExtractAsync(null));

    private bool ExtractionBlocked => _documentOutputBusy || _saveRunning || _saveRecoveryActive ||
        _shutdownRequested || _closePromptActive || _contentEditBusy || _pageEditInFlight || _historyRunning ||
        _eraseInFlight || _colorWorkflowRunning || _flattenInFlight || _layerEditBusy || _annotationApplyBusy ||
        _restoreInFlight > 0 || _pendingOpenRequests > 0 || DialogHost.IsOpen;

    private async Task ExtractAsync(int[]? quick, bool bookmarks = false)
    {
        if (ExtractionBlocked || !CommitBookmarkRename()) return;
        var session = _s;
        if (session?.Doc is not { IsDisposed: false } doc)
        {
            TxtStatus.Text = ExtractText("请先打开 PDF。", "Open a PDF first.");
            return;
        }
        FinishInlineText();
        if (_contentTextEditor != null && !await CompleteContentTextAsync()) return;
        if (ExtractionBlocked || _s != session || session.Doc != doc) return;
        var selected = ThumbList.SelectedItems.OfType<ThumbItem>().Select(x => x.Page).Distinct().Order().ToArray();
        HashSet<string> ids = bookmarks ? BookmarksList.SelectedItems.OfType<BmItem>().Select(x => x.ToOutlineItem().Id).ToHashSet() : [];
        var picker = new ExtractionPicker(this, session, doc);
        _documentOutputBusy = true;
        try
        {
            await picker.Run(quick, bookmarks, selected.Length > 1 ? selected : [session.CurrentPage], ids);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { picker.Warn(picker.Error(ex)); }
        finally
        {
            try { await picker.Release(); }
            finally { _documentOutputBusy = false; RefreshDocumentEditCommands(); }
        }
        if (picker.Output is not string path) return;
        var message = ExtractText($"已提取 {picker.Count} 页", $"Extracted {picker.Count} pages");
        if (picker.RemovalResult != null) message += " · " + picker.RemovalResult;
        TxtStatus.Text = message;
        var result = await DialogHost.ShowAsync(new ContentDialog
        {
            Title = message,
            Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = ExtractText("打开 PDF", "Open PDF"),
            SecondaryButtonText = ExtractText("打开所在文件夹", "Open folder"),
            CloseButtonText = UiText.L("关闭")
        }, RootGrid);
        if (result == ContentDialogResult.Primary) await OpenPdfAsync(path);
        else if (result == ContentDialogResult.Secondary)
            await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(System.IO.Path.GetDirectoryName(path)!));
    }

    private sealed class ExtractionPicker(MainWindow owner, TabSession session, PdfDocument source)
    {
        private readonly int version = source.ContentVersion;
        private readonly long revision = session.AnnotationPreviewRevision;
        private readonly AssemblyMergeDestination.Approval? disk = session.DiskVersion;
        private readonly string? original = session.FilePath;
        private readonly string pending = JsonSerializer.Serialize(session.PendingBookmarks);
        private readonly CancellationTokenSource stop = new();
        private PdfDocument copy = null!;
        private string[] labels = [];
        private ExtractionBookmark[] tree = [];
        private bool busy;
        private bool unreadableTree;
        internal string? Output { get; private set; }
        internal int Count { get; private set; }
        internal string? RemovalResult { get; private set; }
        private static string T(string cn, string en) => ExtractText(cn, en);
        private static string Title => T("提取页面", "Extract pages");
        private static string Changed => T("来源已更改，请重新打开文档并重新选页。", "Source changed. Reopen the document and select pages again.");
        private static string Numbers(int[] pages) => pages.Length == 0 ? "" : "\n" + T("原页码 ", "Source pages ") + PdfExtractionSelection.ToRange(pages);
        internal string Error(Exception ex)
        {
            if (ex is AssemblyMergeDestination.UnconfirmedSaveException)
                return T("连接中断，写入结果未知，请先检查输出目录。", "Connection lost. Check the destination before trying again.");
            if (ex is FileNotFoundException) return Changed;
            if (ex is IOException && (ex.HResult & 0xffff) is 39 or 112)
                return T("临时盘或输出盘空间不足，未完成提取。", "Not enough temporary or destination disk space.");
            if (ex is not PdfExtractionException e) return ex.Message;
            return (e.Code switch
            {
                "Signed" => T("已签名文档仅允许原样另存。", "Signed PDFs can only be saved unchanged."),
                "Permission" => T("文档保护或权限限制不允许提取。", "Document protection or permissions prevent extraction."),
                "Selection" => T("请重新选择有效页面。", "Select valid pages."),
                "Widget" => T("所选页含不支持的交互表单或签名域。", "Unsupported form or signature field."),
                "Layer" => T("无法安全保留图层。", "Layers cannot be preserved safely."),
                "Link" => T("无法可靠映射链接。", "Links cannot be mapped reliably."),
                "Bookmark" => T("无法可靠映射书签。", "Bookmarks cannot be mapped reliably."),
                "Changed" => Changed,
                "Verification" => T("输出回读校验失败，未提交文件。", "Output verification failed. No file was published."),
                _ => e.Message
            }) + Numbers(e.Pages);
        }

        internal void Warn(string text) => MessageBoxW(WindowNative.GetWindowHandle(owner), text, Title, 48);
        private bool Confirm(string text) => MessageBoxW(WindowNative.GetWindowHandle(owner), text, Title, 0x134) == 6;
        private void Current()
        {
            stop.Token.ThrowIfCancellationRequested();
            if (owner._shutdownRequested || owner._s != session || session.Doc != source || source.IsDisposed ||
                source.ContentVersion != version || session.AnnotationPreviewRevision != revision ||
                session.DiskVersion != disk || session.FilePath != original || pending != JsonSerializer.Serialize(session.PendingBookmarks))
                throw new IOException(Changed);
        }

        internal async Task Release()
        {
            stop.Cancel();
            using (await PdfiumGate.EnterAsync()) copy?.Dispose();
            stop.Dispose();
        }

        internal async Task Run(int[]? quick, bool bookmarks, int[] initial, HashSet<string> ids)
        {
            var hwnd = WindowNative.GetWindowHandle(owner);
            bool enabled = SaveWindowIsEnabled(hwnd);
            SaveEnableWindow(hwnd, false);
            try
            {
                using (await PdfiumGate.EnterAsync())
                {
                    Current();
                    var context = bookmarks ? owner._bookmarks.Select(b => b.ToOutlineItem()).ToList() : session.PendingBookmarks;
                    await Task.Run(() =>
                    {
                        PdfPageExtraction.CheckSource(source);
                        copy = owner.PageEditCopy(source, session);
                        labels = Enumerable.Range(0, copy.PageCount).Select(copy.GetPageLabel).ToArray();
                        if (quick == null)
                        {
                            try
                            {
                                tree = PdfExtractionSelection.Bookmarks(context ?? copy.GetBookmarksTree().Select(x => (OutlineItem)x).ToList(), labels.Length, ExtractEnglish);
                            }
                            catch (Exception error) when (error is IOException or FormatException)
                            {
                                // Keep page and label selection available. Core separately checks the
                                // complete tree before allowing explicit omission at export.
                                unreadableTree = true;
                            }
                        }
                    });
                }
            }
            finally { SaveEnableWindow(hwnd, enabled); }
            Current();
            if (quick == null) await Choose(initial, bookmarks, ids);
            else
            {
                try { await Save(quick, null); }
                finally { SaveEnableWindow(hwnd, enabled); }
            }
        }

        private async Task<PdfExtractionPlan> Inspect(int[] pages, bool keep)
        {
            using (await PdfiumGate.EnterAsync(stop.Token))
            {
                Current();
                return await Task.Run(() => PdfPageExtraction.Preflight(copy, pages, keep, stop.Token));
            }
        }

        private async Task Save(int[] pages, string? chapter, bool remove = false)
        {
            if (remove && (pages.Length == 0 || pages.Length >= source.PageCount)) throw new IOException(Changed);
            var plan = await Inspect(pages, true);
            Current();
            if (plan.RequiresBookmarkOmission)
            {
                if (!Confirm(T("复杂书签无法可靠映射。是否不保留书签继续提取？", "Complex bookmarks cannot be mapped. Continue without bookmarks?") + Numbers(plan.BookmarkPages))) return;
                plan = await Inspect(pages, false);
                Current();
            }
            if (plan.DroppedLinkCount > 0 && !Confirm(T($"有 {plan.DroppedLinkCount} 个链接指向未选页。移除这些跳转并保留文字？",
                $"Remove {plan.DroppedLinkCount} links to omitted pages and retain their text?") + Numbers(plan.DroppedLinkPages))) return;
            var folder = FilePickers.DirOf(original);
            string name = PdfExtractionSelection.SuggestName(session.DisplayName, pages, labels, chapter, ExtractEnglish);
            string path;
            while (true)
            {
                Current();
                string stem = System.IO.Path.GetFileNameWithoutExtension(name);
                for (int i = 2; folder != null && System.IO.Path.Exists(System.IO.Path.Combine(folder, name)); i++)
                    name = $"{stem} ({i}).pdf";
                var chosen = await FilePickers.PickSavePdfAsync(owner, folder, name);
                if (string.IsNullOrWhiteSpace(chosen)) return;
                path = System.IO.Path.GetFullPath(chosen);
                if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && !System.IO.Path.Exists(path) &&
                    !owner._book.Sessions.Any(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))) break;
                Warn(T("请选择新的 PDF 文件名，不能覆盖已有文件或打开的文档。", "Choose a new PDF name. Existing and open documents are protected."));
                folder = FilePickers.DirOf(path);
            }
            Current();
            string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ly-extract-{Guid.NewGuid():N}.pdf");
            var token = stop.Token;
            if (!busy) SaveEnableWindow(WindowNative.GetWindowHandle(owner), false);
            // Keep the verified result private. PublishCore stages in the destination
            // directory and performs a no-replace handle rename, even after a name race.
            bool written = false;
            try
            {
                using (await PdfiumGate.EnterAsync(token))
                {
                    Current();
                    await Task.Run(() =>
                    {
                        PdfPageExtraction.CheckSource(source);
                        PdfPageExtraction.Write(copy, plan, temp, plan.DroppedLinkCount > 0, token);
                        written = true;
                    });
                }
                Current();
                using var input = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var lease = string.IsNullOrEmpty(original) ? null : new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (lease != null && (disk?.Identity == null || AssemblyMergeDestination.ExistingIdentity(original!) != disk.Identity ||
                    !Convert.ToHexString(await SHA256.HashDataAsync(lease, token)).Equals(disk.Sha256, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(Changed);
                Current();
                if (owner._book.Sessions.Any(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))) throw new IOException(Changed);
                await Task.Run(() => AssemblyMergeDestination.PublishCore(new(path, null, null),
                    stream => input.CopyToAsync(stream, 131072, token).GetAwaiter().GetResult(), token));
                Output = path;
                Count = pages.Length;
                if (remove)
                {
                    // Publication is final. A source edit is a separate, undoable transaction.
                    RemovalResult = T("新文件已保存，未删除原页", "File saved. Source pages retained");
                    try
                    {
                        if (await ExtractedPageRemoval.TryRemoveAsync(input, path, source.PageCount, plan.Pages, token, Current,
                            (selected, validate) => owner.DeleteThumbnailPagesAsync(source, selected, validate)))
                            RemovalResult = T("原页已删除，可撤销，当前文档尚未保存", "Source pages removed. Changes are unsaved and can be undone");
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { RemovalResult += " · " + Error(ex); }
                }
            }
            finally { if (written) try { File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Warn(T("请清理临时副本：", "Remove temporary copy: ") + temp); } }
        }

        private readonly ContentDialog dialog = new();
        private readonly TextBox range = Id(new TextBox(), "ExtractRange");
        private readonly TextBox search = Id(new TextBox(), "ExtractSearch");
        private readonly TextBox paste = Id(new TextBox { AcceptsReturn = true, Height = 62, TextWrapping = TextWrapping.Wrap }, "ExtractPaste");
        private readonly CheckBox removeSource = Id(new CheckBox
        {
            IsChecked = false,
            Content = Note(T("提取后从当前文档删除所选页面", "Remove selected pages from this document after extraction"))
        }, "ExtractDeleteSource");
        private readonly TextBlock risk = Note(T("原页上的批注和对应书签将移除，链接可能失效。可撤销，需另行保存原文档。",
            "Page annotations and corresponding bookmarks will be removed. Links may break. You can undo before saving the source."));
        private readonly CheckBox chapter = Id(new CheckBox { Content = T("整章（默认仅目标页）", "Whole chapters (default: target only)") }, "ExtractChapter");
        private readonly StackPanel options = new() { Spacing = 6 };
        private readonly StackPanel issues = new() { Spacing = 4 };
        private readonly TextBlock summary = Note("");
        private readonly TextBlock message = Note("");
        private readonly ListView results = Id(new ListView(), "ExtractResults");
        private readonly ListView choices = Id(new ListView { SelectionMode = ListViewSelectionMode.None }, "ExtractChoices");
        private readonly Microsoft.UI.Xaml.Controls.Image large = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock caption = Note("");
        private readonly Button save = Id(new Button(), "ExtractSave");
        private readonly Button cancel = Id(new Button { Content = UiText.L("取消") }, "ExtractCancel");
        private readonly HashSet<string> marked = [];
        private readonly HashSet<string> folded = [];
        private readonly HashSet<int> checkedPages = [];
        private readonly List<ExtractionLabelMatch> pendingLabels = [];
        private readonly string[] queries = ["", "", ""];
        private readonly Button[] modes = new Button[3];
        private int mode;
        private int[] outputPages = [];
        private int generation;
        private bool changing;
        private bool pasteDirty;
        private int[] matches = [];
        private readonly Grid body = new() { ColumnSpacing = 16 };
        private readonly Grid viewer = new();
        private readonly ContentControl controls = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        private Button fine = null!;
        private readonly HashSet<int> pastedPages = [];
        private readonly StackPanel batch = new() { Spacing = 4 };
        private readonly ScrollViewer preview = new()
        {
            MinZoomFactor = 1,
            MaxZoomFactor = 6,
            ZoomMode = ZoomMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        private static TElement Id<TElement>(TElement control, string name) where TElement : FrameworkElement
        {
            AutomationProperties.SetAutomationId(control, name);
            return control;
        }
        private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private static Button ActionButton(string label, string name, Action action)
        {
            var b = Id(new Button { Content = label, MinHeight = 28, Padding = new Thickness(8, 3, 8, 3) }, name);
            b.Click += (_, _) => action();
            return b;
        }
        private static void Row(Grid grid, FrameworkElement child, double weight = 0)
        {
            Grid.SetRow(child, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition { Height = weight == 0 ? GridLength.Auto : new GridLength(weight, GridUnitType.Star) });
            grid.Children.Add(child);
        }
        private static void Columns(Grid grid, params double[] widths)
        {
            foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        }

        private async Task Choose(int[] initial, bool bookmarks, HashSet<string> ids)
        {
            var size = owner.RootGrid.XamlRoot.Size;
            var layout = new Grid { Width = Math.Clamp(size.Width - 104, 250, 920), Height = Math.Clamp(size.Height - 178, 230, 580), RowSpacing = 8 };
            dialog.Resources["ContentDialogMaxWidth"] = 1020d;
            dialog.Content = layout;
            MovableDialog.Enable(dialog, Title);
            Row(layout, new TextBlock { Text = $"{session.DisplayName}    ·    {labels.Length} " + T("页", "pages"), TextTrimming = TextTrimming.CharacterEllipsis });
            var tabs = new Grid { ColumnSpacing = 5 };
            Columns(tabs, 1, 1, 1);
            modes[0] = ActionButton(T("页码", "Pages"), "ExtractPages", () => Switch(0));
            modes[1] = ActionButton(T("书签", "Bookmarks"), "ExtractBookmarks", () => Switch(1));
            modes[2] = ActionButton(T("页面标签", "Page labels"), "ExtractLabels", () => Switch(2));
            for (int i = 0; i < 3; i++)
            {
                Grid.SetColumn(modes[i], i);
                modes[i].HorizontalAlignment = HorizontalAlignment.Stretch;
                tabs.Children.Add(modes[i]);
            }
            var panel = new Grid { RowSpacing = 8 };
            Row(panel, tabs);
            // Keep mode and commit commands outside the scrolling region at high DPI.
            bool narrow = layout.Width < 650;
            if (narrow || layout.Height < 575)
            {
                body.Height = narrow ? 790 : 450;
                Row(panel, new ScrollViewer { Content = body }, 1);
            }
            else Row(panel, body, 1);
            controls.Content = panel;
            Row(layout, controls, 1);
            var left = new Grid { RowSpacing = 5 };
            if (narrow)
            {
                Row(body, left, 1);
                Row(body, viewer, 1);
            }
            else
            {
                Columns(body, 42, 58);
                body.Children.Add(left);
                Grid.SetColumn(viewer, 1);
                body.Children.Add(viewer);
            }
            Row(left, new ScrollViewer { Content = options, MaxHeight = 148 });
            Row(left, choices, 1);
            Row(left, new ScrollViewer { Content = batch, MaxHeight = 190 });
            fine = ActionButton(T("转为页码微调", "Edit as page numbers"), "ExtractAdjust", () =>
            {
                string text = PdfExtractionSelection.ToRange(outputPages);
                if (!string.IsNullOrWhiteSpace(range.Text) && range.Text != text &&
                    !Confirm(T("替换已有的页码草稿？", "Replace the existing page draft?"))) return;
                range.Text = text;
                Switch(0);
            });
            Row(left, fine);
            Row(viewer, results, 1);
            var zoomBar = new Grid { ColumnSpacing = 4 };
            zoomBar.ColumnDefinitions.Add(new ColumnDefinition());
            zoomBar.Children.Add(caption);
            foreach (int direction in new[] { -1, 1 })
            {
                var zoom = ActionButton(direction == 1 ? "+" : "−", direction == 1 ? "ExtractZoomIn" : "ExtractZoomOut",
                    () => preview.ChangeView(null, null, Math.Clamp(preview.ZoomFactor * (direction == 1 ? 1.5f : 1 / 1.5f), 1, 6)));
                AutomationProperties.SetName(zoom, direction == 1 ? T("放大预览", "Zoom in") : T("缩小预览", "Zoom out"));
                Grid.SetColumn(zoom, zoomBar.ColumnDefinitions.Count);
                zoomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                zoomBar.Children.Add(zoom);
            }
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.MaxLines = 2;
            Row(viewer, zoomBar);
            preview.Content = large;
            preview.SizeChanged += (_, e) => { large.Width = e.NewSize.Width; large.Height = e.NewSize.Height; };
            Row(viewer, preview, 1.3);
            var bottom = new Grid { ColumnSpacing = 6 };
            bottom.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var b in new[] { save, cancel })
            {
                Grid.SetColumn(b, bottom.ColumnDefinitions.Count);
                bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bottom.Children.Add(b);
            }
            save.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            var details = new ScrollViewer { Content = summary, MaxHeight = 60 };
            if (narrow) Row(layout, details);
            else bottom.Children.Add(details);
            Row(layout, removeSource);
            risk.Visibility = Visibility.Collapsed;
            removeSource.Checked += (_, _) => risk.Visibility = Visibility.Visible;
            removeSource.Unchecked += (_, _) => risk.Visibility = Visibility.Collapsed;
            Row(layout, risk);
            Row(layout, message);
            Row(layout, bottom);
            range.Header = T("页码（按 PDF 实际位置）", "Physical PDF pages");
            range.PlaceholderText = "4,6,8-10    ·    8-6";
            range.Text = PdfExtractionSelection.ToRange(initial);
            range.TextChanging += (_, _) => { if (mode == 0) Refresh(); };
            search.TextChanged += (_, _) => { if (!changing) { queries[mode] = search.Text; Filter(); } };
            chapter.Click += (_, _) => { Filter(); Refresh(); };
            paste.PlaceholderText = T("批量粘贴，每行一个完整标签", "Paste one exact label per line");
            paste.TextChanging += (_, _) =>
            {
                checkedPages.ExceptWith(pastedPages);
                pastedPages.Clear();
                pasteDirty = !string.IsNullOrWhiteSpace(paste.Text);
                pendingLabels.Clear();
                issues.Children.Clear();
                Filter();
                Refresh();
            };
            var pasted = new Grid { ColumnSpacing = 4 };
            pasted.ColumnDefinitions.Add(new ColumnDefinition());
            pasted.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pasted.Children.Add(paste);
            var match = ActionButton(T("匹配标签", "Match labels"), "ExtractMatch", Match);
            Grid.SetColumn(match, 1);
            pasted.Children.Add(match);
            batch.Children.Add(pasted);
            batch.Children.Add(issues);
            foreach (var list in new[] { choices, results })
            {
                list.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Grid MinHeight='34'/></DataTemplate>");
                list.ContainerContentChanging += BuildRow;
            }
            results.SelectionChanged += (_, _) =>
            {
                if (results.SelectedItem is Entry item) ShowPreview(item.Page);
            };
            if (bookmarks) marked.UnionWith(tree.Where(x => x.TargetError == null && ids.Contains(x.Id)).Select(x => x.Id));
            void UpdateFine() => fine.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var b in modes) b.Click += (_, _) => UpdateFine();
            fine.Click += (_, _) => UpdateFine();
            Switch(bookmarks ? 1 : 0);
            UpdateFine();
            dialog.Opened += (_, _) => FocusInput();
            cancel.Click += (_, _) => dialog.Hide();
            dialog.Closing += (_, e) => { stop.Cancel(); e.Cancel = busy; };
            save.Click += async (_, _) =>
            {
                if (busy || outputPages.Length == 0 || !save.IsEnabled) return;
                busy = true;
                bool remove = removeSource.IsEnabled && removeSource.IsChecked == true;
                removeSource.IsEnabled = save.IsEnabled = controls.IsEnabled = false;
                message.Text = T("正在检查并提取…", "Checking and extracting…");
                try
                {
                    await Save(outputPages.ToArray(), mode == 1 && chapter.IsChecked == true && marked.Count == 1 ? tree.First(x => marked.Contains(x.Id)).Title : null, remove);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Warn(Error(ex)); }
                finally
                {
                    busy = false;
                    if (Output != null || stop.IsCancellationRequested) dialog.Hide();
                    else { removeSource.IsEnabled = outputPages.Length < labels.Length; save.IsEnabled = controls.IsEnabled = true; message.Text = ""; save.Focus(FocusState.Programmatic); }
                }
            };
            await DialogHost.ShowAsync(dialog, owner.RootGrid, 32);
        }

        private void FocusInput()
        {
            (mode == 0 ? range : search).Focus(FocusState.Programmatic);
            if (mode == 0) range.SelectAll();
        }

        private void Switch(int index)
        {
            changing = true;
            mode = index;
            for (int i = 0; i < 3; i++)
            {
                if (i == mode) modes[i].Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                else modes[i].ClearValue(FrameworkElement.StyleProperty);
                AutomationProperties.SetItemStatus(modes[i], i == mode ? T("已选中", "Selected") : "");
            }
            options.Children.Clear();
            batch.Visibility = mode == 2 && labels.Any(x => x.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (mode == 0)
            {
                options.Children.Add(range);
                var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (var pair in new[] { ("全部", "All"), ("奇数", "Odd"), ("偶数", "Even") })
                {
                    string text = T(pair.Item1, pair.Item2);
                    shortcuts.Children.Add(ActionButton(text, "Extract" + pair.Item2, () => range.Text = text));
                }
                options.Children.Add(shortcuts);
                options.Children.Add(Note(T("按输入顺序提取，重复页仅保留首次。", "Input order is preserved. Duplicate pages are merged.")));
            }
            else
            {
                search.PlaceholderText = mode == 1 ? T("搜索书签路径", "Search bookmark paths") : T("搜索页面标签", "Search labels");
                search.Text = queries[mode];
                options.Children.Add(search);
                if (mode == 1)
                {
                    options.Children.Add(chapter);
                    if (tree.Length == 0) options.Children.Add(Note(unreadableTree
                        ? T("无法读取完整书签树，请改用页码或标签。", "Cannot read the bookmark tree. Use pages or labels.")
                        : T("此文档没有书签。", "This document has no bookmarks.")));
                }
                else if (labels.Any(x => x.Length > 0))
                    options.Children.Add(ActionButton(T("全选当前匹配项", "Select all matches"), "ExtractSelectMatches", () =>
                    {
                        checkedPages.UnionWith(matches); Filter(); Refresh();
                    }));
                else options.Children.Add(Note(T("此文档没有页面标签，可按页码或书签提取。", "No labels. Use pages or bookmarks.")));
            }
            changing = false;
            Filter();
            Refresh();
            FocusInput();
        }

        private sealed record Entry(int Page, int Order = 0, ExtractionBookmark? Bookmark = null, bool Branch = false);

        private void Filter()
        {
            string q = queries[mode].Trim();
            if (mode == 2)
            {
                matches = Enumerable.Range(0, labels.Length).Where(i => labels[i].Length > 0 && labels[i].Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
                choices.ItemsSource = matches.Select(i => new Entry(i)).ToArray();
                return;
            }
            if (mode == 0) { choices.ItemsSource = null; return; }
            var visible = new List<Entry>();
            int collapsed = int.MaxValue;
            for (int i = 0; i < tree.Length; i++)
            {
                var b = tree[i];
                if (b.Depth > collapsed) continue;
                collapsed = int.MaxValue;
                if (!b.Path.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                if (q.Length == 0 && folded.Contains(b.Id)) collapsed = b.Depth;
                visible.Add(new Entry(b.Page, 0, b, i + 1 < tree.Length && tree[i + 1].Depth > b.Depth));
            }
            choices.ItemsSource = visible;
        }

        private void Match()
        {
            pendingLabels.Clear();
            pasteDirty = false;
            foreach (var match in PdfExtractionSelection.MatchLabels(labels, paste.Text))
            {
                if (match.Pages.Length == 1)
                {
                    if (checkedPages.Add(match.Pages[0])) pastedPages.Add(match.Pages[0]);
                }
                else pendingLabels.Add(match);
            }
            if (pendingLabels.Count > 0) search.Text = pendingLabels.FirstOrDefault(x => x.Pages.Length > 1)?.Label ?? "";
            ReviewLabels();
            Filter();
            Refresh();
        }

        private void ReviewLabels()
        {
            issues.Children.Clear();
            foreach (var item in pendingLabels)
            {
                void Resolve() { pendingLabels.Remove(item); ReviewLabels(); Filter(); Refresh(); }
                if (item.Pages.Length == 0)
                {
                    issues.Children.Add(Note(T("未找到 ", "No match: ") + item.Label));
                    issues.Children.Add(ActionButton(T("忽略此项", "Ignore item"), "ExtractIgnore", Resolve));
                    continue;
                }
                issues.Children.Add(Note(item.Label + Numbers(item.Pages)));
                if (pendingLabels.Count > 1) issues.Children.Add(ActionButton(T("在列表中逐页选择", "Choose individual pages"), "ExtractLocate", () =>
                {
                    search.Text = item.Label;
                    if (choices.Items.Count > 0) choices.ScrollIntoView(choices.Items[0]);
                }));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                issues.Children.Add(actions);
                actions.Children.Add(ActionButton(T("确认勾选", "Confirm"), "ExtractConfirm", () =>
                {
                    if (item.Pages.Any(checkedPages.Contains)) Resolve();
                    else Warn(T("请先勾选同名页。", "Check a matching page first."));
                }));
                actions.Children.Add(ActionButton(T("选中全部同名页", "Select all"), "ExtractAll", () =>
                {
                    foreach (int p in item.Pages) if (checkedPages.Add(p)) pastedPages.Add(p);
                    Resolve();
                }));
                issues.Children.Add(ActionButton(T("忽略此项", "Ignore item"), "ExtractIgnore", Resolve));
            }
        }

        private void Refresh()
        {
            if (changing || busy) return;
            string? reason = null;
            int duplicates = 0;
            try
            {
                ExtractionPages selection = mode switch
                {
                    0 => PdfExtractionSelection.Parse(range.Text, labels.Length, ExtractEnglish),
                    1 => PdfExtractionSelection.FromBookmarks(tree.Where(x => marked.Contains(x.Id)), chapter.IsChecked == true, ExtractEnglish),
                    _ => new ExtractionPages(checkedPages.Order().ToArray(), 0)
                };
                outputPages = selection.Pages;
                duplicates = selection.Duplicates;
                if (mode == 2 && (pasteDirty || pendingLabels.Count > 0))
                    reason = pasteDirty ? T("请先匹配粘贴的标签。", "Match pasted labels first.") : T($"待确认 {pendingLabels.Count} 项，请核对下方列表。", $"{pendingLabels.Count} labels need confirmation.");
                else if (outputPages.Length == 0) reason = T("请选择页面。", "Select pages.");
            }
            catch (FormatException ex) { outputPages = []; reason = ex.Message; }
            fine.IsEnabled = save.IsEnabled = reason == null && outputPages.Length > 0;
            removeSource.IsEnabled = save.IsEnabled && outputPages.Length < labels.Length;
            if (!removeSource.IsEnabled) removeSource.IsChecked = false;
            if (outputPages.Length == labels.Length)
                ToolTipService.SetToolTip(removeSource, T("当前文档至少保留一页。", "At least one page must remain."));
            else ToolTipService.SetToolTip(removeSource, null);
            save.Content = T($"提取 {outputPages.Length} 页…", $"Extract {outputPages.Length} pages…");
            summary.Text = reason ?? (T($"已选 {outputPages.Length} 页", $"{outputPages.Length} selected") +
                (duplicates == 0 ? "" : T($"，合并 {duplicates} 次重复选择", $", {duplicates} duplicates merged")));
            generation++;
            large.Source = null;
            caption.Text = "";
            results.ItemsSource = outputPages.Select((page, i) => new Entry(page, i + 1)).ToArray();
            if (outputPages.Length > 0) results.SelectedIndex = 0;
        }

        private string PageTitle(int page) => T($"第 {page + 1} 页", $"Page {page + 1}") +
            (string.IsNullOrEmpty(labels[page]) ? "" : "  ·  " + labels[page]);

        private void BuildRow(ListViewBase list, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer.ContentTemplateRoot is not Grid row) return;
            row.Children.Clear();
            row.Tag = null;
            if (args.InRecycleQueue || args.Item is not Entry item) return;
            row.Tag = item;
            int p = item.Page;
            if (item.Order > 0)
            {
                var image = new Microsoft.UI.Xaml.Controls.Image { Width = 46, Height = 58, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
                row.Children.Add(image);
                var path = PdfExtractionSelection.BookmarkPath(tree, p);
                var text = Note($"{item.Order}  ←  {PageTitle(p)}" + (path.Length == 0 ? "" : "\n" + path));
                text.Margin = new Thickness(56, 0, 0, 0);
                row.Children.Add(text);
                AutomationProperties.SetName(args.ItemContainer, text.Text);
                _ = Paint(image, p, 100, () => ReferenceEquals(row.Tag, item));
            }
            else
            {
                var b = item.Bookmark;
                var check = new CheckBox { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                string text = b == null ? PageTitle(p) : b.Path + "  ·  " + (b.TargetError ?? PageTitle(p));
                if (b != null)
                {
                    check.IsEnabled = b.TargetError == null;
                    check.IsChecked = marked.Contains(b.Id);
                    if (chapter.IsChecked == true && b.TargetError == null)
                        text += "  " + (b.ChapterError ?? ($"– {b.EndPage + 1}" + (b.ToEnd ? T(" 至文末", " to end") : "")));
                    double inset = Math.Min(b.Depth, 4) * 10;
                    check.Margin = new Thickness(inset + 32, 0, 0, 0);
                    if (item.Branch && queries[1].Trim().Length == 0)
                    {
                        var expander = ActionButton(folded.Contains(b.Id) ? "▸" : "▾", "ExtractExpand", () =>
                        {
                            if (!folded.Remove(b.Id)) folded.Add(b.Id);
                            Filter();
                        });
                        expander.HorizontalAlignment = HorizontalAlignment.Left;
                        expander.Margin = new Thickness(inset, 0, 0, 0);
                        AutomationProperties.SetName(expander, T("展开或折叠 ", "Expand or collapse ") + b.Title);
                        row.Children.Add(expander);
                    }
                }
                else check.IsChecked = checkedPages.Contains(p);
                check.Content = Note(text);
                AutomationProperties.SetName(args.ItemContainer, text);
                AutomationProperties.SetName(check, text);
                check.Click += (_, _) =>
                {
                    bool on = check.IsChecked == true;
                    if (b == null)
                    {
                        pastedPages.Remove(p);
                        if (on) checkedPages.Add(p); else checkedPages.Remove(p);
                    }
                    else { if (on) marked.Add(b.Id); else marked.Remove(b.Id); }
                    Refresh();
                    if (on && p >= 0 && p < labels.Length) ShowPreview(p);
                };
                row.Children.Add(check);
            }
            args.Handled = true;
        }

        private void ShowPreview(int page)
        {
            int ticket = ++generation;
            preview.ChangeView(0, 0, 1, true);
            caption.Text = PageTitle(page);
            large.Source = null;
            _ = Paint(large, page, 980, () => ticket == generation);
        }

        private async Task Paint(Microsoft.UI.Xaml.Controls.Image image, int page, int edge, Func<bool> current)
        {
            try
            {
                var token = stop.Token;
                await Task.Delay(65, token);
                if (!current()) return;
                RenderedBitmap bitmap;
                using (await PdfiumGate.EnterAsync(token))
                {
                    if (!current()) return;
                    bitmap = await Task.Run(() =>
                    {
                        var (w, h) = copy.GetPageSize(page);
                        int width = Math.Clamp((int)(edge * Math.Min(1, w / h)), 1, edge);
                        if (!(h > 0 && w > 0 && h / w * width <= edge * 2)) throw new InvalidDataException();
                        bool Stop() => token.IsCancellationRequested;
                        return ThumbnailRendering.Read(() => copy.RenderThumbnailInteractive(page, width, Stop),
                            () => copy.RenderThumbnail(page, width), Stop);
                    });
                }
                if (!current() || token.IsCancellationRequested) return;
                if (bitmap.Pixels == null) throw new InvalidDataException();
                image.Source = MarkBitmap(bitmap);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (!stop.IsCancellationRequested && current() && image == large) caption.Text = T("预览加载失败", "Preview unavailable"); }
        }
    }
}
