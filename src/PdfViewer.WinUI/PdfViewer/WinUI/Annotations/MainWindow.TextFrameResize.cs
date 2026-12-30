using System;
using System.Linq;
using System.Collections.Generic;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record TextFrameSize(PdfPoint Origin, PdfPoint Opposite, double? Width, double Height,
		double MinWidth, double MinHeight, bool MinHeightFollowsFont, double? ContentWidth, double? ContentHeight, List<List<PdfPoint>>? Outline)
	{
		internal static TextFrameSize Capture(AnnotSpec text) =>
			new(text.Pts[0], text.Pts[1], text.TextBoxWidth, text.TextBoxHeight,
				text.TextBoxMinWidth, text.TextBoxMinHeight, text.TextBoxMinHeightFollowsFont, text.TextContentWidth, text.TextContentHeight, text.TextOutline);

		internal void Apply(AnnotSpec text)
		{
			text.Pts[0] = Origin;
			text.Pts[1] = Opposite;
			text.TextBoxWidth = Width;
			text.TextBoxHeight = Height;
			text.TextBoxMinWidth = MinWidth;
			text.TextBoxMinHeight = MinHeight;
			text.TextBoxMinHeightFollowsFont = MinHeightFollowsFont;
			text.TextContentWidth = ContentWidth;
			text.TextContentHeight = ContentHeight;
			text.TextOutline = Outline;
		}
	}

	private sealed record TextFrameDrag(TabSession Session, int Page, AnnotSpec Target, TextFrameSize Before,
		double Width, double Height, double NaturalWidth, double NaturalHeight, TextFrameRotation? Rotation = null);
	private TextFrameDrag? _textFrameDrag;
	private static readonly InputCursor TextFrameHorizontalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
	private static readonly InputCursor TextFrameVerticalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);

	private bool TextFramePointerAvailable =>
		CursorModeNow == CursorMode.Select && _selSpec is { Type: "text", Locked: false } selected &&
		selected.Pts.Count >= 2 && _doc is { HasSignatures: false } && !HasMultipleAnnotationSelection &&
		_inlineTextEditor == null && !_contentEditOn && !_dragging && !_spacePan && !_formatPainterActive &&
		!RegionCommandCursorActive && _imageLeaderSource == null && _bookmarkPick == null && _annotTool == null &&
		!_annotDragging && !_textSelecting && !_ocrTextDragging && !_marqueeActive && !_pageEditInFlight &&
		(_textFrameDrag != null || !AnnotationMultiSelectionDown());

	private int TextFrameHandleAt(Windows.Foundation.Point point) =>
		TextFramePointerAvailable && _geomDrag == GeomDrag.None && InContentBox(point) ? HitTestHandle(point) : -1;

	private InputCursor? TextFrameCursor(Windows.Foundation.Point point)
	{
		if (!TextFramePointerAvailable)
			return null;
		int handle = _textFrameDrag != null ? _geomHandle :
			_geomDrag == GeomDrag.None && InContentBox(point) ? HitTestHandle(point) : -1;
		if (handle < 0)
			return null;
		if (handle == TextRotationHandle)
			return CurHand;
		// Rotate a unit direction rather than the frame diagonal: even very wide or
		// narrow rectangles retain diagonal corner grips. Include the viewer transform.
		var target = _selSpec!;
		var origin = target.Pts[0];
		int x = handle is 0 or 6 or 7 ? -1 : handle is 2 or 3 or 4 ? 1 : 0;
		int y = handle is 0 or 1 or 2 ? -1 : handle is 4 or 5 or 6 ? 1 : 0;
		var tip = AnnotationPlacement.Rotate(origin.Offset(x * 12, y * 12), origin, target.Rotation);
		var screen = SelectionLayer.TransformToVisual(RootGrid);
		const double dipPerPoint = 96.0 / 72.0;
		var a = screen.TransformPoint(new Windows.Foundation.Point(origin.X * dipPerPoint, origin.Y * dipPerPoint));
		var b = screen.TransformPoint(new Windows.Foundation.Point(tip.X * dipPerPoint, tip.Y * dipPerPoint));
		double angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
		if (!double.IsFinite(angle))
			return null;
		int orientation = ((int)Math.Round(angle * 4 / Math.PI) + 4) % 4;
		return orientation switch
		{
			0 => TextFrameHorizontalCursor,
			1 => ContentResizeDown,
			2 => TextFrameVerticalCursor,
			_ => ContentResizeUp
		};
	}

	private static double TextFrameSideLength(PdfPoint a, PdfPoint b) =>
		Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

	private TextFrameDrag BeginTextFrameResize(AnnotSpec text)
	{
		if (_geomHandle == TextRotationHandle)
			return new(_s, _page, text, TextFrameSize.Capture(text), 0, 0, 0, 0, new TextFrameRotation(text));
		var frame = TextAnnotationGeometry.Frame(text);
		var natural = text.TextContentWidth.HasValue && text.TextContentHeight.HasValue
			? null : FormattedTextOutlineProvider.Get(text);
		return new(_s, _page, text, TextFrameSize.Capture(text), TextFrameSideLength(frame[0], frame[1]),
			TextFrameSideLength(frame[0], frame[3]), natural?.MaxX ?? TextAnnotationGeometry.ContentWidth(text),
			natural?.MaxY ?? TextAnnotationGeometry.ContentHeight(text));
	}

	private bool TextFrameDragCurrent(TextFrameDrag drag) =>
		_book.Active == drag.Session && _page == drag.Page && ReferenceEquals(_selSpec, drag.Target) &&
		!drag.Target.Locked && AnnotsHere.Contains(drag.Target);

	private static void ResizeTextFrame(TextFrameDrag drag, int handle, double dx, double dy)
	{
		var text = drag.Target;
		var before = drag.Before;
		var local = AnnotationPlacement.Rotate(new PdfPoint(dx, dy), default, -text.Rotation);
		bool left = handle is 0 or 6 or 7, right = handle is 2 or 3 or 4;
		bool top = handle is 0 or 1 or 2, bottom = handle is 4 or 5 or 6;
		double minimum = text.WrapText ? Math.Min(drag.Width, text.FontSize + 2 * FormattedTextOutlineProvider.TextInset) : drag.NaturalWidth;
		double width = left || right ? Math.Max(minimum, drag.Width + (left ? -local.X : local.X)) : drag.Width;
		double height = top || bottom ? Math.Max(drag.NaturalHeight, drag.Height + (top ? -local.Y : local.Y)) : drag.Height;
		const double tolerance = 0.001;
		bool widthChanged = Math.Abs(width - drag.Width) > tolerance;
		bool heightChanged = Math.Abs(height - drag.Height) > tolerance;
		if (!widthChanged && !heightChanged)
		{
			before.Apply(text);
			return;
		}
		var outline = before.Outline;
		var naturalWidth = drag.NaturalWidth;
		var naturalHeight = drag.NaturalHeight;
		if (text.WrapText && widthChanged)
		{
			text.TextBoxMinWidth = width;
			// A narrower drag must measure against this frame, not the previous pointer sample.
			if (text.TextJustified) text.TextBoxWidth = width;
			var shape = FormattedTextOutlineProvider.Get(text);
			if (shape == null)
			{
				before.Apply(text);
				return;
			}
			naturalWidth = shape.MaxX;
			naturalHeight = shape.MaxY;
			height = Math.Max(height, naturalHeight);
			outline = TextContours(text, shape);
		}
		var origin = AnnotationPlacement.Rotate(before.Origin.Offset(left ? drag.Width - width : 0,
			top ? drag.Height - height : 0), before.Origin, text.Rotation);
		var opposite = AnnotationPlacement.Rotate(origin.Offset(width, height), origin, text.Rotation);
		var resized = new TextFrameSize(origin, opposite, width, height,
			widthChanged ? (text.WrapText || width > minimum + tolerance ? width : 0) : before.MinWidth,
			heightChanged ? (height > drag.NaturalHeight + tolerance ? height : 0) : before.MinHeight,
			!heightChanged && before.MinHeightFollowsFont, naturalWidth, naturalHeight, outline);
		resized.Apply(text);
	}

	private bool FinishTextFrameResize(bool cancel)
	{
		if (_textFrameDrag is not { } drag)
			return false;
		_textFrameDrag = null;
		if (drag.Rotation is { } rotation)
		{
			if (cancel || !TextFrameDragCurrent(drag))
				rotation.Restore(drag.Target);
			else
				RecordTextRotation(drag.Session, drag.Page, drag.Target, rotation);
		}
		else if (cancel || !TextFrameDragCurrent(drag))
		{
			drag.Before.Apply(drag.Target);
		}
		else
		{
			var after = TextFrameSize.Capture(drag.Target);
			if (after != drag.Before)
			{
				string id = drag.Target.Id;
				var session = drag.Session;
				int page = drag.Page;
				var before = drag.Before;
				void Restore(TextFrameSize state)
				{
					if (!session.AnnotsByPage.TryGetValue(page, out var annots) ||
						annots.FirstOrDefault(a => a.Id == id) is not { } target || target.Pts.Count < 2)
						return;
					state.Apply(target);
					if (_book.Active == session && _page == page)
					{
						RebuildAnnotLayer();
						RefreshPropPanel();
					}
				}
				session.Undo.Push(new LambdaCommand(UiText.L("修改文本布局"), _ => Restore(after), _ => Restore(before)));
			}
		}
		if (_book.Active == drag.Session && _page == drag.Page)
		{
			RebuildAnnotLayer();
			RefreshPropPanel();
			if (cancel)
				UpdatePageCursor();
		}
		return true;
	}

	private const int TextRotationHandle = 8;

	private bool CanRotateTextFrame(AnnotSpec text) =>
		text is { Type: "text", HasCallout: false, Locked: false, Pts.Count: >= 2 } &&
		!HasMultipleAnnotationSelection && _inlineTextEditor == null && !_pageEditInFlight &&
		_doc is { HasSignatures: false } && AnnotsHere.Contains(text);

	private PdfPoint TextRotationGrip(AnnotSpec text)
	{
		var origin = text.Pts[0];
		var top = origin.Offset(TextAnnotationGeometry.FrameWidth(text) / 2, -18 / Math.Max(_zoom, 1e-6));
		return AnnotationPlacement.Rotate(top, origin, text.Rotation);
	}

	private void DrawTextRotationGrip(AnnotSpec text, PdfPoint top, double scale, Brush stroke, Brush fill)
	{
		const double dip = 96.0 / 72;
		var grip = TextRotationGrip(text);
		AppendAnnotationElement(new Line
		{
			X1 = top.X * dip, Y1 = top.Y * dip, X2 = grip.X * dip, Y2 = grip.Y * dip,
			Stroke = stroke, StrokeThickness = scale, IsHitTestVisible = false, Tag = "hl-band:seladorn"
		});
		double r = 5 * scale;
		var knob = new Ellipse
		{
			Width = 2 * r, Height = 2 * r, Stroke = stroke, StrokeThickness = 2 * scale,
			Fill = fill, IsHitTestVisible = false, Tag = "hl-band:seladorn"
		};
		Canvas.SetLeft(knob, grip.X * dip - r);
		Canvas.SetTop(knob, grip.Y * dip - r);
		AppendAnnotationElement(knob);
	}

	private void PropTextRotation_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
	{
		if (_propUpdating || _geomDrag != GeomDrag.None || _selSpec is not { } text || !CanRotateTextFrame(text))
			return;
		var before = new TextFrameRotation(text);
		before.RotateTo(text, e.NewValue);
		RecordTextRotation(_s, _page, text, before);
		RebuildAnnotLayer();
		RefreshPropPanel();
	}

	private void RecordTextRotation(TabSession session, int page, AnnotSpec text, TextFrameRotation before)
	{
		if (before.Angle == text.Rotation)
			return;
		string id = text.Id;
		var after = new TextFrameRotation(text);
		void Restore(TextFrameRotation state)
		{
			if (!session.AnnotsByPage.TryGetValue(page, out var annots) ||
				annots.FirstOrDefault(a => a.Id == id) is not { Type: "text", Pts.Count: >= 2 } target)
				return;
			state.Restore(target);
			if (_book.Active == session && _page == page)
			{
				RebuildAnnotLayer();
				RefreshPropPanel();
			}
		}
		session.Undo.Push(new LambdaCommand(UiText.L("旋转文本框"), _ => Restore(after), _ => Restore(before)));
	}
}
