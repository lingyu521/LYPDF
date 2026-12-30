// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Drawings;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RevisionWorkflow
	{
		private sealed class AxisSheet
		{
			internal const int MaxBoxes = 256;
			internal StackPanel Content { get; } = new() { Spacing = 4 };
			internal AnnotationPageFrame? Frame { get; private set; }
			internal PdfPoint? Point { get; private set; }
			private readonly Grid _paper = new() { Background = BrushFromArgb(0xFFFFFFFF) };
			private readonly Image _image = new() { Stretch = Stretch.Fill };
			private readonly Canvas _bounds = new() { IsHitTestVisible = false };
			private readonly Canvas _marker = new() { IsHitTestVisible = false };

			internal AxisSheet(MainWindow owner, string id, string caption, double height, Action<AxisSheet> picked)
			{
				Content.Children.Add(FlatLabel(caption, true));
				_paper.Children.Add(_image);
				_paper.Children.Add(_bounds);
				_paper.Children.Add(_marker);
				Id(_image, id);
				AutomationProperties.SetName(_image, caption);
				// The transformed child is exactly the rendered paper. Taps in the
				// margins never enter this handler, regardless of aspect or DPI.
				var preview = new Viewbox { Child = _paper, Stretch = Stretch.Uniform };
				var zoom = new ScrollViewer { Content = preview, Height = height, ZoomMode = ZoomMode.Enabled,
					MinZoomFactor = 1, MaxZoomFactor = 6, HorizontalScrollMode = ScrollMode.Enabled,
					VerticalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
					VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Tag = "DialogScrollGutter" };
				zoom.SizeChanged += (_, e) =>
				{
					preview.Width = e.NewSize.Width;
					preview.Height = e.NewSize.Height;
				};
				Content.Children.Add(FlatFrame(owner, zoom));
				_paper.Tapped += (_, e) =>
				{
					if (Frame == null) return;
					var pt = e.GetPosition(_paper);
					if (!(pt.X >= 0 && pt.Y >= 0 && pt.X <= _paper.Width && pt.Y <= _paper.Height)) return;
					var page = Frame.Frame.CropPage;
					Point = new(pt.X / _paper.Width * page.DisplayWidth, pt.Y / _paper.Height * page.DisplayHeight);
					_marker.Children.Clear();
					var brush = BrushFromArgb(0xFFE22C16);
					Mark(pt.X - 20, pt.Y - 2, 40, 4);
					Mark(pt.X - 2, pt.Y - 20, 4, 40);
					e.Handled = true;
					picked(this);

					void Mark(double x, double y, double w, double h)
					{
						var bar = new Rectangle { Width = w, Height = h, Fill = brush };
						Canvas.SetLeft(bar, x);
						Canvas.SetTop(bar, y);
						_marker.Children.Add(bar);
					}
				};
			}

			internal void Show(DrawingRevisionSample sample)
			{
				_paper.Width = sample.Image.Width;
				_paper.Height = sample.Image.Height;
				_image.Source = MarkBitmap(sample.Image);
				Frame = sample.Frame;
			}

			internal void ResetPoint()
			{
				Point = null;
				_marker.Children.Clear();
			}

			internal void Clear()
			{
				_image.Source = null;
				Frame = null;
				ResetPoint();
				_bounds.Children.Clear();
			}

			internal void Draw(AnnotationBatchRow? row)
			{
				_bounds.Children.Clear();
				if (Frame == null || row?.DisplayBounds is not PdfRect extent) return;
				var page = Frame.Frame.CropPage;
				double sx = _paper.Width / page.DisplayWidth, sy = _paper.Height / page.DisplayHeight;
				var brush = BrushFromArgb(row.Outside ? 0xFFD82816 : 0xFF007EAB);
				if (row.Placements.Count > MaxBoxes) Box(extent);
				else foreach (var rect in row.Placements) Box(rect);

				void Box(PdfRect rect)
				{
					double left = Math.Clamp(rect.X * sx, 0, _paper.Width);
					double top = Math.Clamp(rect.Y * sy, 0, _paper.Height);
					double right = Math.Clamp((rect.X + rect.Width) * sx, 0, _paper.Width);
					double bottom = Math.Clamp((rect.Y + rect.Height) * sy, 0, _paper.Height);
					var outline = new Rectangle { Width = Math.Max(8, right - left), Height = Math.Max(8, bottom - top),
						Stroke = brush, StrokeThickness = 4 };
					Canvas.SetLeft(outline, left);
					Canvas.SetTop(outline, top);
					_bounds.Children.Add(outline);
				}
			}
		}
	}
}
