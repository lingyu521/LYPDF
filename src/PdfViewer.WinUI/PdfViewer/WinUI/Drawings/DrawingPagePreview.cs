using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Drawings;
using Windows.Foundation;
using Microsoft.UI.Dispatching;

namespace PdfViewer.WinUI;

internal sealed class DrawingPagePreview : IDisposable
{
    internal sealed record Source(object Key, string Id, string DisplayName, int QuarterTurns,
        Func<CancellationToken, int, Task<RenderedBitmap>> RenderAsync);

    private readonly Image _image = new() { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(.5, .5) };
    private readonly Canvas _canvas = new();
    private readonly Grid _viewport = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly RectangleGeometry _clip = new();
    private readonly CompositeTransform _placement = new();
    private readonly RotateTransform _rotation = new();
    private readonly DispatcherQueueTimer _detailTimer;
    private readonly TextBlock _filename = new()
    {
        FontSize = UiTypography.Caption, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _message = new()
    {
        FontSize = UiTypography.Caption, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        IsHitTestVisible = false
    };
    private readonly Button _left;
    private readonly Button _right;
    private readonly string _title;
    private readonly string _emptyText;
    private CancellationTokenSource? _pending;
    private Source? _source;
    private bool _rotationEnabled = true;
    private int _renderedEdge;
    private double _pageWidth, _pageHeight;
    private double _zoom = 1, _panX, _panY;
    private Point? _drag;

    public event Action<string, int>? RotationRequested;

    public DrawingPagePreview(Border surface, UIElement? assemblyNavigation = null, string? drawingPreviewTag = null)
    {
        bool assembly = assemblyNavigation != null;
        string prefix = assembly ? "assemblyPreview" : drawingPreviewTag ?? "renamePreview";
        _title = UiText.L(assembly ? "页面预览" : "图纸预览");
        _emptyText = UiText.L(assembly ? "选择一个 PDF 查看预览。" : "选择一张图纸查看预览。");
        _left = PreviewButton("↶", UiText.L(assembly ? "向左旋转 90°（用于合并）" : "向左旋转 90°（用于预览和读取）"), prefix + "Left");
        _right = PreviewButton("↷", UiText.L(assembly ? "向右旋转 90°（用于合并）" : "向右旋转 90°（用于预览和读取）"), prefix + "Right");
        surface.Tag = assembly ? "assemblyPagePreview" : drawingPreviewTag ?? "renameDrawingPreview";
        _filename.Tag = prefix + "Filename";
        _message.Tag = prefix + "Message";
        _viewport.Tag = prefix + "Viewport";
        _image.Tag = prefix + "Image";
        surface.Child = BuildContent(assemblyNavigation);
        _detailTimer = surface.DispatcherQueue.CreateTimer();
        _detailTimer.Interval = TimeSpan.FromMilliseconds(180);
        _detailTimer.IsRepeating = false;
        _detailTimer.Tick += (_, _) =>
        {
            int edge = DetailEdge();
            if (_pending == null && _source != null && edge > _renderedEdge)
                StartLoad(_source, edge, 0);
        };
        _canvas.RenderTransform = _placement;
        _viewport.SizeChanged += (_, _) => { PlaceBitmap(); QueueDetail(); };
        _viewport.PointerWheelChanged += (_, e) =>
        {
            var point = e.GetCurrentPoint(_viewport);
            e.Handled = ZoomAt(point.Position, point.Properties.MouseWheelDelta);
        };
        _viewport.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(_viewport);
            if (_image.Source != null && point.Properties.IsLeftButtonPressed && _viewport.CapturePointer(e.Pointer))
            {
                _drag = point.Position;
                e.Handled = true;
            }
        };
        _viewport.PointerMoved += (_, e) =>
        {
            if (_drag is not { } previous)
                return;
            var point = e.GetCurrentPoint(_viewport).Position;
            _panX += point.X - previous.X;
            _panY += point.Y - previous.Y;
            _drag = point;
            PlaceBitmap();
        };
        _viewport.PointerReleased += (_, e) => _viewport.ReleasePointerCapture(e.Pointer);
        _viewport.PointerCaptureLost += (_, _) => _drag = null;
        _viewport.PointerCanceled += (_, _) => _drag = null;
        _left.Click += (_, _) => Rotate(-90);
        _right.Click += (_, _) => Rotate(90);
        AutomationProperties.SetName(_image, _title);
        _canvas.Children.Add(_image);
        _image.RenderTransform = _rotation;
        Clear();
    }

