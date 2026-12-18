// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using Windows.Foundation;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class DrawingReview
	{
		internal bool TryGuideTargets(out FrameworkElement first, out FrameworkElement? second)
		{
			first = A.Host;
			second = Split ? B.Host : null;
			return !Aligning && !_closed && !Opening && A.Current != null && B.Current != null &&
				!A.Changing && !B.Changing && (VisibleInk(A) || VisibleInk(B)) && Last != null;
		}

		// Reuse F7, its paper spacing and the editing page's grid origin. The
		// inactive pane must share that lattice even when its sheet is offset.
		internal void RefreshGrids()
		{
			double w = A.Host.ActualWidth, h = A.Host.ActualHeight;
			if (!_owner._gridVisible || _owner._shutdownRequested || !Mounted || _closed || Opening ||
				Problem() != null || w < 2 || h < 2 || (!VisibleInk(A) && !VisibleInk(B)))
			{
				A.GuideGrid.Hide();
				B.GuideGrid.Hide();
				return;
			}

			if (Aligning)
			{
				PickGrid(A);
				PickGrid(B);
				return;

				void PickGrid(Side side)
				{
					var sheet=side.Current!.Pages[side.Index];
					var pose=Placement(side);
					double cell=CadDrawingMath.DisplaySpacing(
						_owner._gridSpacingMillimetres*CadDrawingMath.PointsPerMillimetre/sheet.Unit,
						pose.Scale,w/pose.Scale,h/pose.Scale);
					side.GuideGrid.ProjectRegistered(w,h,pose,cell,pose,sheet,_owner.ContractBrush("Accent"));
				}
			}
			var basis = VisibleInk(Active) ? Active : (Active == A ? B : A);
			var paper = basis.Current!.Pages[basis.Index];
			double scale = _view.Scale * Unit(basis, paper);
			double spacing = CadDrawingMath.DisplaySpacing(
				_owner._gridSpacingMillimetres * CadDrawingMath.PointsPerMillimetre / paper.Unit,
				scale, w / scale, h / scale);
			if (_angle!=0)
			{
				var lattice = Placement(basis);
				if (basis==Active && _owner.Scroller.Visibility==Visibility.Visible)
				{
					var start = lattice.Map(new(_owner.SelDocTranslate.X*.75,_owner.SelDocTranslate.Y*.75));
					lattice = lattice with { X=start.X,Y=start.Y };
				}
				ProjectRotated(A,Split?A:basis);
				if (Split) ProjectRotated(B,B);
				else B.GuideGrid.Hide();
				return;

				void ProjectRotated(Side pane,Side sheet)
				{
					pane.GuideGrid.ProjectRegistered(w,h,lattice,spacing,Placement(sheet),
						sheet.Current!.Pages[sheet.Index],_owner.ContractBrush("Accent"));
				}
			}
			var rect = SheetBounds(basis);
			double x = rect.X, y = rect.Y;
			if (basis == Active && _owner.Scroller.Visibility == Visibility.Visible)
			{
				x += _owner.SelDocTranslate.X * scale * .75;
				y += _owner.SelDocTranslate.Y * scale * .75;
			}
			var brush = _owner.ContractBrush("Accent");
			A.GuideGrid.Project(w, h, Split ? SheetBounds(A) : rect, x, y, spacing * scale, brush);
			if (Split) B.GuideGrid.Project(w, h, SheetBounds(B), x, y, spacing * scale, brush);
			else B.GuideGrid.Hide();

			double Unit(Side side, Paper p) => p.Unit * (side.Second ? _sheetScale : 1);
			Rect SheetBounds(Side side)
			{
				var p = side.Current!.Pages[side.Index];
				double unit = Unit(side, p);
				var origin = _view.Origin(w, h, p.W * unit, p.H * unit, side.Second);
				return new Rect(origin.X, origin.Y, p.W * unit * _view.Scale, p.H * unit * _view.Scale);
			}
		}

		internal sealed class ReviewGrid
		{
			internal readonly Canvas Layer = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed,
				UseLayoutRounding = false, Tag = "CAD_VIEW_GRID" };
			private readonly TranslateTransform _offset = new();
			private readonly RectangleGeometry _clip = new();
			private readonly ShapePath _lines = new() { StrokeThickness = .6, Opacity = .32,
				UseLayoutRounding = false, Tag = "CAD_VIEW_GRID_LINES" };
			private (double Width, double Height, double Step) _size;

			internal ReviewGrid()
			{
				Layer.Clip = _clip;
				_lines.RenderTransform = _offset;
				Layer.Children.Add(_lines);
			}

			internal void Hide() => Layer.Visibility = Visibility.Collapsed;

			// In a rotated comparison both panes share the editing sheet's grid.
			// Clip each line in the receiving page's local coordinates.
			internal void ProjectRegistered(double w,double h,ReviewRegistration lattice,double step,
				ReviewRegistration page,Paper paper,Brush brush)
			{
				if (!double.IsFinite(step) || step<=0) { Hide(); return; }
				var centre = lattice.Unmap(new(w/2,h/2));
				double radius = Math.Sqrt(w*w+h*h)/2/lattice.Scale;
				var geometry = new PathGeometry();
				var left = centre.X-radius;
				var top = centre.Y-radius;
				int count = (int)Math.Ceiling(2*radius/step)+1;
				for (int i=0; i<count; i++)
				{
					double x = (Math.Ceiling(left/step)+i)*step, y = (Math.Ceiling(top/step)+i)*step;
					Line(new(x,top),new(x,top+2*radius));
					Line(new(left,y),new(left+2*radius,y));
				}
				_size=default;
				_clip.Rect=new Rect(0,0,w,h);
				_offset.X=_offset.Y=0;
				_lines.Stroke=brush;
				_lines.Data=geometry;
				Layer.Visibility=Visibility.Visible;

				void Line(PdfPoint a,PdfPoint b)
				{
					var start=lattice.Map(a);
					var end=lattice.Map(b);
					var p=page.Unmap(start);
					var q=page.Unmap(end);
					double lo=0, hi=1;
					if (!Clip(p.X,q.X-p.X,paper.W) || !Clip(p.Y,q.Y-p.Y,paper.H)) return;
					double dx=end.X-start.X,dy=end.Y-start.Y;
					AddGuideLine(geometry,start.X+lo*dx,start.Y+lo*dy,start.X+hi*dx,start.Y+hi*dy);

					bool Clip(double origin,double delta,double limit)
					{
						if (Math.Abs(delta)<1e-10) return origin>=0 && origin<=limit;
						double t0=-origin/delta, t1=(limit-origin)/delta;
						lo=Math.Max(lo,Math.Min(t0,t1));
						hi=Math.Min(hi,Math.Max(t0,t1));
						return lo<=hi;
					}
				}
			}

			internal void Project(double w, double h, Rect sheet, double x, double y, double step, Brush brush)
			{
				sheet.Intersect(new Rect(0, 0, w, h));
				if (sheet.IsEmpty || !double.IsFinite(step) || step <= 0) { Hide(); return; }
				_clip.Rect = sheet;
				_lines.Stroke = brush;
				// A pan moves a cached path by the fractional cell offset. Keep the path
				// bounded to a few viewports even for extremely large paper spacing.
				double padX = Math.Min(w + 1, step), padY = Math.Min(h + 1, step);
				if (_size != (w, h, step))
				{
					_size = (w, h, step);
					var geometry = new PathGeometry();
					for (double column = padX; column <= w + padX; column += step)
						AddGuideLine(geometry, column, 0, column, h + padY);
					for (double row = padY; row <= h + padY; row += step)
						AddGuideLine(geometry, 0, row, w + padX, row);
					_lines.Data = geometry;
				}
				_offset.X = Offset(x, padX);
				_offset.Y = Offset(y, padY);
				Layer.Visibility = Visibility.Visible;

				double Offset(double origin, double pad)
				{
					double phase = ((origin % step) + step) % step;
					return Math.Min(phase, pad) - pad;
				}
			}
		}
	}
}
