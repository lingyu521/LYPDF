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
		if (spec.WrapText && _wrappedPreviews.TryGetValue(spec, out var preview))
		{
			double offset = Math.Max(0, TextAnnotationGeometry.FrameHeight(spec) - preview.Height)
				* Math.Clamp(spec.TextVerticalAlignment, 0, 2) / 2;
			_inlineHasLegacyLayout = true;
			return AnnotationPlacement.Rotate(spec.Pts[0].Offset(0, offset), spec.Pts[0], spec.Rotation);
		}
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
		// For wrapped paragraphs a logical line may have many visual baselines.
		// Query RichEdit for the nearest character in the displayed row.
		if (editor.TextWrapping == TextWrapping.Wrap)
		{
			var caret = editor.Document.GetRangeFromPoint(local, Text.PointOptions.ClientCoordinates);
			if (caret == null) return false;
			int index = Math.Clamp(caret.StartPosition, 0, text.Length);
			editor.Document.Selection.SetRange(index, index);
			return true;
		}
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
			// Old GDI+ outlines can contain a different, implicit Chinese face.
			// Rebuild only the on-screen path when the installed font lacks glyphs.
			// The cache key and the annotation's original PDF contours stay intact.
			var visibleContours = contours;
			// Existing justified contours encode the original line distribution.
			// Reflow them only on an explicit edit, never on viewing or zooming.
			if (!text.TextJustified && ReferenceEquals(text.TextOutline, contours) &&
				FormattedTextOutlineProvider.SubstitutedPreview(text) is { Polys.Count: > 0 } preview)
				visibleContours = TextContours(text, preview);
			var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
			double angle = -text.Rotation * Math.PI / 180;
			double cosine = Math.Cos(angle) * scale, sine = Math.Sin(angle) * scale;
			Point Local(PdfPoint p) => new(p.X * cosine - p.Y * sine, p.X * sine + p.Y * cosine);
			foreach (var contour in visibleContours)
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

	// Imported frames have no LYPDF outline until edited. Keep the preview separate
	// from the document so viewing and zooming cannot dirty a signed or clean PDF.
	private sealed record FramePreview(string Text, string Family, double FontSize, double Width,
		double LineScale, int Alignment, double Rotation, double Height, List<List<PdfPoint>> Glyphs);
	private readonly ConditionalWeakTable<AnnotSpec, FramePreview> _wrappedPreviews = new();

	private FrameworkElement? WrappedTextPreview(AnnotSpec spec, double scale, ref PdfPoint origin)
	{
		if (!spec.WrapText || string.IsNullOrEmpty(spec.Text)) return null;
		if (!_wrappedPreviews.TryGetValue(spec, out var preview) || preview.Width != spec.WrapWidth ||
			preview.Family != spec.FontFamily || preview.FontSize != spec.FontSize || preview.Text != spec.Text ||
			preview.Alignment != spec.TextAlignment || preview.LineScale != spec.WrapLineScale || preview.Rotation != spec.Rotation)
		{
			var outline = FormattedTextOutlineProvider.Get(spec);
			if (outline == null || outline.Polys.Count == 0) return null;
			preview = new(spec.Text, spec.FontFamily, spec.FontSize, spec.WrapWidth, spec.WrapLineScale,
				spec.TextAlignment, spec.Rotation, outline.MaxY, TextContours(spec, outline));
			_wrappedPreviews.Remove(spec);
			_wrappedPreviews.Add(spec, preview);
		}
		double offset = Math.Max(0, TextAnnotationGeometry.FrameHeight(spec) - preview.Height)
			* Math.Clamp(spec.TextVerticalAlignment, 0, 2) / 2;
		origin = AnnotationPlacement.Rotate(spec.Pts[0].Offset(0, offset), spec.Pts[0], spec.Rotation);
		return CreateTextOutlineVisual(spec, preview.Glyphs, scale);
	}

	private static List<List<PdfPoint>> TextContours(AnnotSpec spec, TextOutline outline, double baselineOffset = 0) =>
		outline.Polys.Select(poly => poly.Select(p => AnnotationPlacement.Rotate(
			new PdfPoint(p.X / spec.FontSize, (p.Y + baselineOffset) / spec.FontSize), default, spec.Rotation)).ToList()).ToList();

	private static TextBlock CreateFallbackTextVisual(AnnotSpec spec, double dipPerPoint)
	{
		string text = spec.Text ?? "";
		var runs = AnnotationTypeface.Resolve(spec);
		var label = new TextBlock
		{
			Text = text,
			IsTextScaleFactorEnabled = false,
			FontSize = (runs.Count == 1 ? runs[0].FontSize : Math.Clamp(spec.FontSize, 4, 288)) * dipPerPoint,
			FontFamily = new FontFamily(runs.Count == 1 ? runs[0].FontFamily : AnnotationTypeface.Family(spec.FontFamily)),
			Foreground = new SolidColorBrush(ToColor(spec.Color)),
			TextWrapping = spec.WrapText || spec.TextBoxHeight <= 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
			TextAlignment = spec.TextAlignment switch
			{
				1 => Microsoft.UI.Xaml.TextAlignment.Center,
				2 => Microsoft.UI.Xaml.TextAlignment.Right,
				3 => Microsoft.UI.Xaml.TextAlignment.Justify,
				_ => Microsoft.UI.Xaml.TextAlignment.Left
			},
			Width = Math.Max(1.0, TextAnnotationGeometry.ContentWidth(spec) * dipPerPoint)
		};
		if (spec.WrapText)
		{
			label.LineHeight = label.FontSize * spec.WrapLineScale;
			label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
		}
		if (runs.Count > 1)
		{
			label.Text = "";
			foreach (var run in runs)
				label.Inlines.Add(new Run { Text = text.Substring(run.Start, run.Length),
					FontFamily = new FontFamily(run.FontFamily), FontSize = run.FontSize * dipPerPoint });
		}
		return label;
	}
}