    public void Show(DrawingFolderRow? row) => ShowSource(row == null ? null : new Source(
        (row.Id, row.SourceSha256, row.SourcePath), row.Id, row.RelativePath, row.ReadRotationQuarterTurns,
        (token, edge) => DrawingFolderService.ReadPreviewAsync(row, token, edge)));

    internal void ShowSource(Source? source, string? message = null)
    {
        if (source == null)
        {
            Clear(message);
            return;
        }
        bool same = _source is { } previous && Equals(previous.Key, source.Key);
        _source = source;
        double angle = source.QuarterTurns * 90;
        if (!same || _rotation.Angle != angle)
            ResetView();
        _rotation.Angle = angle;
        if (same && (_pending != null || _image.Source != null))
        {
            PlaceBitmap();
            QueueDetail();
            return;
        }
        CancelPending();
        _image.Source = null;
        _pageWidth = _pageHeight = _renderedEdge = 0;
        _message.Text = UiText.L("正在加载预览…");
        _filename.Text = source.DisplayName;
        ToolTipService.SetToolTip(_filename, source.DisplayName);
        _left.IsEnabled = _right.IsEnabled = _rotationEnabled;
        StartLoad(source, 960, 100);
    }

    public void Rotate(int degrees)
    {
        if (_source != null && _rotationEnabled)
            RotationRequested?.Invoke(_source.Id, degrees / 90);
    }

    public void SetRotationEnabled(bool enabled)
    {
        _rotationEnabled = enabled;
        _left.IsEnabled = _right.IsEnabled = enabled && _source != null &&
            (_pending != null || _image.Source != null);
    }

