// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Line? _annotationCaret;
	private DispatcherTimer? _annotationBlink;

	[DllImport("user32.dll")]
	private static extern uint GetCaretBlinkTime();

	// The page, unlike a themed TextBox, can be white even in dark mode. Draw
	// at RichEdit's insertion position with a constant screen width at every zoom.
	private void AttachAnnotationCaret(RichEditBox editor)
	{
		_annotationCaret = new Line { IsHitTestVisible = false, Visibility = Visibility.Collapsed,
			Stroke = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue) };
		InlineTextLayer.Children.Add(_annotationCaret);
		uint interval = GetCaretBlinkTime();
		if (interval is > 0 and < uint.MaxValue)
		{
			_annotationBlink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(interval) };
			_annotationBlink.Tick += BlinkAnnotationCaret;
		}
		editor.GotFocus += AnnotationCaretChanged;
		editor.LostFocus += AnnotationCaretChanged;
		editor.SelectionChanged += AnnotationCaretChanged;
		editor.TextChanged += AnnotationCaretChanged;
		editor.LayoutUpdated += PositionAnnotationCaret;
		editor.TextCompositionStarted += (_, _) =>
		{
			if (_inlineTextEditor == editor) HideAnnotationCaret(editor);
		};
		editor.TextCompositionEnded += (_, _) => DispatcherQueue.TryEnqueue(
			Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
			{
				if (_inlineTextEditor == editor) PositionAnnotationCaret(editor, EventArgs.Empty);
			});
	}

	private void DetachAnnotationCaret()
	{
		if (_inlineTextEditor is { } editor)
		{
			editor.GotFocus -= AnnotationCaretChanged;
			editor.LostFocus -= AnnotationCaretChanged;
			editor.SelectionChanged -= AnnotationCaretChanged;
			editor.TextChanged -= AnnotationCaretChanged;
			editor.LayoutUpdated -= PositionAnnotationCaret;
		}
		if (_annotationBlink is { } timer)
		{
			timer.Stop();
			timer.Tick -= BlinkAnnotationCaret;
			_annotationBlink = null;
		}
		if (_annotationCaret != null) InlineTextLayer.Children.Remove(_annotationCaret);
		_annotationCaret = null;
	}

	private void BlinkAnnotationCaret(object? sender, object e)
	{
		if (_annotationCaret is { } line) line.Opacity = line.Opacity == 0 ? 1 : 0;
	}

	private void HideAnnotationCaret(RichEditBox editor)
	{
		_annotationBlink?.Stop();
		if (_annotationCaret != null) _annotationCaret.Visibility = Visibility.Collapsed;
		if (editor.Document.CaretType != CaretType.Normal) editor.Document.CaretType = CaretType.Normal;
	}

	private void AnnotationCaretChanged(object sender, RoutedEventArgs e)
	{
		_annotationBlink?.Stop();
		PositionAnnotationCaret(sender, e);
	}

	private void PositionAnnotationCaret(object? sender, object e)
	{
		if (_annotationCaret is not { } line || _inlineTextEditor is not { IsLoaded: true } editor) return;
		var selection = editor.Document.Selection;
		if (editor.FocusState == FocusState.Unfocused || _staAnnotationInput != null || _nativeAnnotationInput != null ||
			_inlineTextIme?.IsActive == true || selection.StartPosition != selection.EndPosition ||
			editor.ActualHeight <= 0 || editor.ActualWidth <= 0)
		{
			HideAnnotationCaret(editor);
			return;
		}
		const PointOptions options = PointOptions.ClientCoordinates | PointOptions.AllowOffClient | PointOptions.Start;
		selection.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, options, out var top);
		selection.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Bottom, options, out var bottom);
		if (!double.IsFinite(top.X) || !double.IsFinite(top.Y) || !double.IsFinite(bottom.Y) ||
			bottom.Y <= top.Y || bottom.Y <= 0 || top.Y >= editor.ActualHeight)
		{
			HideAnnotationCaret(editor);
			return;
		}
		var transform = editor.TransformToVisual(InlineTextLayer);
		var a = transform.TransformPoint(new(top.X, Math.Max(0, top.Y)));
		var b = transform.TransformPoint(new(top.X, Math.Min(editor.ActualHeight, bottom.Y)));
		double width = 2 * (96.0 / 72) / DrawingPixelsPerPoint;
		if (editor.Document.CaretType != CaretType.Null) editor.Document.CaretType = CaretType.Null;
		if (line.Visibility == Visibility.Visible && line.X1 == a.X && line.Y1 == a.Y && line.X2 == b.X &&
			line.Y2 == b.Y && line.StrokeThickness == width && _annotationBlink?.IsEnabled != false) return;
		line.X1 = a.X;
		line.Y1 = a.Y;
		line.X2 = b.X;
		line.Y2 = b.Y;
		line.StrokeThickness = width;
		line.Visibility = Visibility.Visible;
		line.Opacity = 1;
		_annotationBlink?.Start();
	}
}
