// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Search;
using PdfViewer.WinUI.Dialogs;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    // Startup theme and shutdown must not resolve the implementation's search types.
    private interface ILocalSearchWindow
    {
        void Show(string? seed, long started);
        void RefreshTheme();
        Task Shutdown();
    }

    private ILocalSearchWindow? _pdfSearch;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private ILocalSearchWindow CreateLocalSearch()
    {
        // Only after explicit invocation. Start reading the index while the UI thread
        // constructs the window. Show is idempotent, Status catches early events.
        var session = new SearchSession();
        try { session.Show(); return new LocalSearchWindow(this, session); }
        catch { session.Dispose(); throw; }
    }

    private double expandedSearchWidth, themeLabelWidth, backdropLabelWidth;
    private void InitializeSearchCaption()
    {
        HomePdfSearch.RegisterPropertyChangedCallback(ButtonBase.IsPointerOverProperty, (_, _) => PaintSearchCaption());
        HomePdfSearch.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (_, _) => PaintSearchCaption());
        TitleBarRight.SizeChanged += (_, _) => FitSearchCaption();
        AppWindow.Changed += (_, e) =>
        {
            if (!_shutdownRequested && e.DidPositionChange) TryReserveTitleBarRightInset();
        };
        PaintSearchCaption();
    }

    // Use only the unconstrained sizes for thresholds, never the current collapsed
    // panel width. Reserving the drag strip first prevents a resize feedback loop.
    private static (bool Text, bool Labels, int Theme, int Backdrop) CaptionLayout(
        double available, double expanded, double labels)
    {
        const int icon = 34, gap = 6, theme = 104, backdrop = 150;
        const int both = theme + backdrop + 2 * gap;
        double labeled = both + labels + 8 + 2 * gap;
        if (available >= expanded + labeled) return (true, true, theme, backdrop);
        if (available >= icon + labeled) return (false, true, theme, backdrop);
        if (available >= icon + both) return (false, false, theme, backdrop);
        if (available >= icon + 2 * gap + 84 + 100)
        {
            int extra = (int)(available - icon - 2 * gap - 84 - 100);
            return (false, false, 84 + Math.Min(20, extra), 100 + Math.Max(0, extra - 20));
        }
        if (available >= icon + gap + 84)
            return (false, false, Math.Min(theme, (int)available - icon - gap), 0);
        return (false, false, 0, 0);
    }

    private void FitSearchCaption()
    {
        if (RootGrid.ActualWidth <= 0 || HomePdfSearch.ActualWidth <= 0) return;
        if (SearchCaption.Visibility == Visibility.Visible && SearchCaption.ActualWidth > 0)
            expandedSearchWidth = Math.Ceiling(HomePdfSearch.ActualWidth);
        if (CaptionThemeLabel.Visibility == Visibility.Visible && CaptionThemeLabel.ActualWidth > 0)
            themeLabelWidth = Math.Ceiling(CaptionThemeLabel.ActualWidth);
        if (CaptionBackdropLabel.Visibility == Visibility.Visible && CaptionBackdropLabel.ActualWidth > 0)
            backdropLabelWidth = Math.Ceiling(CaptionBackdropLabel.ActualWidth);
        if (expandedSearchWidth == 0 || themeLabelWidth == 0 || backdropLabelWidth == 0) return;
        // 48 DIP for dragging and 4 DIP for per-control pixel rounding at fractional DPI.
        var layout = CaptionLayout(RootGrid.ActualWidth - TitleBarRight.Margin.Right - 52,
            expandedSearchWidth, themeLabelWidth + backdropLabelWidth);
        SearchCaption.Visibility = layout.Text ? Visibility.Visible : Visibility.Collapsed;
        CaptionThemeLabel.Visibility = CaptionBackdropLabel.Visibility =
            layout.Labels ? Visibility.Visible : Visibility.Collapsed;
        CmbTheme.Visibility = layout.Theme > 0 ? Visibility.Visible : Visibility.Collapsed;
        CmbBackdrop.Visibility = layout.Backdrop > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (layout.Theme > 0 && CmbTheme.Width != layout.Theme) CmbTheme.Width = layout.Theme;
        if (layout.Backdrop > 0 && CmbBackdrop.Width != layout.Backdrop) CmbBackdrop.Width = layout.Backdrop;
    }

    private void PaintSearchCaption()
    {
        if (SearchChip == null) return;
        if (_lastThemeHighContrast)
        {
            SearchChip.ClearValue(Border.BackgroundProperty);
            SearchCaption.ClearValue(TextBlock.ForegroundProperty);
            SearchGlyph.ClearValue(IconElement.ForegroundProperty);
            HomePdfSearch.ClearValue(FrameworkElement.FocusVisualSecondaryBrushProperty);
            return;
        }
        static SolidColorBrush Ink(int rgb) => new(Windows.UI.Color.FromArgb(255,
            (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        var (fg, glyph, normal, hover, pressed, focus) = IsCoolGrayTheme
            ? (0xEEF1F3, 0xF5D090, 0x404A51, 0x48545B, 0x4E5C65, 0xF5D090)
            : RootGrid.ActualTheme == ElementTheme.Dark
            ? (0xE8ECF3, 0x9BC8FF, 0x29323E, 0x303D4D, 0x37485C, 0x9BC8FF)
            : (0x24324A, 0x345AC4, 0xEDF1F8, 0xE3EAF8, 0xD9E4F7, 0x2E55BA);
        SearchChip.Background = Ink(HomePdfSearch.IsPressed ? pressed : HomePdfSearch.IsPointerOver ? hover : normal);
        SearchCaption.Foreground = Ink(fg);
        SearchGlyph.Foreground = Ink(glyph);
        HomePdfSearch.FocusVisualSecondaryBrush = Ink(focus);
    }

    private void HomePdfSearch_Click(object sender, RoutedEventArgs e)
    {
        if (StartPage.Visibility != Visibility.Visible || _doc != null) ShowPdfSearch(null);
        else if (!_homeSearchComposition.IsActive) ShowPdfSearch(HomeSearch.Text);
    }

    private void ShowPdfSearch(string? seed)
    {
        if (_shutdownRequested || DialogHost.IsOpen || _closePromptActive) return;
        long started = Stopwatch.GetTimestamp();
        try { (_pdfSearch ??= CreateLocalSearch()).Show(seed, started); }
        catch { TxtStatus.Text = FlatText("无法启动本机搜索，仍可通过文件菜单打开 PDF。", "Search unavailable. Use File > Open."); }
    }

    private sealed partial class LocalSearchWindow : ILocalSearchWindow
    {
        private readonly MainWindow owner;
        private readonly Window window = new();
        private readonly Grid root = new() { RowSpacing = 4, Padding = new Thickness(12, 10, 12, 8) };
        private readonly TextBox query = new() { IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
        // WinUI centers the glyph but defaults to top-aligned content with a top margin.
        private static CheckBox SearchCheckBox(bool compact = false)
        {
            var box = new CheckBox()
            {
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = compact ? new Thickness(4, 0, 4, 0) : new Thickness(8, 0, 0, 0)
            };
            if (compact) box.MinHeight = 26;
            return box;
        }

        private readonly CheckBox fuzzy = SearchCheckBox(compact: true);
        private readonly Button refresh = new();
        private readonly ToolbarFlowPanel statusItems = new() { Spacing = 2 };
        private readonly TextBlock status = new() { FontSize = 12, Margin = new Thickness(0, 0, 10, 0) };
        private string? statusSummary;
        private readonly Grid body = new();
        private readonly StackPanel rows = new();
        private readonly ScrollBar bar = new() { Orientation = Orientation.Vertical, SmallChange = 1 };
        private readonly Button[] headers = [new(), new(), new(), new()];
        private readonly SearchSession session;
        private readonly TextInputComposition composition;
        private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly UISettings settings = new();
        private readonly AccessibilitySettings contrast = new();
        private bool visible, closing, opening, updating, confirming, reverse;
        private int notification;
        private readonly Microsoft.UI.Dispatching.DispatcherQueue queue;
        private bool focusRow;
        private readonly record struct Intent(Hit Item, int Ticket, int Index, long Revision);
        private Intent? pressed, previousPress;
        private int pressSerial;
        private bool pointerDown;
        private Hit? remembered;
        private bool rememberedNameOnly;
        private long lastEdit;
        private bool validPage;
        private int themeVersion;
        private double dateWidth;
        private int lifetime;
        private int order = -1, first, selected, count, generation, pageStart, capacity = 1;
        private long revision = -1;
        private double ratio = .40, sizeWidth = 110, rowHeight = 26;
        private Hit[] hits = [];
        private string? selectedPath, displayedQuery;
        private CancellationTokenSource? pending;
        private string? message;
        private SearchStatus? last;
        private static readonly string PrefPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "pdf-search-ui.json");
        private sealed record Options(bool Fuzzy, double Ratio, double Size, double Width, double Height, double DateWidth = 0);
        private Options options = new(true, .34, 100, 1040, 635);
        private static string L(string zh, string en) => FlatText(zh, en);
        private static void Id(FrameworkElement e, string id) => AutomationProperties.SetAutomationId(e, "PdfSearch" + id);
        private static void Put(Grid grid, FrameworkElement e, int col = 0, int row = 0)
        {
            Grid.SetColumn(e, col); Grid.SetRow(e, row); grid.Children.Add(e);
        }
        private static Grid Line(params GridLength[] widths)
        {
            var g = new Grid();
            foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            return g;
        }
        private static readonly GridLength Star = new(1, GridUnitType.Star);
        internal LocalSearchWindow(MainWindow host, SearchSession session)
        {
            this.session = session;
            owner = host;
            queue = root.DispatcherQueue;
            try
            {
                if (new FileInfo(PrefPath) is { Exists: true, Length: < 4096 })
                    options = System.Text.Json.JsonSerializer.Deserialize<Options>(File.ReadAllText(PrefPath)) ?? options;
            }
            catch { }
            dateWidth = options.DateWidth;
            ratio = Math.Clamp(options.Ratio, .16, .75);
            sizeWidth = Math.Clamp(options.Size, 76, 230);
            window.Title = L("快速搜索 PDF", "Quick PDF search");
            if (AppWindowTitleBar.IsCustomizationSupported())
                window.AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
            window.Content = root;
            for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? Star : GridLength.Auto });
            var top = Line(Star, GridLength.Auto, GridLength.Auto);
            top.ColumnSpacing = 8;
            query.PlaceholderText = L("输入图号、文件名、路径或拼音首字母", "Drawing number, file name, path or Pinyin initials");
            AutomationProperties.SetName(query, query.PlaceholderText);
            composition = new(query);
            AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            Id(query, "Query"); Id(refresh, "Refresh"); Id(fuzzy, "Fuzzy"); Id(rows, "Results"); Id(status, "Status");
            Put(top, query); Put(top, refresh, 1); Put(root, top);
            var more = new Button { Content = "···" };
            Id(more, "More"); AutomationProperties.SetName(more, L("索引管理", "Index options")); Put(top, more, 2);
            var menu = new MenuFlyout();
            AddItem(menu, L("重建索引", "Rebuild index"), () => Refresh(true));
            AddItem(menu, L("清除本机索引…", "Clear local index…"), ClearIndex);
            more.Flyout = menu;
            var tools = new ToolbarFlowPanel { Spacing = 6 };
            fuzzy.Content = L("模糊搜索", "Fuzzy search"); fuzzy.IsChecked = options.Fuzzy;
            var syntax = new HyperlinkButton { Content = L("搜索语法", "Search syntax"), Padding = new Thickness(3, 0, 3, 0), MinHeight = 26 };
            var examples = new MenuFlyout();
            foreach (var (sample, help) in new[]{
                ("A101",L("忽略分隔符","Ignore separators")),("\"A-101\"",L("保留分隔符","Literal")),
                ("A101 平面",L("同时包含","All terms")),("jzsjsm",L("拼音首字母","Pinyin initials")),
                ("建筑|结构 !旧版",L("任选与排除","Either and exclude")),(@"D: 平面",L("限定盘符","Drive")),
                ("nopath:平面",L("仅文件名","Name only")),("A-1??*",L("通配符","Wildcards")) })
                AddItem(examples, sample + "    " + help, () => { query.Text = sample; FocusQuery(); });
            syntax.Click += (_, _) => examples.ShowAt(syntax); Id(syntax, "Syntax"); tools.Children.Add(fuzzy); tools.Children.Add(syntax); AddFilters(tools); Put(root, tools, 0, 1);
            var lane = Line(Star, new GridLength(16));
            Put(root, lane, 0, 3); Put(lane, body); Put(body, rows); Put(lane, bar, 1);
            statusItems.Children.Add(status);
            Put(root, statusItems, 0, 4);
            WireQueryInput(top);
            BuildHeader();
            refresh.Click += (_, _) => Refresh(false);
            query.TextChanged += (_, _) => { if (!composition.IsActive) Changed(); };
            query.TextCompositionEnded += (_, _) => root.DispatcherQueue.TryEnqueue(() => { if (visible) Changed(); });
            fuzzy.Click += (_, _) => Changed();
            root.PreviewKeyDown += Key;
            body.SizeChanged += (_, _) => Layout();
            bar.ValueChanged += (_, _) => { if (!updating) Scroll((int)Math.Round(bar.Value)); };
            body.PointerWheelChanged += (_, e) => { Scroll(first - e.GetCurrentPoint(body).Properties.MouseWheelDelta / 40); e.Handled = true; };
            window.AppWindow.Closing += (_, e) => { if (!closing) { e.Cancel = true; Hide(); } };
            pulse.Tick += (_, _) =>
            {
                if (!visible) return; if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
                if (DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.None) == null) Place();
                UpdateInput();
                if (relativeDays != 0 && activeFilter.To != DateOnly.FromDateTime(DateTime.Today) && pending == null &&
                    !composition.IsActive && input?.Composing != true) Read(true);
                if (last != session.Status || revision != session.Status.Revision) Status(); if (TextHeight() != rowHeight) Layout();
            };
            session.Changed += SessionChanged;
            RefreshTheme();
        }

        // The writer can report many changes between two input events. Never queue the index or a page.
        private void SessionChanged(SearchStatus _)
        {
            if (Interlocked.Exchange(ref notification, 1) != 0) return;
            queue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref notification, 0);
                if (visible && !closing) Status();
            });
        }

        private static void AddItem(MenuFlyout menu, string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text }; item.Click += (_, _) => action(); menu.Items.Add(item);
        }
        public void RefreshTheme()
        {
            themeVersion++;
            root.RequestedTheme = owner.RootGrid.ActualTheme;
            root.Background = contrast.HighContrast ? new SolidColorBrush(settings.UIElementColor(UIElementType.Window)) : owner.ContractBrush("PanelBg");
            status.Foreground = contrast.HighContrast ? new SolidColorBrush(settings.UIElementColor(UIElementType.WindowText)) : owner.ContractBrush("PanelFg");
            foreach (TextBlock item in statusItems.Children) item.Foreground = status.Foreground;
            ModelessDialogWindow.ApplyWindowCaption(window, root.RequestedTheme, owner.ThemePalette);
            if (visible && validPage) Draw();
        }
        private double Scale => owner.RootGrid.XamlRoot?.RasterizationScale ?? 1;
        private void Place()
        {
            var area = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int w = (int)Math.Clamp(options.Width * Scale, Math.Min(475, area.Width), area.Width);
            int h = (int)Math.Clamp(options.Height * Scale, Math.Min(300, area.Height), area.Height);
            window.AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        }
        private void FocusQuery() { query.Focus(FocusState.Programmatic); query.SelectAll(); ScheduleInput(); }
        private long? firstResultStart;
        public void Show(string? seed, long started)
        {
            if (!visible)
            {
                // Let snapshot loading overlap the initial window placement. No query
                // against the empty, not-yet-initialized index is needed.
                firstResultStart = started;
                session.Show();
                Place(); visible = true; pulse.Start(); Status();
            }
            if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
            DetachInput();
            window.Activate(); if (seed != null) query.Text = seed;
            FocusQuery();
        }
        private void Hide()
        {
            if (!visible || confirming) return;
            visible = false; filters?.Hide(); DetachInput(); lifetime++; pointerDown = false; pressed = previousPress = null; validPage = false; pulse.Stop(); CancelRead(); session.Hide();
            var scale = root.XamlRoot?.RasterizationScale ?? 1;
            if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
                options = options with { Width = window.AppWindow.Size.Width / scale, Height = window.AppWindow.Size.Height / scale };
            options = options with { Ratio = ratio, Size = sizeWidth, DateWidth = dateWidth, Fuzzy = fuzzy.IsChecked == true };
            window.AppWindow.Hide();
            foreach (var line in pool) line.Detach?.Invoke();
            rows.Children.Clear(); pool.Clear(); hits = []; highlighter = null; last = null; revision = -1;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PrefPath)!);
                var tmp = PrefPath + "." + Guid.NewGuid().ToString("N");
                try { File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(options)); File.Move(tmp, PrefPath, true); }
                finally { File.Delete(tmp); }
            }
            catch { }
        }
        public async Task Shutdown()
        {
            closing = true; confirming = false; session.Changed -= SessionChanged;
            try { Hide(); composition.Dispose(); window.Close(); }
            finally { await session.DisposeAsync(); }
        }

        private Grid header = null!;
        private double TextHeight() => Math.Ceiling(25 * settings.TextScaleFactor);
        private bool Compact => body.ActualWidth < 700;
        private void Columns(Grid grid)
        {
            var (name, size, date) = SearchResultLayout.Widths(body.ActualWidth, ratio, sizeWidth, dateWidth);
            void Width(int i, double value)
            {
                var column = grid.ColumnDefinitions[i];
                if (column.Width.IsStar || column.Width.Value != value) column.Width = new GridLength(value);
            }
            Width(0, name); Width(1, size); Width(2, date);
        }
        private void BuildHeader()
        {
            header = Line(Star, Star, Star, Star);
            header.Margin = new Thickness(0, 0, 16, 0); Put(root, header, 0, 2);
            for (int i = 0; i < 4; i++)
            {
                int col = i, key = i switch { 2 => 3, 3 => 2, _ => i };
                var b = headers[col];
                Id(b, key == 3 ? "Modified" : "Sort" + key); b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.Padding = new Thickness(5, 3, col == 3 ? 5 : 12, 3); b.FontSize = 12;
                var caption = Line(Star, GridLength.Auto);
                Put(caption, new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = col == 1 ? TextAlignment.Right : TextAlignment.Left });
                Put(caption, new TextBlock { FontSize = 12, MinWidth = 12, Margin = new Thickness(4, 0, 0, 0),
                    Visibility = Visibility.Collapsed }, 1);
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.Content = caption;
                b.Click += (_, _) =>
                {
                    if (composition.IsActive || input?.Composing == true) return;
                    reverse = order == key ? !reverse : key == 3; order = key; Read(true);
                };
                Put(header, b, col);
                if (i == 3) continue;
                var thumb = new Thumb { Width = 8, HorizontalAlignment = HorizontalAlignment.Right };
                Id(thumb, "Resize" + i);
                thumb.DragDelta += (_, e) =>
                {
                    if (col == 0) ratio = Math.Clamp(ratio + e.HorizontalChange / Math.Max(1, body.ActualWidth), .16, .75);
                    else if (col == 1) sizeWidth = Math.Clamp(sizeWidth + e.HorizontalChange, 76, 230);
                    else dateWidth = Math.Clamp(header.ColumnDefinitions[2].ActualWidth + e.HorizontalChange, 130, 260);
                    Layout();
                };
                thumb.DoubleTapped += (_, e) => { ratio = .34; sizeWidth = 100; dateWidth = 0; Layout(); e.Handled = true; };
                Put(header, thumb, col);
            }
        }
        private void Layout()
        {
            rowHeight = TextHeight(); capacity = Math.Clamp((int)(body.ActualHeight / rowHeight), 1, 128);
            Columns(header);
            if (visible && pending == null && validPage) Scroll(first);
            if (menuTarget is Intent target && !MenuCurrent(target)) DismissContext();
        }
        private void Scroll(int index)
        {
            if (pending != null || composition.IsActive || input?.Composing == true) return;
            if (index != first) DismissContext();
            first = Math.Clamp(index, 0, Math.Max(0, count - capacity));
            if (selected < first || selected >= first + capacity)
            {
                selected = -1;
                selectedPath = null; remembered = null;
            }
            if (validPage && first >= pageStart && first + Math.Min(count, capacity) <= pageStart + hits.Length) Draw();
            else if (pending == null) Read(false);
        }
        private void Select(int index)
        {
            if (count == 0 || pending != null || !validPage) { focusRow = false; return; }
            DismissContext();
            selected = Math.Clamp(index, 0, count - 1);
            selectedPath = null;
            Scroll(Math.Clamp(first, selected - capacity + 1, selected));
        }
        private void Changed()
        {
            if (!visible || composition.IsActive) return;
            focusRow = false; selected = first = 0; selectedPath = null; order = -1; reverse = false;
            remembered = null; Read(false, true);
        }
        private void CancelRead() { DismissContext(); generation++; validPage = false; pending?.Cancel(); pending = null; }
        private async void Read(bool locate, bool typing = false)
        {
            if (!visible) return;
            CancelRead(); int ticket = generation;
            using var source = new CancellationTokenSource(); pending = source;
            var token = source.Token;
            string text = query.Text;
            bool loose = fuzzy.IsChecked == true;
            string? path = locate ? selectedPath : null;
            int oldRow = selected - first;
            message = null;
            try
            {
                if (typing)
                {
                    long now = Stopwatch.GetTimestamp();
                    double gap = Stopwatch.GetElapsedTime(lastEdit, now).TotalMilliseconds;
                    lastEdit = now;
                    // Isolated edits and committed IME phrases run immediately.
                    int delay = SearchResultLayout.Delay(gap);
                    if (delay > 0) await Task.Delay(delay, token);
                }
                UpdateToday();
                var filter = activeFilter;
                long start = session.Status.Revision;
                int found = path == null ? (count == 0 && first == 0 ? 0 : selected) : await session.LocateAsync(path, text, loose, order, reverse, token, filter: filter);
                if (ticket != generation) return;
                int offset = path != null && found >= 0 ? Math.Max(0, found - Math.Max(0, oldRow)) : first;
                long queryMs;
                for (int attempt = 0; ; attempt++)
                {
                    if (attempt > 3) throw new InvalidDataException();
                    int skip = Math.Max(0, offset - (128 - capacity) / 3);
                    long queryStart = Stopwatch.GetTimestamp();
                    var page = await session.SearchAsync(text, loose, order, reverse, skip, 128, token, filter: filter);
                    if (ticket != generation) return;
                    queryMs = (long)Stopwatch.GetElapsedTime(queryStart).TotalMilliseconds;
                    if (page.Revision != start || session.Status.Revision != page.Revision)
                    {
                        // A publication can precede its status event. Do not spin against the writer.
                        await Task.Delay(45, token);
                        if (ticket == generation) Read(true);
                        return;
                    }
                    int target = Math.Clamp(path == null ? first : offset, 0, Math.Max(0, page.Total - capacity));
                    if (target < skip || target + Math.Min(page.Total, capacity) > skip + page.Items.Length)
                    { first = offset = target; continue; }
                    first = target; count = page.Total; selected = found >= first && found < Math.Min(count, first + capacity) ? found :
                        path == null && count > 0 && first == 0 && found == 0 ? 0 : -1;
                    if (path != null && selected >= 0 && remembered is Hit prior)
                    {
                        var next = page.Items[selected - skip];
                        // The query-mode flag participates in Hit equality. Only restore the
                        // highlight across that change; commands always use the fresh Hit.
                        bool sameFile = rememberedNameOnly != filter.NameOnly && next.FileId != 0 &&
                            next.FileId == prior.FileId && next.Name == prior.Name && next.Folder == prior.Folder &&
                            next.LastWriteUtcTicks == prior.LastWriteUtcTicks && next.Size == prior.Size && next.State == prior.State;
                        if (prior != next && !sameFile) selected = -1;
                    }
                    if (path != null && selected < 0) { selectedPath = null; remembered = null; message = L("原项已变化，请重新选择。", "Item changed. Select again."); }
                    displayedQuery = text;
                    highlighter = new SearchHighlighter(text, loose, filter);
                    pageStart = skip; hits = page.Items; revision = page.Revision; validPage = true;
                    break;
                }
                Draw();
                if (firstResultStart is long opened && hits.Length > 0 && ticket == generation)
                {
                    firstResultStart = null;
                    Logger.Info($"[PDF-SEARCH] firstRowsMs={(long)Stopwatch.GetElapsedTime(opened).TotalMilliseconds} queryAwaitMs={queryMs}");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (ticket != generation) return;
                message = e is ArgumentException ? L("请检查搜索语法，最多 16 个词、2048 个字符。", "Check syntax. Limit: 16 terms, 2048 characters.") : L("索引不可用，请重试校对。", "Index unavailable. Retry checking.");
                revision = session.Status.Revision;
                validPage = false; count = 0; hits = []; Draw();
            }
            finally { if (ticket == generation) { pending = null; Status(false); } }
        }
        private Hit? Current => selected >= first && selected < first + capacity && selected >= pageStart && selected < pageStart + hits.Length ? hits[selected - pageStart] : null;
        private static string Size(ulong bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:N2} MB" : bytes >= 1024 ? $"{bytes / 1024d:N1} KB" : $"{bytes} B";
        private sealed class ResultRow(Button button, Grid cells)
        {
            internal readonly Button Button = button;
            internal readonly Grid Cells = cells;
            internal int Theme = -1, Budget, Ticket = -1;
            internal Action? Detach;
            internal bool Active;
            internal double Width = -1, Ratio, Size, Date;
            internal Hit? Item;
        }
        private readonly System.Collections.Generic.List<ResultRow> pool = new();
        private ResultRow CreateRow()
        {
            var grid = Line(Star, Star, Star, Star);
            for (int c = 0; c < 4; c++) Put(grid, new TextBlock
            {
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = c == 1 ? TextAlignment.Right : TextAlignment.Left,
                Margin = new Thickness(7, 0, 7, 0)
            }, c);
            var row = new Button
            {
                Content = grid, Padding = new Thickness(0), BorderThickness = new Thickness(0), MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            // The opaque content grid paints over the Button template in every state.
            // The template must never replace only the background of a selected row.
            foreach (var resource in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
                row.Resources[resource] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var line = new ResultRow(row, grid);
            pool.Add(line); rows.Children.Add(row);
            void BeginPress(object sender, PointerRoutedEventArgs e)
            {
                pressSerial++; pointerDown = true;
                previousPress = pressed; pressed = Capture(row) ?? new Intent(default, generation, -1, revision);
            }
            void EndPress(object sender, PointerRoutedEventArgs e)
            {
                int serial = pressSerial;
                queue.TryEnqueue(() => { if (pressSerial == serial) pointerDown = false; });
            }
            void CancelPress(object sender, PointerRoutedEventArgs e)
            {
                pointerDown = false; pressed = previousPress = null;
            }
            void Click(object sender, RoutedEventArgs e)
            {
                if (pointerDown && pressed != Capture(row)) { Stale(); return; }
                Pick(row);
            }
            void Double(object sender, DoubleTappedRoutedEventArgs e)
            {
                if (pressed is Intent intent && previousPress == intent && Capture(row) == intent && Pick(row))
                    Open(false, intent);
                else Stale();
                e.Handled = true;
            }
            void Requested(UIElement sender, ContextRequestedEventArgs e)
            {
                bool pointer = e.TryGetPosition(row, out var position);
                if (pointer && pressed != Capture(row)) Stale();
                else if (Pick(row)) Context(row, pointer ? position : null);
                e.Handled = true;
            }
            PointerEventHandler downHandler = BeginPress, endHandler = EndPress, cancelHandler = CancelPress;
            row.AddHandler(UIElement.PointerPressedEvent, downHandler, true);
            row.AddHandler(UIElement.PointerReleasedEvent, endHandler, true);
            row.AddHandler(UIElement.PointerCaptureLostEvent, endHandler, true);
            row.AddHandler(UIElement.PointerCanceledEvent, cancelHandler, true);
            row.Click += Click; row.DoubleTapped += Double; row.ContextRequested += Requested;
            void Paint(DependencyObject sender, DependencyProperty property) => PaintRow(line);
            long over = row.RegisterPropertyChangedCallback(ButtonBase.IsPointerOverProperty, Paint);
            long press = row.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, Paint);
            line.Detach = () =>
            {
                row.UnregisterPropertyChangedCallback(ButtonBase.IsPointerOverProperty, over);
                row.UnregisterPropertyChangedCallback(ButtonBase.IsPressedProperty, press);
                row.RemoveHandler(UIElement.PointerPressedEvent, downHandler);
                row.RemoveHandler(UIElement.PointerReleasedEvent, endHandler);
                row.RemoveHandler(UIElement.PointerCaptureLostEvent, endHandler);
                row.RemoveHandler(UIElement.PointerCanceledEvent, cancelHandler);
                row.Click -= Click; row.DoubleTapped -= Double; row.ContextRequested -= Requested;
                ToolTipService.SetToolTip(row, null);
                row.Tag = null; line.Detach = null;
            };
            return line;
        }
        private void PaintRow(ResultRow line)
        {
            var row = line.Button;
            bool active = line.Active;
            var bg = contrast.HighContrast
                ? new SolidColorBrush(settings.UIElementColor(active ? UIElementType.Highlight : UIElementType.Window))
                : owner.ContractBrush(active ? "DrawingSelectionBg" : row.IsPressed ? "ControlPressedBg" :
                    row.IsPointerOver ? "ControlHoverBg" : "PanelBg");
            var fg = contrast.HighContrast
                ? new SolidColorBrush(settings.UIElementColor(active ? UIElementType.HighlightText : UIElementType.WindowText))
                : owner.ContractBrush(active ? "DrawingSelectionFg" : "PanelFg");
            line.Cells.Background = row.Background = bg;
            row.Foreground = fg;
            foreach (TextBlock cell in line.Cells.Children) cell.Foreground = fg;
        }
        private static void Highlight(TextBlock cell, string prefix, string value, MatchRange[] ranges, int start = 0, int end = -1, string suffix = "")
        {
            if (end < 0) end = value.Length;
            cell.Inlines.Clear();
            int pos = start;
            foreach (var span in ranges)
            {
                int at = Math.Max(pos, span.Start);
                int until = Math.Min(end, span.Start + span.Length);
                if (until <= at) continue;
                if (at > pos || prefix.Length != 0) cell.Inlines.Add(new Run { Text = prefix + value[pos..at] });
                prefix = "";
                cell.Inlines.Add(new Run { Text = value[at..until], FontWeight = Microsoft.UI.Text.FontWeights.Bold });
                pos = until;
            }
            if (pos == start) cell.Text = prefix + value[start..end] + suffix;
            else if (pos < end || suffix.Length != 0) cell.Inlines.Add(new Run { Text = value[pos..end] + suffix });
        }

        private SearchResultLayout.FolderSlice FolderFor(Hit item, int budget)
        {
            int common = 0;
            // At most the current result page. Never open a directory to disambiguate.
            foreach (var other in hits)
            {
                if (!string.Equals(other.Name, item.Name, StringComparison.OrdinalIgnoreCase) ||
                    other.Folder == item.Folder) continue;
                common = Math.Max(common, SearchResultLayout.CommonTail(item.Folder, other.Folder));
            }
            return SearchResultLayout.Slice(item.Folder, budget, common);
        }
        private void Draw()
        {
            if (!visible) return;
            updating = true;
            bar.ViewportSize = bar.LargeChange = capacity; bar.Maximum = Math.Max(0, count - capacity); bar.Value = first;
            updating = false;
            string[] names = [L("文件名", "Name"), L("大小", "Size"), Compact ? L("修改", "Modified") : L("修改时间", "Date modified"), L("路径", "Path")];
            for (int i = 0; i < headers.Length; i++)
            {
                int key = i switch { 2 => 3, 3 => 2, _ => i };
                var name = names[i] + (key == order ? reverse ? " ↓" : " ↑" : "");
                if (AutomationProperties.GetName(headers[i]) == name) continue;
                var caption = (Grid)headers[i].Content;
                ((TextBlock)caption.Children[0]).Text = names[i];
                var arrow = (TextBlock)caption.Children[1];
                arrow.Text = reverse ? "↓" : "↑";
                arrow.Visibility = key == order ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetName(headers[i], name);
            }
            if (validPage && Current is Hit picked) { selectedPath = picked.PathName; remembered = picked; rememberedNameOnly = activeFilter.NameOnly; }
            int n = first < pageStart ? 0 : Math.Min(capacity, Math.Max(0, pageStart + hits.Length - first));
            int budget = Math.Max(4, (int)((body.ActualWidth - header.ColumnDefinitions.Take(3).Sum(c => c.Width.Value) - 18) / (6.8 * settings.TextScaleFactor)));
            for (int i = n; i < pool.Count; i++)
            {
                var spare = pool[i];
                if (spare.Item == null) continue;
                spare.Item = null; spare.Button.Tag = null; spare.Button.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(spare.Button, null);
                AutomationProperties.SetName(spare.Button, "");
                AutomationProperties.SetHelpText(spare.Button, "");
                foreach (TextBlock cell in spare.Cells.Children) cell.Text = "";
            }
            for (int i = 0; i < n; i++)
            {
                int index = first + i;
                Hit item = hits[index - pageStart];
                var line = i < pool.Count ? pool[i] : CreateRow();
                var row = line.Button;
                bool active = selected == index;
                bool changed = line.Item != item;
                bool layout = line.Width != body.ActualWidth || line.Ratio != ratio || line.Size != sizeWidth || line.Date != dateWidth;
                if (layout)
                {
                    Columns(line.Cells);
                    line.Width = body.ActualWidth; line.Ratio = ratio; line.Size = sizeWidth; line.Date = dateWidth;
                }
                if (row.Height != rowHeight) row.Height = rowHeight;
                bool tab = active || (i == 0 && (selected < first || selected >= first + n));
                if (row.IsTabStop != tab) row.IsTabStop = tab;
                if (line.Theme != themeVersion || active != line.Active)
                {
                    line.Theme = themeVersion; line.Active = active;
                    PaintRow(line);
                }
                if (!changed && line.Ticket == generation && line.Budget == budget) continue;
                line.Item = item; line.Ticket = generation; line.Budget = budget;
                string cloud = item.State == Presence.Remote ? L("☁ 云端  ", "☁ Cloud  ") : item.State == Presence.Unavailable ? L("待核  ", "Check  ") : "";
                if (changed)
                {
                    row.Tag = item;
                    var time = item.LastWriteTimeUtc?.ToLocalTime();
                    string path = item.PathName;
                    AutomationProperties.SetName(row, cloud + path);
                    AutomationProperties.SetHelpText(row, time?.ToString("yyyy-MM-dd HH:mm:ss") ?? L("修改时间未知", "Date modified unknown"));
                    ToolTipService.SetToolTip(row, path + "   " + item.Size.ToString("N0") + " B   " + time?.ToString("yyyy-MM-dd HH:mm:ss"));
                    ((TextBlock)line.Cells.Children[1]).Text = Size(item.Size);
                    ((TextBlock)line.Cells.Children[2]).Text = time?.ToString("yyyy-MM-dd HH:mm") ?? "—";
                }
                var match = highlighter!.Match(item);
                Highlight((TextBlock)line.Cells.Children[0], cloud, item.Name, match.Name);
                var slice = FolderFor(item, budget);
                Highlight((TextBlock)line.Cells.Children[3], slice.Prefix, item.Folder, match.Folder, slice.Start, slice.End, slice.Suffix);
                row.Visibility = Visibility.Visible;
            }
            if (focusRow && selected >= first && selected - first < n)
            {
                focusRow = false;
                ((Button)rows.Children[selected - first]).Focus(FocusState.Keyboard);
            }
        }
        private bool Ready => visible && !closing && validPage && pending == null && !composition.IsActive &&
            input?.Composing != true && displayedQuery == query.Text && revision == session.Status.Revision;
        private Intent? Capture(Button row)
        {
            if (!Ready || row.Tag is not Hit hit) return null;
            int i = rows.Children.IndexOf(row);
            int index = first + i;
            if (i < 0 || i >= capacity || index < pageStart || index >= pageStart + hits.Length || hits[index - pageStart] != hit) return null;
            return new Intent(hit, generation, index, revision);
        }
        private void Stale()
        {
            if (closing || !visible) return;
            message = L("原项已变化，请重新选择。", "Item changed. Select again."); Status(false);
        }
        private bool Pick(Button row)
        {
            if (Capture(row) is not Intent target) { Stale(); return false; }
            selected = target.Index; message = null; Draw(); Status(false); return true;
        }
        private void Status(bool update = true)
        {
            if (!visible) return;
            var s = session.Status;
            if (s.Revision != revision) DismissContext();
            if (last?.Scanning != s.Scanning) refresh.Content = s.Scanning ? L("停止", "Stop") : L("快速校对", "Quick check");
            last = s;
            string phase = s.Phase switch
            {
                SearchPhase.Building => L("建库中，部分结果", "Building · partial"),
                SearchPhase.Checking => L("校对中", "Checking"),
                SearchPhase.Rebuilding => L("重建中", "Rebuilding"),
                SearchPhase.Waiting => L("等待其他窗口", "Waiting for writer"),
                SearchPhase.Loading => L("加载中", "Loading"),
                SearchPhase.Error => L("索引不可用，按 F5 重试", "Index unavailable. Press F5 to retry"),
                SearchPhase.Stopped => L("已停止", "Stopped"),
                SearchPhase.Cleared => L("已清除", "Cleared"),
                _ => count == 0 ? L("无匹配", "No matches") : L("已就绪", "Ready")
            };
            string summary = (message == null ? "" : message + "   ") + L($"命中 {count:N0} / 已索引 {s.Count:N0}", $"{count:N0} matches / {s.Count:N0} indexed") + "   " + phase +
                L($"   卷 {s.Completed}/{s.Volumes} · 增量 {s.Incremental} · 补扫 {s.Full} · 受限编号 {s.Blocked} · 待复核 {s.Pending} · 跳过 {s.Skipped} · 失败 {s.Failed}",
                  $"   Volumes {s.Completed}/{s.Volumes} · Incremental {s.Incremental} · Full {s.Full} · Restricted IDs {s.Blocked} · Pending {s.Pending} · Skipped {s.Skipped} · Failed {s.Failed}");
            // Each label and value is a single measured item. The first TextBlock
            // remains the live region and exposes the complete original UIA name.
            if (statusSummary != summary)
            {
                var parts = summary.Replace(" / ", "   ").Replace(" · ", "   ").Split("   ", StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i == statusItems.Children.Count)
                    {
                        var extra = new TextBlock { FontSize = status.FontSize, Margin = status.Margin, Foreground = status.Foreground };
                        AutomationProperties.SetAccessibilityView(extra, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                        statusItems.Children.Add(extra);
                    }
                    var item = (TextBlock)statusItems.Children[i];
                    item.TextWrapping = parts[i].Length > 32 ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    if (item.Text != parts[i]) item.Text = parts[i];
                }
                while (statusItems.Children.Count > parts.Length) statusItems.Children.RemoveAt(statusItems.Children.Count - 1);
                AutomationProperties.SetName(status, summary);
                statusSummary = summary;
            }
            if (update && revision != s.Revision && pending == null && !composition.IsActive && input?.Composing != true &&
                s.Phase != SearchPhase.Error && (s.Count > 0 || s.Phase is not (SearchPhase.Idle or SearchPhase.Loading))) Read(true);
        }

        private void Refresh(bool rebuild)
        {
            CancelRead(); revision = -1;
            var s = session.Status; message = null;
            if (!s.Writer && s.Phase == SearchPhase.Waiting) message = L("其他窗口正在校对，请稍后再试。", "Another window is checking. Retry later.");
            else if (s.Scanning && !rebuild) session.Stop();
            else session.Refresh(rebuild);
            Status();
        }

        private async Task<bool> Confirm(string caption, string detail, string action)
        {
            if (confirming || closing || !visible) return false;
            confirming = true;
            try
            {
                var prompt = new ContentDialog
                {
                    XamlRoot = root.XamlRoot,
                    Title = caption,
                    Content = detail,
                    PrimaryButtonText = action,
                    DefaultButton = ContentDialogButton.Close,
                    CloseButtonText = L("取消", "Cancel")
                };
                return await prompt.ShowAsync() == ContentDialogResult.Primary && !closing;
            }
            finally { confirming = false; }
        }
        private async void ClearIndex()
        {
            try
            {
                if (await Confirm(L("清除本机索引？", "Clear index?"), L("仅清除本机 PDF 搜索索引。文件不受影响。", "Only local PDF search data will be removed. Your files are unaffected."), L("清除", "Clear")))
                { CancelRead(); revision = -1; session.Clear(); Status(); }
            }
            catch { message = L("无法清除，请稍后重试。", "Cannot clear now. Retry later."); Status(false); }
        }
        private MenuFlyout? rowMenu;
        private Intent? menuTarget;
        private int menuSerial;
        private bool? menuChoice;
        private bool menuClosed = true;

        private void DismissContext()
        {
            if (menuTarget == null) return;
            menuSerial++; menuTarget = null; menuChoice = null;
            if (!menuClosed) rowMenu?.Hide();
        }
        private bool MenuCurrent(Intent target) => Ready && target.Ticket == generation &&
            target.Index == selected && target.Revision == revision && Current == target.Item;
        private void DispatchChoice()
        {
            if (!menuClosed || menuChoice is not bool keep || menuTarget is not Intent target) return;
            int serial = menuSerial;
            menuChoice = null;
            // Never move focus or mutate the reader during flyout dismissal.
            queue.TryEnqueue(() =>
            {
                if (closing || !visible || serial != menuSerial) return;
                menuTarget = null;
                if (MenuCurrent(target)) Open(keep, target); else Stale();
            });
        }
        private MenuFlyout CreateRowMenu()
        {
            var menu = new MenuFlyout();
            menu.Closed += (_, _) =>
            {
                menuClosed = true; DispatchChoice();
                int serial = menuSerial;
                queue.TryEnqueue(() =>
                {
                    if (serial == menuSerial && menuClosed && menuChoice == null) menuTarget = null;
                });
            };
            AddItem(menu, L("打开", "Open"), () => { menuChoice = false; DispatchChoice(); });
            AddItem(menu, L("打开并继续搜索", "Open and keep searching"), () => { menuChoice = true; DispatchChoice(); });
            AddItem(menu, L("定位文件夹", "Show in folder"), async () =>
            {
                if (menuTarget is not Intent target || !MenuCurrent(target)) { Stale(); return; }
                int epoch = lifetime;
                try
                {
                    string? folder = Path.GetDirectoryName(target.Item.PathName);
                    if (folder == null || !Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\") ||
                        !await Launcher.LaunchFolderPathAsync(folder)) throw new IOException();
                }
                catch { if (epoch == lifetime) { message = L("无法定位文件。", "Cannot locate file."); Status(false); } }
            });
            AddItem(menu, L("复制路径", "Copy path"), () =>
            {
                if (menuTarget is Intent target && MenuCurrent(target)) Copy(target.Item); else Stale();
            });
            return menu;
        }
        private void Context(Button row, Windows.Foundation.Point? anchor = null)
        {
            if (!menuClosed || Capture(row) is not Intent target) return;
            rowMenu ??= CreateRowMenu();
            menuSerial++; menuTarget = target; menuChoice = null; menuClosed = false;
            try
            {
                if (anchor.HasValue) rowMenu.ShowAt(row, new FlyoutShowOptions { Position = anchor.Value });
                else rowMenu.ShowAt(row);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                menuClosed = true; menuTarget = null; Stale();
            }
        }
        private void Copy(Hit hit)
        {
            try { var data = new DataPackage(); data.SetText(hit.PathName); Clipboard.SetContent(data); }
            catch { message = L("剪贴板不可用。", "Clipboard unavailable."); Status(false); }
        }
        private void Key(object sender, KeyRoutedEventArgs e)
        {
            if (editingFilters || confirming || composition.OwnsKey(e) || this.input?.Composing == true) return;
            bool ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
            var focus = FocusManager.GetFocusedElement(root.XamlRoot);
            bool input = ReferenceEquals(focus, query);
            bool result = focus is Button b && b.Tag is Hit;
            if (result && e.Key == VirtualKey.F10 && (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0)
            {
                var row = (Button)focus;
                if (Pick(row)) Context(row);
            }
            else if (e.Key is VirtualKey.Escape or VirtualKey.F5) SearchCommand(e.Key, ctrl, false);
            else if (ctrl && e.Key == VirtualKey.F) FocusQuery();
            else if (!input && !result) return;
            else if (ctrl && e.Key == VirtualKey.C && result && Pick((Button)focus) && Current is Hit copy) Copy(copy);
            else if (e.Key == VirtualKey.Enter && result && !Pick((Button)focus)) return;
            else if (!SearchCommand(e.Key, ctrl, result)) return;
            e.Handled = true;
        }
        private bool SearchCommand(VirtualKey key, bool ctrl, bool result)
        {
            if (key == VirtualKey.Escape) Hide();
            else if (key == VirtualKey.F5) Refresh(ctrl);
            else if (key == VirtualKey.Enter) Open(ctrl);
            else
            {
                int anchor = selected < 0 ? first : selected;
                int next = key switch
                {
                    VirtualKey.Down => selected < 0 ? first : selected + 1,
                    VirtualKey.Up => anchor - 1,
                    VirtualKey.PageDown => anchor + capacity,
                    VirtualKey.PageUp => anchor - capacity,
                    VirtualKey.Home when result => 0,
                    VirtualKey.End when result => count - 1,
                    _ => int.MinValue
                };
                if (next == int.MinValue) return false;
                focusRow = result;
                Select(next);
            }
            return true;
        }
        private bool Blocked() => owner._shutdownRequested || owner._closePromptActive || owner._saveRunning ||
            owner._pageEditInFlight || owner._historyRunning || owner._documentOutputBusy || owner._restoreInFlight > 0 ||
            owner._pendingOpenRequests != 0 || owner._review != null || owner._inlineTextEditor != null ||
            owner._contentEditBusy || owner._contentTextLoading || owner._contentTextEditor != null || DialogHost.IsOpen;
        private async void Open(bool keep, Intent? requested = null)
        {
            if (opening || confirming || closing || !visible || composition.IsActive || input?.Composing == true) return;
            if (!Ready || Current is not Hit hit) { if (count > 0 || requested != null) Stale(); return; }
            var intent = new Intent(hit, generation, selected, revision);
            if (requested != null && requested.Value != intent) { Stale(); return; }
            opening = true;
            int epoch = lifetime;
            bool StillCurrent() => lifetime == epoch && Ready && intent.Ticket == generation &&
                intent.Index == selected && intent.Revision == revision && Current == hit;
            bool cloudConsent = false;
            void ChangedItem()
            {
                if (epoch != lifetime || closing || !visible) return;
                if (!cloudConsent) { Stale(); return; }
                message = L("云端文件或搜索结果已变化，请校对后重新选择。", "Cloud file or results changed. Check and select again.");
                Status(false);
            }
            var filter = activeFilter;
            bool CanContinue() => StillCurrent() && !owner._shutdownRequested && !owner._closePromptActive &&
                    !owner._saveRunning && !owner._pageEditInFlight && !owner._historyRunning && !owner._documentOutputBusy &&
                    owner._restoreInFlight == 0 && owner._review == null && owner._inlineTextEditor == null &&
                    !owner._contentEditBusy && !owner.BlockDraftNavigation() && !DialogHost.IsOpen;
            async Task<FileStream?> Acquire()
            {
                if (!CanContinue()) return null;
                var stream = await session.OpenReadAsync(hit, cloudConsent, filter: filter);
                try
                {
                    if (!CanContinue()) return null;
                    var owned = stream;
                    stream = null;
                    return owned;
                }
                finally { stream?.Dispose(); }
            }
            async Task<bool> Verify()
            {
                if (!CanContinue()) return false;
                var result = await session.CheckAsync(hit, filter: filter);
                if (!CanContinue() || !(result == AccessResult.Ready || cloudConsent && result == AccessResult.Cloud)) return false;
                // A path can now name a different file than the tab already in memory.
                // Protect that tab and its edits instead of silently switching to it.
                if (owner._book.FindByPath(hit.PathName) is not { } existing) return true;
                return hit.FileId != 0 && existing.DiskVersion?.Identity is string identity &&
                    identity.EndsWith($":{hit.FileId:x16}", StringComparison.OrdinalIgnoreCase);
            }
            string busy = L("请先完成阅读器中的操作或草稿，再打开。", "Finish the current reader operation or draft first.");
            try
            {
                if (Blocked()) { message = busy; return; }
                var access = await session.CheckAsync(hit, filter: filter);
                if (!StillCurrent()) { ChangedItem(); return; }
                if (access == AccessResult.Cloud)
                {
                    if (!await Confirm(L("打开云端文件？", "Open cloud file?"), hit.Name + (hit.Size > 0 ? "   " + Size(hit.Size) : "") +
                        L("\n可能需要下载文件。", "\nThis may download the file."), L("打开", "Open"))) return;
                    if (!StillCurrent()) { ChangedItem(); return; }
                    cloudConsent = true;
                    access = await session.CheckAsync(hit, filter: filter);
                    if (!StillCurrent()) { ChangedItem(); return; }
                    if (access == AccessResult.Cloud) access = AccessResult.Ready;
                }
                if (access != AccessResult.Ready)
                {
                    if (cloudConsent && access == AccessResult.Changed) { ChangedItem(); return; }
                    message = access switch
                    {
                        AccessResult.Denied => L("没有读取权限。", "Access denied."),
                        AccessResult.Busy => L("文件正在使用，请重试。", "File in use. Retry."),
                        AccessResult.Unsafe => L("无法安全打开该路径。", "Unsafe path."),
                        _ => L("文件已变化、为空或不可用，请重新校对。", "File changed, empty or unavailable. Check again.")
                    };
                    return;
                }
                if (!StillCurrent()) { ChangedItem(); return; }
                if (Blocked()) { message = busy; return; }
                // Keep the active search window and its focus intact for Ctrl+Enter
                // and the equivalent menu action. Do not retain a recyclable row
                // or flyout item across the asynchronous document load.
                if (!keep) owner.Activate();
                bool success = await owner.OpenPdfAsync(hit.PathName, verifySearch: Verify, searchSource: Acquire);
                if (!visible || closing || epoch != lifetime) return;
                if (!StillCurrent() || !success && cloudConsent)
                {
                    if (!keep && !owner._shutdownRequested) window.Activate();
                    ChangedItem(); return;
                }
                if (success && !keep) { Hide(); return; }
                message = success ? null : L("未打开文件，请核对原项并重新选择。", "File not opened. Check and select again.");
                if (!keep && !owner._shutdownRequested) window.Activate();
            }
            catch { if (epoch == lifetime) message = L("未能打开，请核对文件状态并重试。", "Cannot open. Check the file and retry."); }
            finally { opening = false; Status(false); }
        }
    }
}

