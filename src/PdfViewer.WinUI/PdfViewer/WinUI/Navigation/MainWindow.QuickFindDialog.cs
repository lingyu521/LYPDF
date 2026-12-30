// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Navigation;
using PdfViewer.WinUI.Dialogs;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private sealed partial class QuickFindDialog
    {
        private readonly ContentDialog _dialog = Identify(new ContentDialog(), "QuickFindDialog");
        private readonly TextBox _query = Identify(new TextBox
        {
            PlaceholderText = UiText.L("页码、图号、页面标签、书签路径或图名"),
            MaxLength = QuickFindIndex.MaxQuery
        }, "QuickFindQuery");
        private readonly ListView _results = Identify(new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            ItemTemplate = (DataTemplate)XamlReader.Load(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<Grid MinHeight='44' HorizontalAlignment='Stretch'/></DataTemplate>")
        }, "QuickFindResults");
        private readonly Button _back = Command("QuickFindBack", UiText.L("后退"));
        private readonly Button _next = Command("QuickFindForward", UiText.L("前进"));
        private readonly Button _jump = Command("QuickFindJump", UiText.L("跳转"));
        private readonly Button _cancel = Command("QuickFindCancel", UiText.L("取消"));
        private readonly TextBlock _status = Identify(new TextBlock
        {
            Text = UiText.L("正在读取图纸信息…"), TextWrapping = TextWrapping.Wrap
        }, "QuickFindStatus");
        private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        private readonly Image _image = Identify(new Image { Stretch = Stretch.Uniform }, "QuickFindPreview");
        private readonly TextBlock _caption = new() { HorizontalAlignment = HorizontalAlignment.Center };
        private readonly CancellationTokenSource _lifetime = new();
        private CancellationTokenSource? _filter;
        private CancellationTokenSource? _paint;
        private QuickFindIndex? _index;
        private bool _partial;
        private bool _enterPending;
        private bool _recent;

        private static T Identify<T>(T control, string id) where T : FrameworkElement
        {
            AutomationProperties.SetAutomationId(control, id);
            return control;
        }

        private static Button Command(string id, string label) =>
            Identify(new Button { Content = label, MinWidth = 56, Padding = new Thickness(10, 4, 10, 4) }, id);

        private static void Row(Grid grid, FrameworkElement element, bool stretch = false)
        {
            Grid.SetRow(element, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition { Height = stretch
                ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            grid.Children.Add(element);
        }

        private Grid Layout(out SizeChangedEventHandler resize)
        {
            var size = owner.RootGrid.XamlRoot.Size;
            var root = new Grid
            {
                Width = Math.Clamp(size.Width - 102, 248, 784),
                Height = Math.Clamp(size.Height - 176, 224, 490),
                RowSpacing = 8
            };
            var heading = new Grid { ColumnSpacing = 8 };
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var file = new TextBlock { Text = session.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(file, file.Text);
            heading.Children.Add(file);
            var position = new TextBlock { Text = UiText.LF($"第 {_pageAtOpen + 1} 页，共 {document.PageCount} 页") };
            Grid.SetColumn(position, 1);
            heading.Children.Add(position);
            Row(root, heading);
            AutomationProperties.SetName(_query, _query.PlaceholderText);
            Row(root, _query);
            Row(root, _status);
            Row(root, _notice);

            var body = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
            var preview = new Grid { RowSpacing = 4 };
            Row(preview, _image, true);
            Row(preview, _caption);
            body.Children.Add(_results);
            body.Children.Add(preview);
            Row(root, body, true);

            var commands = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
            var travel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            travel.Children.Add(_back);
            travel.Children.Add(_next);
            var confirm = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6
            };
            _jump.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            confirm.Children.Add(_jump);
            confirm.Children.Add(_cancel);
            commands.Children.Add(travel);
            commands.Children.Add(confirm);
            Row(root, commands);

            // Reflow when the movable dialog is resized, including at high DPI.
            bool? narrow = null, wrap = null;
            void Resize(double width)
            {
                if (narrow != (width < 650))
                {
                    narrow = width < 650;
                    body.ColumnDefinitions.Clear();
                    body.RowDefinitions.Clear();
                    if (narrow.Value)
                    {
                        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
                        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
                    }
                    else
                    {
                        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                    }
                    Grid.SetColumn(preview, narrow.Value ? 0 : 1);
                    Grid.SetRow(preview, narrow.Value ? 1 : 0);
                }
                if (wrap != (width < 305))
                {
                    wrap = width < 305;
                    commands.RowDefinitions.Clear();
                    if (wrap.Value)
                    {
                        commands.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        commands.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    }
                    Grid.SetRow(confirm, wrap.Value ? 1 : 0);
                }
            }
            Resize(root.Width);
            resize = (_, args) => Resize(args.NewSize.Width);
            root.SizeChanged += resize;
            return root;
        }

        internal async Task ShowAsync()
        {
            _dialog.Resources["ContentDialogMaxWidth"] = 880d;
            var layout = Layout(out var resize);
            _dialog.Content = layout;
            MovableDialog.Enable(_dialog, UiText.L("快速找图"));
            _jump.IsEnabled = false;
            _back.IsEnabled = owner.CanQuickFindHistory(false);
            _next.IsEnabled = owner.CanQuickFindHistory(true);
            using var composition = new TextInputComposition(_query);
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            watch.Tick += CheckDocument;
            _query.TextChanging += Changed;
            _query.PreviewKeyDown += QueryKey;
            _results.PreviewKeyDown += ResultKey;
            _results.ContainerContentChanging += BuildRow;
            _results.SelectionChanged += Selected;
            _results.DoubleTapped += Activate;
            _back.Click += Travel;
            _next.Click += Travel;
            _jump.Click += Jump;
            _cancel.Click += Cancel;
            _dialog.Opened += Opened;
            _dialog.Closing += Closing;
            try
            {
                await DialogHost.ShowAsync(_dialog, owner.RootGrid, 32);
            }
            finally
            {
                watch.Stop();
                watch.Tick -= CheckDocument;
                _lifetime.Cancel();
                _dialog.Opened -= Opened;
                _dialog.Closing -= Closing;
                _back.Click -= Travel;
                _next.Click -= Travel;
                _jump.Click -= Jump;
                _cancel.Click -= Cancel;
                _query.TextChanging -= Changed;
                _query.PreviewKeyDown -= QueryKey;
                _results.PreviewKeyDown -= ResultKey;
                _results.ContainerContentChanging -= BuildRow;
                _results.SelectionChanged -= Selected;
                _results.DoubleTapped -= Activate;
                layout.SizeChanged -= resize;
                _results.ItemsSource = null;
                _image.Source = null;
                _dialog.Content = null;
                _index = null;
                _lifetime.Dispose();
            }

            void Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
            {
                _query.Focus(FocusState.Programmatic);
                watch.Start();
                _ = LoadAsync();
            }
            void Closing(ContentDialog sender, ContentDialogClosingEventArgs args) => _lifetime.Cancel();
            void CheckDocument(object? sender, object args)
            {
                if (!Current()) Expire();
            }
            void Cancel(object sender, RoutedEventArgs args) => _dialog.Hide();
            void Jump(object sender, RoutedEventArgs args) => Accept();
            void Travel(object sender, RoutedEventArgs args)
            {
                bool forward = ReferenceEquals(sender, _next);
                if (Validate() && history.Target(_pageAtOpen, forward) is int page)
                {
                    Target = page;
                    Forward = forward;
                    _dialog.Hide();
                }
            }
            void QueryKey(object sender, KeyRoutedEventArgs args)
            {
                if (composition.OwnsKey(args)) return;
                if (args.Key == VirtualKey.Escape)
                {
                    args.Handled = true;
                    _dialog.Hide();
                }
                else if (args.Key == VirtualKey.Enter)
                {
                    args.Handled = true;
                    if (_index == null || _filter != null) _enterPending = true;
                    else Accept();
                }
                else if (args.Key is VirtualKey.Up or VirtualKey.Down && _results.Items.Count > 0)
                {
                    args.Handled = true;
                    int step = args.Key == VirtualKey.Down ? 1 : -1;
                    _results.SelectedIndex = Math.Clamp(_results.SelectedIndex + step, 0, _results.Items.Count - 1);
                    _results.ScrollIntoView(_results.SelectedItem);
                }
            }
        }

        private void ResultKey(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key is not (VirtualKey.Enter or VirtualKey.Escape) || TextInputComposition.IsCompositionKey(args)) return;
            args.Handled = true;
            if (args.Key == VirtualKey.Escape) _dialog.Hide();
            else Accept();
        }

        private void Activate(object sender, DoubleTappedRoutedEventArgs args)
        {
            if (FindAncestor<ListViewItem>(args.OriginalSource as DependencyObject) is { } row &&
                _results.IndexFromContainer(row) == _results.SelectedIndex) Accept();
        }

        private void Accept()
        {
            if (!Validate() || !_jump.IsEnabled || _results.SelectedItem is not QuickFindResult result) return;
            Target = result.Page;
            _dialog.Hide();
        }

        private bool Validate()
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (Current()) return true;
            Expire();
            return false;
        }

        private void Expire()
        {
            if (_lifetime.IsCancellationRequested) return;
            _lifetime.Cancel();
            _query.IsEnabled = _jump.IsEnabled = _back.IsEnabled = _next.IsEnabled = false;
            _results.ItemsSource = null;
            _image.Source = null;
            _caption.Text = "";
            _notice.Visibility = Visibility.Collapsed;
            _status.Text = UiText.L("文档或页序已变化，请重新打开快速找图。");
        }

        private async Task LoadAsync()
        {
            try
            {
                var index = await ReadIndexAsync(_lifetime.Token);
                if (!Validate()) return;
                _index = index;
                if (index.IsPartial || _partial) WarnPartial();
            }
            catch (OperationCanceledException) { Expire(); return; }
            catch (Exception)
            {
                if (!Validate()) return;
                // A malformed field must not prevent physical page navigation.
                _index = QuickFindIndex.NumbersOnly(document.PageCount);
                WarnPartial();
            }
            await FilterAsync();
        }

        private void WarnPartial()
        {
            _notice.Text = UiText.L("部分信息未载入，仍可按页码查找。");
            _notice.Visibility = Visibility.Visible;
        }

        private void Changed(TextBox sender, TextBoxTextChangingEventArgs args)
        {
            _enterPending = false;
            if (_index != null) _ = FilterAsync();
        }

        private async Task FilterAsync()
        {
            if (!Validate() || _index is not { } index) return;
            _filter?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _filter = request;
            var token = request.Token;
            string text = _query.Text;
            _jump.IsEnabled = false;
            _paint?.Cancel();
            _image.Source = null;
            _caption.Text = "";
            _results.ItemsSource = null;
            _recent = string.IsNullOrWhiteSpace(text);
            _status.Text = UiText.L("正在筛选…");
            try
            {
                QuickFindResult[] rows;
                if (_recent)
                {
                    rows = history.Recent(_pageAtOpen).Select(index.Describe).ToArray();
                }
                else
                {
                    await Task.Delay(70, token);
                    rows = await Task.Run(() => index.Find(text, token), token);
                }
                if (token.IsCancellationRequested || !Validate() || text != _query.Text) return;
                _status.Text = _recent ? UiText.L("最近访问") :
                    rows.Length == 0 ? UiText.L("没有匹配的图纸") : UiText.LF($"找到 {rows.Length} 页");
                AutomationProperties.SetName(_results, _recent ? UiText.L("最近访问") : UiText.L("找图结果"));
                _results.ItemsSource = rows;
                if (rows.Length > 0)
                {
                    _results.SelectedIndex = 0;
                    _results.ScrollIntoView(rows[0]);
                }
                if (_enterPending && rows.Length != 0) Accept();
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested && Validate())
                {
                    _status.Text = UiText.L("没有匹配的图纸");
                    WarnPartial();
                }
            }
            finally
            {
                if (_filter == request)
                {
                    _filter = null;
                    _enterPending = false;
                }
            }
        }

        private void BuildRow(ListViewBase list, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer.ContentTemplateRoot is not Grid row) return;
            row.Children.Clear();
            if (args.InRecycleQueue || args.Item is not QuickFindResult item) return;
            string main = UiText.LF($"第 {item.Page + 1} 页");
            if (item.Label.Length > 0 && item.Label != (item.Page + 1).ToString()) main += "  ·  " + item.Label;
            if (item.Drawing.Length > 0) main += "  ·  " + item.Drawing;
            string full = item.Path.Length == 0 ? main : main + "\n" + item.Path;
            var content = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock { Text = main, TextTrimming = TextTrimming.CharacterEllipsis });
            if (item.Path.Length > 0)
                content.Children.Add(new TextBlock { Text = item.Path, FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(content);
            ToolTipService.SetToolTip(row, full);
            AutomationProperties.SetName(args.ItemContainer, full);
            AutomationProperties.SetAutomationId(args.ItemContainer,
                (_recent ? "QuickFindRecent_" : "QuickFindResult_") + (item.Page + 1));
            args.Handled = true;
        }

        private void Selected(object sender, SelectionChangedEventArgs args)
        {
            _paint?.Cancel();
            _image.Source = null;
            _caption.Text = "";
            _jump.IsEnabled = false;
            if (_results.SelectedItem is not QuickFindResult row || !Validate()) return;
            _jump.IsEnabled = true;
            _ = PreviewAsync(row);
        }

        private async Task PreviewAsync(QuickFindResult row)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _paint = request;
            var token = request.Token;
            bool SelectedNow() => !token.IsCancellationRequested && Validate() &&
                ReferenceEquals(_results.SelectedItem, row);
            try
            {
                _caption.Text = UiText.L("正在加载预览…");
                AutomationProperties.SetName(_image, UiText.LF($"第 {row.Page + 1} 页"));
                await Task.Delay(135, token);
                if (!SelectedNow()) return;
                if (ExistingThumbnail(row.Page) is { } cached)
                {
                    _image.Source = cached;
                    _caption.Text = UiText.L("缩略图");
                    return;
                }
                request.CancelAfter(TimeSpan.FromSeconds(5));
                var bitmap = await Task.Run(() => ReadPreviewAsync(row.Page, token), token);
                if (!SelectedNow()) return;
                if (bitmap.Pixels == null || bitmap.Width is < 1 or > 320 || bitmap.Height is < 1 or > 320 ||
                    bitmap.Pixels.Length != bitmap.Width * bitmap.Height * 4) return;
                _image.Source = MarkBitmap(bitmap);
                _caption.Text = UiText.L("底图预览");
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* A preview failure must not block jumping by page identity. */ }
            finally
            {
                if (_paint == request)
                {
                    _paint = null;
                    if (!_lifetime.IsCancellationRequested && _image.Source == null &&
                        ReferenceEquals(_results.SelectedItem, row) && Validate())
                        _caption.Text = UiText.L("预览加载失败");
                }
            }
        }
    }
}
