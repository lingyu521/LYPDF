using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Drawings;
using Windows.Foundation;

namespace PdfViewer.WinUI;

internal static class DrawingRenamePreview
{
	internal sealed record Field(string Key, string Name, int Number, PdfRect Bounds, bool FullyInside);

	internal sealed record Layout(PdfRect PageBounds, IReadOnlyList<Field> Fields);

	internal static Layout Calculate(double width, double height, DrawingFolderRow row, DrawingInfoTemplate template, double originX = 0.0, double originY = 0.0)
	{
		if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0.0 || height <= 0.0 || !double.IsFinite(originX) || !double.IsFinite(originY) || !double.IsFinite(row.VisibleWidthMm) || !double.IsFinite(row.VisibleHeightMm) || row.VisibleWidthMm <= 0.0 || row.VisibleHeightMm <= 0.0)
		{
			return new Layout(new PdfRect(0.0, 0.0, 0.0, 0.0), Array.Empty<Field>());
		}
		double scale = Math.Min(width / row.VisibleWidthMm, height / row.VisibleHeightMm);
		double num = row.VisibleWidthMm * scale;
		double num2 = row.VisibleHeightMm * scale;
		PdfRect page = new PdfRect(originX + (width - num) / 2.0, originY + (height - num2) / 2.0, num, num2);
		Field[] fields = template.Fields.Select((DrawingInfoField field, int index) =>
		{
			PdfRect regionFromCornerMm = field.RegionFromCornerMm;
			double num3 = row.VisibleWidthMm + regionFromCornerMm.X;
			double num4 = row.VisibleHeightMm + regionFromCornerMm.Y;
			bool fullyInside = num3 >= 0.0 && num4 >= 0.0 && num3 + regionFromCornerMm.Width <= row.VisibleWidthMm + 1E-07 && num4 + regionFromCornerMm.Height <= row.VisibleHeightMm + 1E-07;
			return new Field(field.Key, field.Name, index + 1, new PdfRect(page.X + num3 * scale, page.Y + num4 * scale, regionFromCornerMm.Width * scale, regionFromCornerMm.Height * scale), fullyInside);
		}).ToArray();
		return new Layout(page, fields);
	}

	internal static Layout Draw(Image image, Canvas overlay, DrawingFolderRow row, DrawingInfoTemplate template)
	{
		overlay.Children.Clear();
		overlay.IsHitTestVisible = false;
		overlay.Clip = null;
		if (image.Source == null || image.ActualWidth <= 0.0 || image.ActualHeight <= 0.0)
		{
			return new Layout(new PdfRect(0.0, 0.0, 0.0, 0.0), Array.Empty<Field>());
		}
		Point point = image.TransformToVisual(overlay).TransformPoint(default);
		Layout layout = Calculate(image.ActualWidth, image.ActualHeight, row, template, point.X, point.Y);
		PdfRect pageBounds = layout.PageBounds;
		if (pageBounds.Width <= 0.0 || pageBounds.Height <= 0.0)
		{
			return layout;
		}
		overlay.Clip = new RectangleGeometry
		{
			Rect = new Rect(pageBounds.X, pageBounds.Y, pageBounds.Width, pageBounds.Height)
		};
		var theme = UiThemePalette.For(overlay);
		Brush brush = theme.Brush("Accent");
		Brush brush2 = theme.Brush("DangerFg");
		Brush foreground = theme.Brush("OnAccentFg");
		foreach (Field field in layout.Fields)
		{
			PdfRect bounds = field.Bounds;
			if (!(bounds.X >= pageBounds.X + pageBounds.Width) && !(bounds.Y >= pageBounds.Y + pageBounds.Height) && !(bounds.X + bounds.Width <= pageBounds.X) && !(bounds.Y + bounds.Height <= pageBounds.Y))
			{
				Brush brush3 = (field.FullyInside ? brush : brush2);
				Rectangle rectangle = new Rectangle
				{
					Width = bounds.Width,
					Height = bounds.Height,
					Stroke = brush3,
					StrokeThickness = 1.0,
					StrokeDashArray = new DoubleCollection { 3.0, 2.0 },
					Tag = "drawingField:" + field.Key
				};
				AutomationProperties.SetName(rectangle, field.Name);
				Canvas.SetLeft(rectangle, bounds.X);
				Canvas.SetTop(rectangle, bounds.Y);
				overlay.Children.Add(rectangle);
				Border border = new Border
				{
					Background = brush3,
					CornerRadius = new CornerRadius(2.0),
					MinWidth = 14.0,
					Padding = new Thickness(2.0, 0.0, 2.0, 0.0),
					Child = new TextBlock
					{
						Text = field.Number.ToString(CultureInfo.InvariantCulture),
						FontSize = 12.0,
						Foreground = foreground,
						TextAlignment = TextAlignment.Center
					},
					Tag = "drawingFieldNumber:" + field.Key
				};
				Canvas.SetLeft(border, Math.Max(pageBounds.X, Math.Min(bounds.X, pageBounds.X + pageBounds.Width - 14.0)));
				Canvas.SetTop(border, Math.Max(pageBounds.Y, Math.Min(bounds.Y, pageBounds.Y + pageBounds.Height - 16.0)));
				overlay.Children.Add(border);
			}
		}
		return layout;
	}
}