    public void CancelPending()
    {
        _detailTimer.Stop();
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    public void Dispose() => Clear();

    private void Clear(string? message = null)
    {
        CancelPending();
        _source = null;
        _pageWidth = _pageHeight = _renderedEdge = 0;
        ResetView();
        _image.Source = null;
        _filename.Text = "";
        ToolTipService.SetToolTip(_filename, null);
        _message.Text = message ?? _emptyText;
        _left.IsEnabled = _right.IsEnabled = false;
    }

    private void StartLoad(Source source, int edge, int delay)
    {
        _pending = new CancellationTokenSource();
        _ = LoadAsync(source, _pending, edge, delay);
    }

    private async Task LoadAsync(Source preview, CancellationTokenSource pending, int edge, int delay)
    {
        try
        {
            await Task.Delay(delay, pending.Token);
            RenderedBitmap bitmap = await Task.Run(() => preview.RenderAsync(pending.Token, edge), pending.Token);
            if (_pending != pending || pending.IsCancellationRequested)
                return;
            if (bitmap.Pixels == null || bitmap.Width <= 0 || bitmap.Height <= 0)
                throw new IOException(UiText.L("预览不可用"));
            var source = new WriteableBitmap(bitmap.Width, bitmap.Height);
            using (var stream = source.PixelBuffer.AsStream())
                stream.Write(bitmap.Pixels);
            source.Invalidate();
            if (_pageWidth == 0)
            {
                _pageWidth = bitmap.Width;
                _pageHeight = bitmap.Height;
            }
            _image.Source = source;
            _renderedEdge = edge;
            _message.Text = "";
            PlaceBitmap();
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (_pending == pending)
            {
                if (_image.Source == null)
                {
                    _message.Text = UiText.L("预览不可用");
                    _left.IsEnabled = _right.IsEnabled = false;
                }
                else
                {
                    // Keep the available image if the optional detailed render failed.
                    _renderedEdge = edge;
                }
                Logger.Warn("[DRAWING-PREVIEW] " + ex.Message);
            }
        }
        finally
        {
            if (_pending == pending)
            {
                _pending = null;
                QueueDetail();
            }
            pending.Dispose();
        }
    }

    internal bool ZoomAt(Point anchor, int wheelDelta)
    {
        if (_image.Source == null || wheelDelta == 0 || _placement.ScaleX <= 0)
            return false;
        double next = Math.Clamp(_zoom * Math.Pow(1.2, wheelDelta / 120.0), 0.1, 16);
        if (next != _zoom)
        {
            double ratio = next / _zoom;
            _panX = ratio * _panX + (1 - ratio) * (anchor.X - _viewport.ActualWidth / 2);
            _panY = ratio * _panY + (1 - ratio) * (anchor.Y - _viewport.ActualHeight / 2);
            _zoom = next;
            PlaceBitmap();
            QueueDetail();
        }
        return true;
    }

    private void ResetView()
    {
        _zoom = 1;
        _panX = _panY = 0;
        _drag = null;
    }

    private int DetailEdge()
    {
        if (_image.Source == null)
            return 960;
        double pixels = Math.Max(_pageWidth, _pageHeight) * _placement.ScaleX * (_viewport.XamlRoot?.RasterizationScale ?? 1);
        return pixels > 2000 ? 3072 : pixels > 1050 ? 1920 : 960;
    }

    private void QueueDetail()
    {
        _detailTimer.Stop();
        if (_source != null && _pending == null && DetailEdge() > _renderedEdge && _image.Source != null)
            _detailTimer.Start();
    }

    private void PlaceBitmap()
    {
        double width = _viewport.ActualWidth, height = _viewport.ActualHeight;
        _clip.Rect = new Rect(0, 0, width, height);
        if (_image.Source == null || width <= 0 || height <= 0)
            return;
        bool sideways = _rotation.Angle == 90 || _rotation.Angle == 270;
        _image.Width = _pageWidth;
        _image.Height = _pageHeight;
        _canvas.Width = sideways ? _pageHeight : _pageWidth;
        _canvas.Height = sideways ? _pageWidth : _pageHeight;
        Canvas.SetLeft(_image, (_canvas.Width - _image.Width) / 2);
        Canvas.SetTop(_image, (_canvas.Height - _image.Height) / 2);
        double scale = Math.Min(width / _canvas.Width, height / _canvas.Height) * _zoom;
        _placement.ScaleX = _placement.ScaleY = scale;
        _placement.TranslateX = (width - _canvas.Width * scale) / 2 + _panX;
        _placement.TranslateY = (height - _canvas.Height * scale) / 2 + _panY;
    }

    private Grid BuildContent(UIElement? assemblyNavigation)
    {
        var content = new Grid { RowSpacing = 4 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = _title, FontSize = UiTypography.Compact,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(_left, 1);
        Grid.SetColumn(_right, 2);
        header.Children.Add(_left);
        header.Children.Add(_right);
        content.Children.Add(header);

        _viewport.Clip = _clip;
        _viewport.Children.Add(new Canvas { Children = { _canvas } });
        _viewport.Children.Add(_message);
        ToolTipService.SetToolTip(_viewport, UiText.L("滚轮缩放，按住左键拖动。"));
        Grid.SetRow(_viewport, 1);
        content.Children.Add(_viewport);
        FrameworkElement footer = assemblyNavigation == null ? _filename
            : new StackPanel { Spacing = 3, Children = { assemblyNavigation, _filename } };
        Grid.SetRow(footer, 2);
        content.Children.Add(footer);
        return content;
    }

    internal static Button PreviewButton(string glyph, string label, string tag)
    {
        var button = new Button { Content = glyph, Width = 28, Height = 28, MinWidth = 28, MinHeight = 28,
            Padding = new Thickness(0), FontSize = UiTypography.Body, Tag = tag };
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }
}
