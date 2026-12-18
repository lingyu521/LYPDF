// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task ShowCrosshairSettingsAsync(string? preferencesPath = null)
	{
		if (_shutdownRequested || DialogHost.IsOpen) return;
		HideCrosshair();
		var color = new ColorEditor();
		color.SetValue(_viewerPreferences.CrosshairColor);
		var preview = new Canvas { Height = 78, Background = BrushFromArgb(0xfff9fafb), IsHitTestVisible = false };
		var sample = new CrosshairVisual(preview, color.Value);
		var controls = new StackPanel { Spacing = 5 };
		var length = AddDimension("CrosshairLength", DraftText("十字线长度 (%)", "Crosshair length (%)"),
			1, 100, _viewerPreferences.CrosshairLengthPercent);
		var box = AddDimension("CrosshairBox", DraftText("中心方框边长 (px)", "Pickbox size (px)"),
			ViewerPreferences.MinCrosshairBoxSize, ViewerPreferences.MaxCrosshairBoxSize, _viewerPreferences.CrosshairBoxSize);
		var reset = new Button { Name = "CrosshairReset", Content = DraftText("恢复默认", "Reset to defaults"),
			HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 28, Padding = new Thickness(6, 2, 6, 2) };
		var right = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
		right.Children.Add(FlatFrame(this, preview));
		right.Children.Add(reset);
		var sizes = FlatGrid(-1, 152);
		sizes.ColumnSpacing = 18;
		FlatPut(sizes, controls);
		FlatPut(sizes, right, 1);
		var body = new StackPanel { Spacing = 10 };
		body.Children.Add(sizes);
		body.Children.Add(new Border { Height = 1, Background = ContractBrush("MutedFg"), Opacity = .35 });
		body.Children.Add(color);

		var dialog = new ContentDialog
		{
			Tag = "CrosshairSettings",
			Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
			PrimaryButtonText = UiText.L("确定"), CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		dialog.Resources["ContentDialogMaxWidth"] = 560d;
		MovableDialog.Enable(dialog, DraftText("十字线设置", "Crosshair settings"));
		preview.SizeChanged += (_, _) => RefreshPreview();
		color.ValueChanged += (_, _) =>
		{
			sample.SetColor(color.Value);
			RefreshPreview();
		};
		length.ValueChanged += (_, _) => RefreshPreview();
		box.ValueChanged += (_, _) => RefreshPreview();
		reset.Click += (_, _) =>
		{
			length.Value = ViewerPreferences.DefaultCrosshairLengthPercent;
			box.Value = ViewerPreferences.DefaultCrosshairBoxSize;
			color.SetValue(ViewerPreferences.DefaultCrosshairColor);
		};
		dialog.PrimaryButtonClick += (_, e) =>
		{
			if (!double.IsFinite(length.Value) || !double.IsFinite(box.Value) || !color.TryCommit())
				e.Cancel = true;
		};
		RefreshPreview();
		if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary) return;
		color.Remember();
		_viewerPreferences.CrosshairLengthPercent = (int)length.Value;
		_viewerPreferences.CrosshairBoxSize = (int)box.Value;
		SetCrosshairColor(color.Value);
		SaveCadDrawingPreferences(preferencesPath);

		void RefreshPreview()
		{
			dialog.IsPrimaryButtonEnabled = double.IsFinite(length.Value) && double.IsFinite(box.Value) && color.IsValid;
			if (!dialog.IsPrimaryButtonEnabled) return;
			double w = preview.ActualWidth, h = preview.ActualHeight;
			sample.Show(new Rect(0, 0, w, h), new Point(w / 2, h / 2), (int)length.Value, (int)box.Value);
		}

		NumberBox AddDimension(string name, string label, int min, int max, int initial)
		{
			var slider = new Slider { Name = name + "Slider", Minimum = min, Maximum = max,
				StepFrequency = 1, SmallChange = 1, Value = initial, IsThumbToolTipEnabled = false };
			var number = new NumberBox { Name = name, Minimum = min, Maximum = max, Value = initial,
				SmallChange = 1, MinWidth = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
			AutomationProperties.SetName(slider, label);
			AutomationProperties.SetName(number, label);
			slider.ValueChanged += (_, e) => number.Value = Math.Round(e.NewValue);
			number.ValueChanged += (_, e) =>
			{
				if (!double.IsFinite(e.NewValue)) return;
				double rounded = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
				if (rounded != e.NewValue) number.Value = rounded;
				if (slider.Value != rounded) slider.Value = rounded;
			};
			var row = FlatGrid(-1, 76);
			row.ColumnSpacing = 10;
			FlatPut(row, slider);
			FlatPut(row, number, 1);
			controls.Children.Add(FlatLabel(label));
			controls.Children.Add(row);
			return number;
		}
	}
}
