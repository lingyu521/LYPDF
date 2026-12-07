using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using Windows.Foundation;
using Windows.UI;

namespace PdfViewer.WinUI.Dialogs;

public sealed class RecentRegionColors : StackPanel
{
	private sealed class SwatchWrapPanel : Panel
	{
		private const double Side = 32.0;

		private const double Gap = 5.0;

		protected override Size MeasureOverride(Size availableSize)
		{
			double num = (double.IsFinite(availableSize.Width) ? Math.Max(0.0, availableSize.Width) : 365.0);
			double num2 = Math.Min(32.0, num);
			int num3 = Math.Max(1, (int)Math.Floor((num + 5.0) / 37.0));
			foreach (UIElement child in Children)
			{
				child.Measure(new Size(num2, 32.0));
			}
			int count = Children.Count;
			return new Size((count == 0) ? 0.0 : ((double)Math.Min(count, num3) * (num2 + 5.0) - 5.0), (count == 0) ? 0.0 : (Math.Ceiling((double)count / (double)num3) * 37.0 - 5.0));
		}

		protected override Size ArrangeOverride(Size finalSize)
		{
			double width = Math.Min(32.0, Math.Max(0.0, finalSize.Width));
			int num = Math.Max(1, (int)Math.Floor((finalSize.Width + 5.0) / 37.0));
			for (int i = 0; i < Children.Count; i++)
			{
				Children[i].Arrange(new Rect((double)(i % num) * 37.0, (double)(i / num) * 37.0, width, 32.0));
			}
			return finalSize;
		}
	}

	private readonly ColorEditor _editor;

	private readonly RegionColorHistory _store;

	private readonly SwatchWrapPanel _swatches = new SwatchWrapPanel
	{
		Tag = "RegionRecentColorSwatches"
	};

	private readonly TextBlock _empty;

	public RecentRegionColors(ColorEditor editor, RegionColorHistory? store = null)
	{
		_editor = editor;
		_store = store ?? new RegionColorHistory();
		Tag = "RegionRecentColors";
		AutomationProperties.SetAutomationId(this, "RegionRecentColors");
		Spacing = 5.0;
		Margin = new Thickness(0.0, 3.0, 0.0, 0.0);
		Children.Add(new TextBlock
		{
			Text = UiText.L("近期使用的颜色"),
			FontSize = UiTypography.Caption
		});
		_empty = DialogTheme.Load<TextBlock>("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource MutedFg}' TextWrapping='Wrap'/>", editor);
		_empty.Text = UiText.L("尚无近期颜色");
		_empty.FontSize = UiTypography.Caption;
		_empty.Tag = "RegionRecentColorsEmpty";
		Children.Add(_empty);
		Children.Add(_swatches);
		_editor.ValueChanged += (object? _, EventArgs _) =>
		{
			UpdateSelection();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			Refresh();
		};
		Refresh();
	}

	public void RememberCurrent()
	{
		if (_editor.IsValid)
		{
			try
			{
				_store.Remember(_editor.Value);
			}
			catch (Exception ex)
			{
				Logger.Warn("[REGION-COLOR-HISTORY] Could not save recent colors (" + ex.GetType().Name + ").");
			}
			Refresh();
		}
	}

	private void Refresh()
	{
		_swatches.Children.Clear();
		IReadOnlyList<uint> colors = _store.Colors;
		_empty.Visibility = ((colors.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
		_swatches.Visibility = ((colors.Count == 0) ? Visibility.Collapsed : Visibility.Visible);
		foreach (uint color in colors)
		{
			string text = $"#{color & 0xFFFFFF:X6}";
			Button button = DialogTheme.Load<Button>("<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='32' Height='32' MinWidth='0' MinHeight='0' Padding='4' HorizontalContentAlignment='Center' VerticalContentAlignment='Center' Background='{ThemeResource CardBg}' BorderBrush='{ThemeResource Accent}' BorderThickness='0' CornerRadius='3'/>", _editor);
			button.Tag = "RegionRecentColor:" + text;
			button.DataContext = color;
			Border border = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' BorderBrush='{ThemeResource BorderKey}' BorderThickness='1' CornerRadius='1'/>", _editor);
			border.Background = new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)(color >> 16), (byte)(color >> 8), (byte)color));
			button.Content = border;
			ToolTipService.SetToolTip(button, text);
			AutomationProperties.SetName(button, text);
			AutomationProperties.SetAutomationId(button, "RegionRecentColor_" + text.Substring(1));
			button.Click += (object _, RoutedEventArgs _) =>
			{
				_editor.SetValue(color);
			};
			_swatches.Children.Add(button);
		}
		UpdateSelection();
	}

	private void UpdateSelection()
	{
		foreach (Button child in _swatches.Children)
		{
			bool flag = _editor.IsValid && child.DataContext is uint num && num == _editor.Value;
			child.BorderThickness = new Thickness(flag ? 2 : 0);
			child.Padding = new Thickness(flag ? 2 : 4);
		}
	}
}
