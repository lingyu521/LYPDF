// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Search;
using PdfViewer.WinUI.Dialogs;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private sealed partial class LocalSearchWindow
    {
        private SearchFilter activeFilter = new();
        private SearchHighlighter? highlighter;
        private int relativeDays;
        private bool editingFilters;
        private Flyout? filters;
        private readonly Button filterButton = new() { MinHeight = 26, Padding = new Thickness(8, 1, 8, 1) };
        private readonly Button reset = new() { MinHeight = 26, Padding = new Thickness(8, 1, 8, 1) };
        private readonly TextBlock scopeSummary = new()
        {
            FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        private static string FormatDay(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private void AddFilters(ToolbarFlowPanel tools)
        {
            Id(filterButton, "Filters"); Id(reset, "Reset"); Id(scopeSummary, "ScopeSummary");
            reset.Content = L("清除筛选", "Clear filters");
            filterButton.Click += (_, _) =>
            {
                if (composition.IsActive || input?.Composing == true || confirming) return;
                DismissContext();
                filters ??= BuildFilters();
                filters.ShowAt(filterButton);
            };
            reset.Click += (_, _) => ApplyFilters(new(), 0);
            tools.Children.Add(filterButton); tools.Children.Add(reset); tools.Children.Add(scopeSummary);
            tools.SizeChanged += (_, _) => scopeSummary.MaxWidth = Math.Clamp(tools.ActualWidth - 415, 92, 560);
            scopeSummary.MaxWidth = 160;
            ShowFilters();
        }

        private void ShowFilters()
        {
            var f = activeFilter;
            var items = new System.Collections.Generic.List<string>();
            if (f.Drive != null) items.Add(f.Drive);
            if (f.Folder != null) items.Add(Path.GetFileName(f.Folder) is { Length: > 0 } leaf ? leaf : f.Folder);
            if (relativeDays > 0) items.Add(L($"最近 {relativeDays} 天", $"Last {relativeDays} days"));
            else if (f.From is DateOnly from && f.To is DateOnly to) items.Add(FormatDay(from) + " – " + FormatDay(to));
            if (f.NameOnly) items.Add(L("仅文件名", "Name only"));
            if (f.LocalOnly) items.Add(L("仅本地可用", "Available locally"));
            int n = items.Count;
            filterButton.Content = L("筛选", "Filters") + (n == 0 ? "" : $" · {n}");
            reset.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
            scopeSummary.Text = n == 0 ? L("全部 PDF", "All PDFs") : string.Join(" · ", items);
            if (f.Folder != null) items[0] = f.Folder;
            string full = n == 0 ? scopeSummary.Text : string.Join(" · ", items);
            ToolTipService.SetToolTip(scopeSummary, full);
            AutomationProperties.SetName(scopeSummary, full);
            AutomationProperties.SetHelpText(filterButton, full);
        }

        private void UpdateToday()
        {
            var day = DateOnly.FromDateTime(DateTime.Today);
            if (relativeDays != 0 && activeFilter.To != day)
                activeFilter = activeFilter with { From = day.AddDays(1 - relativeDays), To = day };
        }

        private void ApplyFilters(SearchFilter filter, int days)
        {
            DismissContext();
            activeFilter = filter; relativeDays = days;
            UpdateToday(); ShowFilters();
            first = 0; selected = selectedPath == null ? 0 : -1;
            focusRow = false;
            Read(true);
        }

        private Flyout BuildFilters()
        {
            var fields = new StackPanel { Spacing = 6 };
            var scroll = new ScrollViewer { Content = fields, HorizontalScrollMode = ScrollMode.Disabled };
            var panel = new Flyout { Content = scroll };
            var scope = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            scope.Items.Add(L("全部磁盘", "All drives")); scope.Items.Add(L("指定磁盘", "One drive"));
            scope.Items.Add(L("项目文件夹", "Project folder"));
            var drive = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var folder = new TextBox { PlaceholderText = L("绝对路径，含子文件夹", "Full path, including subfolders") };
            var browse = new Button { Content = "…" };
            var directory = Line(Star, GridLength.Auto);
            Put(directory, folder); Put(directory, browse, 1);
            var date = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var title in new[] { L("不限日期", "Any date"), L("最近 7 天", "Last 7 days"),
                L("最近 30 天", "Last 30 days"), L("自定义日期", "Custom dates") }) date.Items.Add(title);
            var dates = Line(Star, Star); dates.ColumnSpacing = 4;
            var from = new TextBox { Header = L("起日", "From"), PlaceholderText = "yyyy-MM-dd" };
            var to = new TextBox { Header = L("止日", "To"), PlaceholderText = "yyyy-MM-dd" };
            Put(dates, from); Put(dates, to, 1);
            var name = SearchCheckBox();
            name.Content = L("仅文件名", "File name only");
            var local = SearchCheckBox();
            local.Content = L("仅本地可用", "Available locally");
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var buttons = Line(Star, Star); buttons.ColumnSpacing = 6;
            var apply = new Button { Content = L("应用", "Apply"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var cancel = new Button { Content = L("取消", "Cancel"), HorizontalAlignment = HorizontalAlignment.Stretch };
            Put(buttons, apply); Put(buttons, cancel, 1);
            Id(scope, "Scope"); Id(drive, "Drive"); Id(folder, "Folder"); Id(browse, "Browse");
            Id(date, "Date"); Id(from, "From"); Id(to, "To"); Id(name, "NameOnly"); Id(local, "LocalOnly");
            Id(apply, "Apply"); Id(cancel, "Cancel");
            AutomationProperties.SetName(scope, L("范围", "Scope"));
            AutomationProperties.SetName(drive, L("磁盘", "Drive"));
            AutomationProperties.SetName(folder, folder.PlaceholderText);
            AutomationProperties.SetName(browse, L("选择文件夹", "Choose folder"));
            AutomationProperties.SetName(date, L("修改时间", "Date modified"));
            foreach (var item in new UIElement[] { scope, drive, directory, date, dates, name, local, error, buttons })
                fields.Children.Add(item);
            void Fail(string text) { error.Text = text; error.Visibility = Visibility.Visible; }
            void Toggle()
            {
                drive.Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                directory.Visibility = scope.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
                dates.Visibility = date.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
                error.Visibility = Visibility.Collapsed;
            }
            scope.SelectionChanged += (_, _) => Toggle();
            date.SelectionChanged += (_, _) => Toggle();
            int serial = 0;
            bool returning = false;
            panel.Opening += async (_, _) =>
            {
                editingFilters = true;
                int ticket = ++serial;
                scroll.Width = Math.Clamp(root.ActualWidth - 72, 190, 340);
                scroll.MaxHeight = Math.Max(108, root.ActualHeight - 82);
                var f = activeFilter;
                if (!returning)
                {
                    scope.SelectedIndex = f.Drive != null ? 1 : f.Folder != null ? 2 : 0;
                    folder.Text = f.Folder ?? "";
                    date.SelectedIndex = relativeDays == 7 ? 1 : relativeDays == 30 ? 2 : f.From == null ? 0 : 3;
                    from.Text = f.From is DateOnly a ? FormatDay(a) : "";
                    to.Text = f.To is DateOnly b ? FormatDay(b) : "";
                    name.IsChecked = f.NameOnly; local.IsChecked = f.LocalOnly;
                }
                returning = false; Toggle();
                drive.Items.Clear();
                try
                {
                    var disks = await session.GetDrivesAsync();
                    if (ticket != serial || closing || !visible) return;
                    foreach (var disk in disks) drive.Items.Add(disk);
                    drive.SelectedIndex = f.Drive == null ? (disks.Length > 0 ? 0 : -1) : Array.IndexOf(disks, f.Drive);
                }
                catch { if (ticket == serial && visible && !closing) Fail(L("无法枚举磁盘。", "Drives unavailable.")); }
            };
            panel.Closed += (_, _) => { serial++; editingFilters = false; };
            browse.Click += (_, _) =>
            {
                int epoch = lifetime;
                panel.Hide();
                queue.TryEnqueue(() =>
                {
                    if (closing || !visible || epoch != lifetime) return;
                    string? chosen = null;
                    try
                    {
                        chosen = Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(window), null,
                            L("目录", "Folder"), "*", L("选择文件夹", "Choose folder"), pickFolder: true);
                    }
                    catch { message = L("无法选择文件夹。", "Cannot select folder."); Status(false); }
                    if (closing || !visible || epoch != lifetime) return;
                    if (!string.IsNullOrEmpty(chosen)) folder.Text = chosen;
                    returning = true; panel.ShowAt(filterButton);
                });
            };
            cancel.Click += (_, _) => panel.Hide();
            apply.Click += (_, _) =>
            {
                string? disk = null, path = null;
                if (scope.SelectedIndex == 1 && (disk = drive.SelectedItem as string) == null)
                { Fail(L("请选择磁盘。", "Select a drive.")); return; }
                if (scope.SelectedIndex == 2)
                {
                    path = SearchResultLayout.ProjectPath(folder.Text);
                    if (path == null)
                    { Fail(L("请输入本机文件夹的完整路径。", "Enter a full local folder path.")); return; }
                }
                DateOnly? begin = null, end = null;
                if (date.SelectedIndex == 3)
                {
                    if (!Day(from.Text, out var a) || !Day(to.Text, out var b) || a > b)
                    { Fail(L("日期格式为 yyyy-MM-dd，起日不能晚于止日。", "Use yyyy-MM-dd with start on or before end.")); return; }
                    begin = a; end = b;
                }
                panel.Hide();
                ApplyFilters(new SearchFilter(disk, path, begin, end, name.IsChecked == true, local.IsChecked == true),
                    date.SelectedIndex switch { 1 => 7, 2 => 30, _ => 0 });
            };
            return panel;
        }

        private static bool Day(string value, out DateOnly result) =>
            DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }
}
