using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;
using Windows.Foundation;
using Text = Microsoft.UI.Text;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record TextGlyphVisual(double Scale, double Rotation, Canvas Host, Microsoft.UI.Xaml.Shapes.Path Shape);

	// Moving or resizing a frame leaves its outline data intact. Reuse the drawing
	// until the annotation releases those contours or its rendering scale changes.
	private readonly ConditionalWeakTable<List<List<PdfPoint>>, TextGlyphVisual> _textGlyphVisuals = new();

	private double? _inlineFirstBaselineDip;
	private bool _inlineHasLegacyLayout;
	private TranslateTransform? _inlineBaselineOffset;
	private Point? _inlinePendingCaretPoint;
	private List<PdfPoint>? _inlineTextFramePoints;
	private uint? _inlineFocusPointer;

	// The desktop EDIT applies its own font and insets and keeps the original PDF origin.
	private double _inlineBaselineShiftDip => _inlineBaselineOffset?.Y ?? 0;

	private void QueueInlineTextFocus(RichEditBox editor, FocusState state)
	{
		var priority = _annotationUsesIndependentInput && WeTypeInputProfile.IsActive()
			? Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal
			: Microsoft.UI.Dispatching.DispatcherQueuePriority.Low;
		DispatcherQueue.TryEnqueue(priority, () =>
		{
			if (!ReferenceEquals(editor, _inlineTextEditor) || !editor.IsLoaded ||
				_staAnnotationInput != null || _nativeAnnotationInput != null)
				return;
			editor.UpdateLayout();
			AlignInlineFirstBaseline(editor, EventArgs.Empty);
			if (!TryFocusIndependentAnnotationInput(editor))
				editor.Focus(state);
		});
	}

	// Older text boxes can have only the frame size. Their TextBlock aligns its
	// lines across the whole frame. Anchor the new editor to the actual first line.
	private PdfPoint GetExistingTextEditOrigin(AnnotSpec spec)
	{
		var origin = TextAnnotationGeometry.GlyphOrigin(spec);
		if (spec.TextContentWidth.HasValue && spec.TextContentHeight.HasValue && spec.TextOutline is { Count: > 0 })
			return origin;
		var label = AnnotLayer.Children.OfType<TextBlock>().FirstOrDefault(child =>
			child.Name == "TextAnnotationGlyphs" && Equals(child.Tag, "hl-band:" + spec.Id));
		if (label == null || string.IsNullOrWhiteSpace(spec.Text)) return origin;
		label.UpdateLayout();
		if (label.ActualWidth <= 0 || label.BaselineOffset <= 0) return origin;
		var lines = new List<FormattedTextOutlineProvider.LinePlacement>();
		FormattedTextOutlineProvider.Get(spec, lines);
		if (lines.Count == 0) return origin;
		var firstCharacter = label.ContentStart.GetCharacterRect(LogicalDirection.Forward);
		const double ptPerDip = 72.0 / 96.0;
		_inlineHasLegacyLayout = true;
		return AnnotationPlacement.Rotate(new PdfPoint(origin.X + firstCharacter.X * ptPerDip - lines[0].Left,
			origin.Y + label.BaselineOffset * ptPerDip - lines[0].Baseline), origin, spec.Rotation);
	}

	// Move the whole control so RichEdit's internal hit testing uses the same transform as its displayed text.
	private void AlignInlineFirstBaseline(object? sender, object args)
	{
		if (_inlineTextEditor is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } editor)
			return;
		if (_inlineFirstBaselineDip is double target && _inlineBaselineOffset is { } shift)
		{
			var first = editor.Document.GetRange(0, 0);
			first.GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left, Microsoft.UI.Text.VerticalCharacterAlignment.Baseline,
				Microsoft.UI.Text.PointOptions.ClientCoordinates | Microsoft.UI.Text.PointOptions.AllowOffClient | Microsoft.UI.Text.PointOptions.Start, out var actual);
			if (actual.Y > 0 && double.IsFinite(actual.Y))
			{
				_inlineFirstBaselineDip = null;
				shift.Y = target - actual.Y;
			}
		}
		if (_inlinePendingCaretPoint is { } point)
		{
			_inlinePendingCaretPoint = null;
			if (!TryPlaceInlineTextCaret(editor, point) && ReferenceEquals(editor, _inlineTextEditor))
				_inlinePendingCaretPoint ??= point;
		}
	}

	private bool InlineTextFrameContains(Point contentPoint)
	{
		if (_inlineTextEditor == null || _inlineTextFramePoints is not { } frame)
			return false;
		var (x, y) = ToPagePt(contentPoint);
		return PointInPolygon(x, y, frame);
	}

	private bool TryPlaceInlineTextCaret(RichEditBox editor, Point contentPoint)
	{
		if (!ReferenceEquals(editor, _inlineTextEditor) || !editor.IsLoaded ||
			editor.ActualWidth <= 0 || editor.ActualHeight <= 0)
			return false;

		Point local = ContentHost.TransformToVisual(editor).TransformPoint(contentPoint);
		if (!double.IsFinite(local.X) || !double.IsFinite(local.Y))
			return false;
		string text = GetInlineText();
		var range = editor.Document.GetRange(0, 0);
		const Text.PointOptions localPoint = Text.PointOptions.ClientCoordinates | Text.PointOptions.AllowOffClient | Text.PointOptions.Start;
		int start = 0, end = 0;
		double closestLine = double.PositiveInfinity;
		for (int lineStart = 0; lineStart <= text.Length;)
		{
			int lineEnd = text.IndexOf('\n', lineStart);
			if (lineEnd < 0)
				lineEnd = text.Length;
			range.SetRange(lineStart, lineStart);
			range.GetPoint(Text.HorizontalCharacterAlignment.Left, Text.VerticalCharacterAlignment.Top, localPoint, out var top);
			range.GetPoint(Text.HorizontalCharacterAlignment.Left, Text.VerticalCharacterAlignment.Bottom, localPoint, out var bottom);
			double distance = Math.Abs(local.Y - (top.Y + bottom.Y) / 2);
			if (distance < closestLine)
			{
				closestLine = distance;
				start = lineStart;
				end = lineEnd;
			}
			lineStart = lineEnd + 1;
		}

		int offset = start;
		double closestCaret = double.PositiveInfinity;
		for (int i = start; ;)
		{
			range.SetRange(i, i);
			range.GetPoint(Text.HorizontalCharacterAlignment.Left, Text.VerticalCharacterAlignment.Baseline, localPoint, out var caret);
			double distance = Math.Abs(local.X - caret.X);
			if (distance < closestCaret)
			{
				closestCaret = distance;
				offset = i;
			}
			if (i == end)
				break;
			i += StringInfo.GetNextTextElementLength(text.AsSpan(i, end - i));
		}
		editor.Document.Selection.SetRange(offset, offset);
		return true;
	}

	private Canvas CreateTextOutlineVisual(AnnotSpec text, List<List<PdfPoint>> contours, double dipPerPoint)
	{
		double scale = text.FontSize * dipPerPoint;
		if (!_textGlyphVisuals.TryGetValue(contours, out var cached) || cached.Host.Parent != null ||
			cached.Scale != scale || cached.Rotation != text.Rotation)
		{
			var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
			double angle = -text.Rotation * Math.PI / 180;
			double cosine = Math.Cos(angle) * scale, sine = Math.Sin(angle) * scale;
			Point Local(PdfPoint p) => new(p.X * cosine - p.Y * sine, p.X * sine + p.Y * cosine);
			foreach (var contour in contours)
			{
				if (contour.Count < 3) continue;
				var figure = new PathFigure { StartPoint = Local(contour[0]), IsClosed = true, IsFilled = true };
				var edges = new PolyLineSegment();
				for (int i = 1; i < contour.Count; i++)
					edges.Points.Add(Local(contour[i]));
				figure.Segments.Add(edges);
				geometry.Figures.Add(figure);
			}
			// A WinUI Geometry belongs to its Path. Reparent the detached host
			// instead of assigning the same Geometry to a second Path.
			var shape = new Microsoft.UI.Xaml.Shapes.Path { Data = geometry };
			var host = new Canvas();
			host.Children.Add(shape);
			cached = new TextGlyphVisual(scale, text.Rotation, host, shape);
			_textGlyphVisuals.Remove(contours);
			_textGlyphVisuals.Add(contours, cached);
		}
		cached.Shape.Fill = new SolidColorBrush(ToColor(text.Color));
		cached.Host.Width = TextAnnotationGeometry.ContentWidth(text) * dipPerPoint;
		cached.Host.Height = TextAnnotationGeometry.ContentHeight(text) * dipPerPoint;
		AutomationProperties.SetName(cached.Host, text.Text ?? "");
		return cached.Host;
	}

	private static TextBlock CreateFallbackTextVisual(AnnotSpec spec, double dipPerPoint)
	{
		string text = spec.Text ?? "";
		var label = new TextBlock
		{
			Text = text,
			FontSize = Math.Max(6.0, spec.FontSize * dipPerPoint),
			FontFamily = new FontFamily(spec.FontFamily),
			Foreground = new SolidColorBrush(ToColor(spec.Color)),
			TextWrapping = spec.TextBoxHeight > 0 ? Microsoft.UI.Xaml.TextWrapping.NoWrap : Microsoft.UI.Xaml.TextWrapping.Wrap,
			TextAlignment = spec.TextAlignment switch
			{
				1 => Microsoft.UI.Xaml.TextAlignment.Center,
				2 => Microsoft.UI.Xaml.TextAlignment.Right,
				_ => Microsoft.UI.Xaml.TextAlignment.Left
			},
			Width = Math.Max(1.0, TextAnnotationGeometry.ContentWidth(spec) * dipPerPoint)
		};
		if (spec.TextRuns is not { Count: > 0 } runs)
			return label;
		label.Text = "";
		int position = 0;
		foreach (var format in runs.OrderBy(run => run.Start))
		{
			int start = Math.Clamp(format.Start, position, text.Length);
			int end = Math.Clamp(format.Start + format.Length, start, text.Length);
			if (start > position)
				label.Inlines.Add(new Run { Text = text[position..start] });
			label.Inlines.Add(new Run { Text = text[start..end], FontFamily = new FontFamily(format.FontFamily), FontSize = format.FontSize * dipPerPoint });
			position = end;
		}
		if (position < text.Length)
			label.Inlines.Add(new Run { Text = text[position..] });
		return label;
	}
}
