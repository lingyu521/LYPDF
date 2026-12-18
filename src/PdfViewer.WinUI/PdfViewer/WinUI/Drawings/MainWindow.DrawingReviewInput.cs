// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class DrawingReview
	{
		private readonly ImageBrush _lensBrush = new() { Stretch = Stretch.Fill };
		internal readonly Ellipse _lens = new() { IsHitTestVisible = false, StrokeThickness = 2, Visibility = Visibility.Collapsed };
		private Point _pointer, _last;
		private bool _inside, _held, _shiftB;
		private uint? _drag;

		private void ConnectInput(Side side)
		{
			var host = side.Host;
			if (!side.Second)
			{
				_lens.Fill = _lensBrush;
			}
			host.SizeChanged += (_, _) =>
			{
				host.Clip = new RectangleGeometry { Rect = new Rect(0,0,host.ActualWidth,host.ActualHeight) };
				if (!side.Second) Request();
			};
			host.PointerEntered += (_, e) =>
			{
				if (_drag==null) TargetPane(side);
				_inside = !side.Second;
				_pointer = e.GetCurrentPoint(host).Position;
				if (Aligning && _drag==null) PreviewAlignment(side,_pointer);
				MoveLens();
			};
			host.PointerExited += (_, _) => { _inside = false; HideLens(); HideSnapWindow(); };
			host.PointerPressed += (_, e) =>
			{
				var p = e.GetCurrentPoint(host);
				if (Problem() != null || (!p.Properties.IsLeftButtonPressed && !p.Properties.IsMiddleButtonPressed)) return;
				TargetPane(side);
				host.Focus(FocusState.Pointer);
				e.Handled = true;
				if (_align.IsChecked == true && p.Properties.IsLeftButtonPressed)
				{
					AlignAt(side, p.Position);
					return;
				}
				if (p.Properties.IsLeftButtonPressed && ((e.KeyModifiers & VirtualKeyModifiers.Shift)==0 || _owner._annotTool!=null))
				{
					if (Activate(side))
					{
						e.Handled=false;
						_owner.Scroller_PointerPressed(_owner.Scroller,e);
						e.Handled=true;
					}
					return;
				}
				if (!host.CapturePointer(e.Pointer)) return;
				_drag = e.Pointer.PointerId;
				_last = p.Position;
				HideSnapWindow();
				_shiftB = !Aligning && (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0;
			};
			host.PointerMoved += (_, e) =>
			{
				var p = e.GetCurrentPoint(host);
				_pointer = p.Position;
				if (_drag == e.Pointer.PointerId)
				{
					Pan(_pointer.X - _last.X,_pointer.Y - _last.Y,_shiftB,side);
					_last = _pointer;
					e.Handled = true;
				}
				if (Aligning && _drag == null) PreviewAlignment(side,_pointer);
				MoveLens();
			};
			host.PointerReleased += (_, e) => { if (_drag == e.Pointer.PointerId) EndDrag(); };
			host.PointerCanceled += (_, _) => EndDrag();
			host.PointerCaptureLost += (_, _) => _drag = null;
			host.PointerWheelChanged += (_, e) =>
			{
				var p = e.GetCurrentPoint(host);
				_pointer = p.Position;
				Zoom(Math.Pow(1.2, Math.Clamp(p.Properties.MouseWheelDelta / 120d,-6,6)),
					_pointer.X - A.Host.ActualWidth/2,_pointer.Y - A.Host.ActualHeight/2,side);
				e.Handled = true;
			};
			host.DoubleTapped += (_, e) => { if (_align.IsChecked != true) Fit(); e.Handled = true; };
		}

		private void EndDrag()
		{
			if (_drag == null) return;
			_drag = null;
			A.Host.ReleasePointerCaptures();
			B.Host.ReleasePointerCaptures();
		}

		internal void Pan(double x, double y, bool adjust, Side? pane=null)
		{
			if (_picks is { } picks)
			{
				if (picks.Confirmation!=null) return;
				if (pane!=null) TargetPane(pane);
				var sheet = picks.For(picks.Target);
				sheet.View = sheet.View.Move(x,y);
			}
			else _view = _view.Move(x,y,adjust);
			Request();
		}

		internal void Zoom(double factor, double x, double y, Side? pane=null)
		{
			if (_picks is { } picks)
			{
				if (picks.Confirmation!=null) return;
				if (pane!=null) TargetPane(pane);
				var sheet = picks.For(picks.Target);
				sheet.View = sheet.View.ZoomAt(factor,x,y);
			}
			else _view = _view.ZoomAt(factor,x,y);
			Request();
		}

		private void ResetAlignment()
		{
			EndAlignment();
			_angle = 0;
			_view = _view with { OffsetX = 0, OffsetY = 0 };
			SetSheetScale(1);
			LayoutMode();
			Fit();
		}

		private void KeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (Aligning && !Dialogs.DialogHost.IsOpen && e.OriginalSource is not TextBox)
			{
				if (e.Key == VirtualKey.Escape) { CancelAlignment(); e.Handled = true; }
				else if (e.Key == VirtualKey.Back) { UndoAlignmentPoint(); e.Handled = true; }
				else if (e.Key == VirtualKey.Enter && e.OriginalSource is not Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
				{ FinishAlignment(); e.Handled = true; }
				return;
			}
			if (e.Key != VirtualKey.V || !Lens || (e.OriginalSource is TextBox || _owner._inlineTextEditor!=null || Dialogs.DialogHost.IsOpen || !Editing) || e.KeyStatus.IsMenuKeyDown ||
				(Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0)
				return;
			Hold(true);
			e.Handled = true;
		}

		private void KeyUp(object sender, KeyRoutedEventArgs e)
		{
			if (e.Key == VirtualKey.V && _held) { Hold(false); e.Handled = true; }
		}

		internal void Hold(bool held)
		{
			_held = held;
			MoveLens();
		}

		private void HideLens() => _lens.Visibility = Visibility.Collapsed;

		private void MoveLens()
		{
			if (!Lens || !_held || !_inside || Last is not { Split: false, Overlay: false } frame || _lensBrush.ImageSource == null)
			{
				HideLens();
				return;
			}
			double w = A.Host.ActualWidth, h = A.Host.ActualHeight;
			double size = Math.Clamp(Math.Min(w,h)*.45, 104, 330);
			var (left,top,ratio) = _view.Project(frame.View,w,h,frame.Width,frame.Height,!frame.Reverse);
			double x = _pointer.X - size/2, y = _pointer.Y - size/2;
			_lens.Width = _lens.Height = size;
			Canvas.SetLeft(_lens,x);
			Canvas.SetTop(_lens,y);
			// WinUI stretches the brush over the full ellipse, including the stroke.
			_lensBrush.Transform = new MatrixTransform { Matrix = new Matrix(frame.Width * ratio/size,
				0,0,frame.Height * ratio/size,left-x,top-y) };
			_lens.Visibility = Visibility.Visible;
		}

		private void Message(string message)
		{
			_status.Text = message;
			ToolTipService.SetToolTip(_status,message);
		}

		private void ShowHint()
		{
			string? problem = Problem();
			if (problem != null) { Message(problem); return; }
			if (Aligning) { AlignmentHint(); return; }
			if (!VisibleInk(Active))
			{
				Message(DraftText("图纸已隐藏。点「编辑 A」或「编辑 B」恢复显示并编辑。",
					"Both sheets are hidden. Choose Edit A or Edit B to show and edit a sheet."));
				return;
			}
			string hint = Mode switch
			{
				ReviewMode.Lens => DraftText("按住 V 查看另一张图，松开恢复", "Hold V to peek, release to return"),
				ReviewMode.Split => DraftText("单击任一侧编辑，中键平移、滚轮缩放", "Click either pane to edit, middle-drag to pan, scroll to zoom"),
				_ => DraftText("在图纸设置中分别调整颜色、显隐和不透明度", "Use Sheets to change tints, visibility and opacity")
			};
			Message(DraftText("正在编辑 ", "Editing ") + Active.Id + "   ·   " + hint + DraftText("   ·   Shift + 拖动微调 B", "   ·   Shift-drag adjusts B"));
		}
	}
}
