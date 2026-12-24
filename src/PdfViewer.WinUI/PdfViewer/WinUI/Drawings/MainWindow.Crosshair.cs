// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private CrosshairVisual? _primaryCrosshair, _linkedCrosshair;
	private bool _cadCursorShown;

	private bool UseCadCursor(InputCursor? cursor) =>
		!_dragging && !_spacePan && !_textSelecting && !_ocrTextDragging && _bookmarkPick == null &&
		!RegionCommandCursorActive && !_formatPainterActive && _inlineTextEditor == null &&
		_contentTextEditor == null && (_annotTool == null || !TextMarkupTools.Contains(_annotTool)) &&
		(cursor == null || cursor == CurArrow || cursor == CurHand || cursor == CurRangeCross ||
			cursor == CurCross || cursor == CurIBeam && !_contentEditOn);

	private void InitializeCrosshair()
	{
		TglCrosshair.IsChecked = _viewerPreferences.CrosshairVisible;
		TglCrosshair.RightTapped += (_, e) =>
		{
			e.Handled = true;
			RunWindowCommand(() => ShowCrosshairSettingsAsync());
		};
		// Also observe events consumed by the active annotation editor or pan capture.
		DocumentWorkspace.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(TrackCrosshair), true);
		DocumentWorkspace.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TrackCrosshair), true);
		DocumentWorkspace.PointerExited += (_, _) => HideCrosshair();
		DocumentWorkspace.PointerCanceled += (_, _) => HideCrosshair();
		CrosshairLayer.SizeChanged += (_, _) => HideCrosshair();
	}

	private void Crosshair_Click(object sender, RoutedEventArgs e)
	{
		SetCrosshairVisible(TglCrosshair.IsChecked == true);
		SaveCadDrawingPreferences();
	}

	private void SetCrosshairVisible(bool visible)
	{
		_viewerPreferences.CrosshairVisible = visible;
		TglCrosshair.IsChecked = visible;
		if (!visible) HideCrosshair();
		UiCommand.Start(() => ApplyStatusToggleIconAsync(TglCrosshair, "DrawingCrosshair"));
	}

	private void SetCrosshairColor(uint color)
	{
		_viewerPreferences.CrosshairColor = color | 0xff000000;
		_primaryCrosshair?.SetColor(color);
		_linkedCrosshair?.SetColor(color);
	}

	private void TrackCrosshair(object sender, PointerRoutedEventArgs e)
	{
		if (!_viewerPreferences.CrosshairVisible && !PickingLayers) return;
		var point = e.GetCurrentPoint(CrosshairLayer);
		if (point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch) HideCrosshair();
		else PositionCrosshair(point.Position);
	}

	private void HideCrosshair()
	{
		_primaryCrosshair?.Hide();
		_linkedCrosshair?.Hide();
		if (!_cadCursorShown) return;
		_cadCursorShown = false;
		DocumentWorkspace.SetCursor(CurArrow);
		ContentHost.SetCursor(_pendingCursor ?? CurArrow);
	}

	private void PositionCrosshair(Point position)
	{
		if ((!_viewerPreferences.CrosshairVisible && !PickingLayers) || _shutdownRequested || _doc is not { IsDisposed:false } ||
			DialogHost.IsOpen || !UseCadCursor(_pendingCursor))
		{
			HideCrosshair();
			return;
		}
		FrameworkElement first = Scroller;
		FrameworkElement? second = null;
		if (EditingReview is { } review && !review.TryGuideTargets(out first, out second))
		{
			HideCrosshair();
			return;
		}
		var left = Bounds(first);
		var right = second == null ? default : Bounds(second);
		var source = left.Contains(position) ? left : right;
		if (source.Width <= 0 || source.Height <= 0 || !source.Contains(position))
		{
			HideCrosshair();
			return;
		}

		// The sheet transforms already include B's alignment and scale. Both panes
		// render the same review coordinates at the same local screen offset.
		var local = new Point(position.X - source.X, position.Y - source.Y);
		int length = PickingLayers ? 0 : _viewerPreferences.CrosshairLengthPercent;
		int box = PickingLayers ? LayerPickBoxDip : _viewerPreferences.CrosshairBoxSize;
		bool plus = PickingLayers && _multiLayerPick;
		(_primaryCrosshair ??= new(CrosshairLayer, _viewerPreferences.CrosshairColor)).Show(left, local, length, box, plus);
		if (second == null) _linkedCrosshair?.Hide();
		else (_linkedCrosshair ??= new(CrosshairLayer, _viewerPreferences.CrosshairColor)).Show(right, local, length, box, plus);
		if (!_cadCursorShown)
		{
			// The native pointer is transparent only over the drawing surface.
			// Paint the center box together with the arms so all parts share one hotspot.
			DocumentWorkspace.SetCursor(CurCadOverlay);
			ContentHost.SetCursor(CurCadOverlay);
			_cadCursorShown = true;
		}

		Rect Bounds(FrameworkElement host)
		{
			var start = host.TransformToVisual(CrosshairLayer).TransformPoint(default);
			return new Rect(start.X, start.Y, host.ActualWidth, host.ActualHeight);
		}
	}

	private sealed class CrosshairVisual
	{
		private readonly Canvas _clip = new() { IsHitTestVisible = false, UseLayoutRounding = false };
		private readonly TranslateTransform _move = new();
		private readonly ShapePath _halo = new() { StrokeThickness = 2.5, Opacity = .55, UseLayoutRounding = false };
		private readonly ShapePath _ink = new() { StrokeThickness = 1, UseLayoutRounding = false };
		private Rect _bounds;
		private int _length, _boxSize;
		internal bool HasPlus { get; private set; }

		internal CrosshairVisual(Canvas host, uint color)
		{
			SetColor(color);
			var lines = new Canvas { RenderTransform = _move, UseLayoutRounding = false };
			lines.Children.Add(_halo);
			lines.Children.Add(_ink);
			_clip.Children.Add(lines);
			host.Children.Add(_clip);
		}

		internal void SetColor(uint color)
		{
			_ink.Stroke = BrushFromArgb(color | 0xff000000);
			uint brightness = ((color >> 16) & 255) * 299 + ((color >> 8) & 255) * 587 + (color & 255) * 114;
			_halo.Stroke = BrushFromArgb(brightness > 150000 ? 0xff101820 : 0xffffffff);
		}

		internal void Hide() => _clip.Visibility = Visibility.Collapsed;

		internal void Show(Rect bounds, Point position, int lengthPercent, int boxSize, bool plus = false)
		{
			if (bounds.Width < 1 || bounds.Height < 1) { Hide(); return; }
			double w = bounds.Width, h = bounds.Height;
			if (!_bounds.Equals(bounds) || _length != lengthPercent || _boxSize != boxSize || HasPlus != plus)
			{
				_bounds = bounds;
				_length = lengthPercent;
				_boxSize = boxSize;
				HasPlus = plus;
				double half = boxSize / 2d;
				// At 100% reach both edges even when the pointer is off center.
				// Shorter crosses stay centered with a visible arm beyond each box edge.
				double dx = lengthPercent == 100 ? w : Math.Max(half + 4, w * lengthPercent / 200);
				double dy = lengthPercent == 100 ? h : Math.Max(half + 4, h * lengthPercent / 200);
				Canvas.SetLeft(_clip, bounds.X);
				Canvas.SetTop(_clip, bounds.Y);
				_clip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h) };
				// WinUI requires a separate Geometry for each Path.
				_ink.Data = Arms();
				_halo.Data = Arms();

				PathGeometry Arms()
				{
					var shape = new PathGeometry();
					if (lengthPercent > 0)
					{
						AddGuideLine(shape, w - dx, h, w - half, h);
						AddGuideLine(shape, w + half, h, w + dx, h);
						AddGuideLine(shape, w, h - dy, w, h - half);
						AddGuideLine(shape, w, h + half, w, h + dy);
					}
					var box = new PathFigure { StartPoint = new Point(w - half, h - half), IsClosed = true, IsFilled = false };
					box.Segments.Add(new LineSegment { Point = new Point(w + half, h - half) });
					box.Segments.Add(new LineSegment { Point = new Point(w + half, h + half) });
					box.Segments.Add(new LineSegment { Point = new Point(w - half, h + half) });
					shape.Figures.Add(box);
					if (plus)
					{
						// Keep the center and all four edges unobstructed for picking.
						double x = w + half + 5, y = h - half - 5;
						AddGuideLine(shape, x - 3.5, y, x + 3.5, y);
						AddGuideLine(shape, x, y - 3.5, x, y + 3.5);
					}
					return shape;
				}
			}
			_move.X = Math.Min(position.X, w) - w;
			_move.Y = Math.Min(position.Y, h) - h;
			if (_clip.Visibility != Visibility.Visible) _clip.Visibility = Visibility.Visible;
		}
	}

	private static void AddGuideLine(PathGeometry geometry, double x1, double y1, double x2, double y2)
	{
		var figure = new PathFigure { StartPoint = new Point(x1, y1), IsClosed = false, IsFilled = false };
		figure.Segments.Add(new LineSegment { Point = new Point(x2, y2) });
		geometry.Figures.Add(figure);
	}
}
