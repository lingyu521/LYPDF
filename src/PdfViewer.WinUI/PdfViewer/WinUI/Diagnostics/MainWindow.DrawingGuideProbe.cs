// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task ProbeDrawingGuidesAsync(DrawingReview? review, string name, Action<bool,string> check,
		Func<FrameworkElement,string,Task> capture, string? prefsFile = null)
	{
		bool beforeGrid = _gridVisible, beforeCross = _viewerPreferences.CrosshairVisible;
		bool snap = _gridSnapEnabled;
		double spacing = _gridSpacingMillimetres;
		uint color = _viewerPreferences.CrosshairColor;
		int oldLength = _viewerPreferences.CrosshairLengthPercent, oldBox = _viewerPreferences.CrosshairBoxSize;
		var visible = () => CrosshairLayer.Children.OfType<Canvas>().Where(c => c.Visibility == Visibility.Visible).ToArray();
		void GridVisible(bool value)
		{
			_gridVisible = value;
			SyncCadDrawingAssistUi();
			RefreshCadGrid();
		}
		void Check(bool ok, string step) => check(ok, name + " " + step);
		try
		{
			_viewerPreferences.CrosshairLengthPercent = 100;
			_viewerPreferences.CrosshairBoxSize = 10;
			SetCrosshairVisible(true);
			GridVisible(true);
			RootGrid.UpdateLayout();
			bool split = review?.Mode == ReviewMode.Split;
			FrameworkElement host = review == null ? Scroller : split ? review.B.Host : review.A.Host;
			var pt = new Point(host.ActualWidth * .55, host.ActualHeight * .48);
			void Move() => PositionCrosshair(host.TransformToVisual(CrosshairLayer).TransformPoint(pt));
			Move();
			RootGrid.UpdateLayout();
			var guides = visible();
			Check(TglCrosshair.IsEnabled && TglCrosshair.IsChecked == true && !CrosshairLayer.IsHitTestVisible &&
				guides.Length == (split ? 2 : 1), "crosshair count and input pass-through");
			RepostCursor();
			Check(ReferenceEquals(ContentHost.CurrentCursor, CurCadOverlay) &&
				ReferenceEquals(DocumentWorkspace.CurrentCursor, CurCadOverlay), "native arrow suppressed on both surfaces");
			for (int i = 0; i < guides.Length; i++)
			{
				var pane = i == 0 && split ? review!.A.Host : host;
				var lines = (Canvas)guides[i].Children[0];
				var area = ((RectangleGeometry)guides[i].Clip).Rect;
				var arms = ((PathGeometry)((ShapePath)lines.Children[1]).Data).Figures;
				Check(arms.Count == 5 && arms[4].IsClosed && !arms[4].IsFilled && arms[4].Segments.Count == 3 &&
					Math.Abs(arms[4].StartPoint.X - area.Width + 5) < .1 && Math.Abs(arms[4].StartPoint.Y - area.Height + 5) < .1,
					"four arms and centered hollow pickbox " + i);
				var center = lines.TransformToVisual(pane).TransformPoint(new Point(area.Width, area.Height));
				Check(Math.Abs(center.X - pt.X) < 1 && Math.Abs(center.Y - pt.Y) < 1 &&
					Math.Abs(area.Width - pane.ActualWidth) < 1 && Math.Abs(area.Height - pane.ActualHeight) < 1,
					"registered crosshair " + i);
			}

			if (review == null)
			{
				Check(_cadGridLineCount > 0, "existing page grid");
				var oldFile = prefsFile!;
				File.WriteAllText(oldFile, "{\"GridVisible\":true,\"GridSpacingMillimetres\":12.5}");
				var saved = ViewerPreferences.Load(oldFile);
				Check(!saved.CrosshairVisible && saved.CrosshairColor == 0xffff0000 && saved.GridVisible &&
					saved.CrosshairLengthPercent == 100 && saved.CrosshairBoxSize == 10,
					"old settings keep grid and default to full length red cross and 10px pickbox");
				File.WriteAllText(oldFile, System.Text.Json.JsonSerializer.Serialize(new { CrosshairColor = 0xff007c97u }));
				Check(ViewerPreferences.Load(oldFile).CrosshairColor == 0xffff0000, "previous default red migration");
				File.WriteAllText(oldFile, System.Text.Json.JsonSerializer.Serialize(new { CrosshairColor = 0xff419b79u }));
				Check(ViewerPreferences.Load(oldFile).CrosshairColor == 0xff419b79, "old custom color preserved");
				File.WriteAllText(oldFile, System.Text.Json.JsonSerializer.Serialize(new { CrosshairColor = 0xff007c97u,
					CrosshairLengthPercent = -6, CrosshairBoxSize = 500 }));
				Check(ViewerPreferences.Load(oldFile) is { CrosshairColor: 0xff007c97, CrosshairLengthPercent: 1, CrosshairBoxSize: 40 },
					"explicit teal preserved and invalid dimensions clamped");
				saved.CrosshairVisible = true;
				saved.CrosshairColor = 0xff71234a;
				saved.Save(oldFile);
				saved = ViewerPreferences.Load(oldFile);
				Check(saved.CrosshairVisible && saved.CrosshairColor == 0xff71234a && saved.GridSpacingMillimetres == 12.5,
					"custom color and visibility round trip");
			}
			else
			{
				var a = review.A.GuideGrid.Layer;
				var b = review.B.GuideGrid.Layer;
				Check(a.Visibility == Visibility.Visible && (b.Visibility == Visibility.Visible) == split &&
					_cadGridLayer.Children.Count == 0 && !a.IsHitTestVisible && !b.IsHitTestVisible,
					"one grid per visible pane");
				if (split)
				{
					var pa = (ShapePath)a.Children[0];
					var pb = (ShapePath)b.Children[0];
					var ma = (TranslateTransform)pa.RenderTransform;
					var mb = (TranslateTransform)pb.RenderTransform;
					Check(((PathGeometry)pa.Data).Figures.Count > 0 && ((PathGeometry)pa.Data).Figures.Count ==
						((PathGeometry)pb.Data).Figures.Count && ma.X == mb.X && ma.Y == mb.Y, "shared grid phase");
				}
			}
			SetCrosshairColor(0xffad225e);
			Check(guides.All(c => ((ShapePath)((Canvas)c.Children[0]).Children[1]).Stroke is
				SolidColorBrush { Color: { A:255, R:173, G:34, B:94 } }), "recolor all visible crosshairs");
			await RegionWaitAsync(() => TglCrosshair.Content is Image { Tag:string tag } &&
				tag.StartsWith("DrawingCrosshair|True|",StringComparison.Ordinal), "selected crosshair icon");
			// Pointer exits or deactivation can happen during asynchronous screenshots.
			// Exercise the two switches synchronously on the same mouse sample.
			Move();
			GridVisible(false);
			Check(visible().Length == guides.Length && _cadGridLineCount == 0 &&
				(review == null || (review.A.GuideGrid.Layer.Visibility == Visibility.Collapsed &&
					review.B.GuideGrid.Layer.Visibility == Visibility.Collapsed)), "grid off leaves crosshairs");
			GridVisible(true);
			SetCrosshairVisible(false);
			Check(visible().Length == 0 && TglGridView.IsChecked == true && _gridSnapEnabled == snap &&
				_gridSpacingMillimetres == spacing, "crosshair off preserves grid and snapping");
			Check(!ReferenceEquals(ContentHost.CurrentCursor, CurCadOverlay) &&
				!ReferenceEquals(DocumentWorkspace.CurrentCursor, CurCadOverlay), "restore normal pointer");
			SetCrosshairVisible(true);
			Move();
			PositionCrosshair(new Point(-50, -50));
			Check(visible().Length == 0 && !_cadCursorShown, "outside viewport");
			await RegionWaitAsync(() => TglCrosshair.Content is Image { Tag:string tag } &&
				tag.StartsWith("DrawingCrosshair|True|",StringComparison.Ordinal), "crosshair ready");
			RootGrid.UpdateLayout();
			Move();
			await capture(RootGrid, name);
			if (review == null)
			{
				T Element<T>(ContentDialog root, string id) where T : FrameworkElement =>
					TypographyVisuals(root).OfType<T>().Single(v => v.Name == id);
				async Task<(ContentDialog Dialog, Task Pending)> Settings()
				{
					var pending = ShowCrosshairSettingsAsync(prefsFile);
					ContentDialog? picker = null;
					await RegionWaitAsync(() => (picker = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
						.Select(p => p.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
						.FirstOrDefault(d => Equals(d.Tag, "CrosshairSettings") && d.IsLoaded)) != null, "crosshair settings opened");
					await Task.Delay(160);
					return (picker!, pending);
				}
				var (dialog, picking) = await Settings();
				var editor = TypographyVisuals(dialog).OfType<ColorEditor>().Single();
				Check(editor.Value == 0xffad225e && !_cadCursorShown, "picker opens on current color with normal cursor");
				editor.SelectAci(22);
				Check(editor.Value != 0xffad225e, "CAD palette changes preview");
				Element<Slider>(dialog, "CrosshairLengthSlider").Value = 48;
				Element<NumberBox>(dialog, "CrosshairBox").Value = 18;
				Check(Element<NumberBox>(dialog, "CrosshairLength").Value == 48 &&
					Element<Slider>(dialog, "CrosshairBoxSlider").Value == 18, "sliders and inputs stay in sync");
				await capture(dialog, "guide-color");
				dialog.Hide();
				await picking;
				Check(_viewerPreferences is { CrosshairColor: 0xffad225e, CrosshairLengthPercent: 100, CrosshairBoxSize: 10 },
					"cancel keeps all settings");
				(dialog, picking) = await Settings();
				editor = TypographyVisuals(dialog).OfType<ColorEditor>().Single();
				InvokeRegionButton(Element<Button>(dialog, "CrosshairReset"));
				await RegionWaitAsync(() => editor.Value == 0xffff0000, "red reset");
				Check(Element<NumberBox>(dialog, "CrosshairLength").Value == 100 &&
					Element<Slider>(dialog, "CrosshairBoxSlider").Value == 10, "default dimensions restored");
				await capture(dialog, "guide-defaults");
				Element<NumberBox>(dialog, "CrosshairLength").Value = 48;
				Element<Slider>(dialog, "CrosshairBoxSlider").Value = 18;
				await ClickDocumentProbeDialogAsync(() => dialog, "PrimaryButton");
				await picking;
				Check(ViewerPreferences.Load(prefsFile) is { CrosshairColor: 0xffff0000, CrosshairLengthPercent: 48,
					CrosshairBoxSize: 18, CrosshairVisible: true }, "apply saves all settings together");
			}
			else
			{
				_viewerPreferences.CrosshairLengthPercent = 48;
				_viewerPreferences.CrosshairBoxSize = 18;
				SetCrosshairColor(0xffff0000);
			}
			Move();
			RootGrid.UpdateLayout();
			foreach (var layer in guides)
			{
				var area = ((RectangleGeometry)layer.Clip).Rect;
				var path = (ShapePath)((Canvas)layer.Children[0]).Children[1];
				var arms = ((PathGeometry)path.Data).Figures;
				Check(path.Stroke is SolidColorBrush { Color: { R:255, G:0, B:0 } } &&
					Math.Abs(arms[0].StartPoint.X - area.Width * .76) < .1 &&
					Math.Abs(arms[2].StartPoint.Y - area.Height * .76) < .1 &&
					Math.Abs(arms[4].StartPoint.X - area.Width + 9) < .1 &&
					Math.Abs(arms[4].StartPoint.Y - area.Height + 9) < .1, "custom length, pickbox and red ink rendered");
			}
			if (review == null || name.StartsWith("plans-", StringComparison.Ordinal) || name.StartsWith("sheets-", StringComparison.Ordinal))
				await capture(RootGrid, name + "-custom");
		}
		finally
		{
			HideCrosshair();
			_viewerPreferences.CrosshairLengthPercent = oldLength;
			_viewerPreferences.CrosshairBoxSize = oldBox;
			SetCrosshairColor(color);
			SetCrosshairVisible(beforeCross);
			GridVisible(beforeGrid);
		}
	}
}
