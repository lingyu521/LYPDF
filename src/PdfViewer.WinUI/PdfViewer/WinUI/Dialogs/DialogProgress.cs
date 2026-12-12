using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI.Dialogs;

internal sealed class DialogProgress
{
	internal StackPanel Panel { get; }

	internal ProgressBar Bar { get; }

	internal TextBlock Label { get; }

	private readonly bool _barOnly;

	internal DialogProgress(ContentDialog dialog, string tag, bool barOnly = false)
	{
		_barOnly = barOnly;
		DialogProgress dialogProgress = this;
		Grid header = (Grid)MovableDialog.Ensure(dialog).Header;
		Panel = new StackPanel
		{
			Spacing = barOnly ? 0 : 4,
			Margin = new Thickness(0.0, 6.0, 0.0, 0.0),
			Visibility = barOnly ? Visibility.Visible : Visibility.Collapsed,
			IsHitTestVisible = false,
			Tag = tag
		};
		Grid grid = new Grid
		{
			ColumnDefinitions = 
			{
				new ColumnDefinition(),
				new ColumnDefinition
				{
					Width = GridLength.Auto
				}
			}
		};
		Label = new TextBlock
		{
			FontSize = UiTypography.Caption,
			TextWrapping = TextWrapping.Wrap,
			Visibility = barOnly ? Visibility.Collapsed : Visibility.Visible,
			Tag = tag + "Text"
		};
		grid.Children.Add(Label);
		Bar = DialogTheme.Load<ProgressBar>("<ProgressBar xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Minimum='0' Maximum='100' Height='4' CornerRadius='2' Foreground='{ThemeResource Accent}' />", header);
		Bar.Tag = tag + "Bar";
		Panel.Children.Add(grid);
		Panel.Children.Add(Bar);
		Grid.SetRow(Panel, 1);
		Grid.SetColumnSpan(Panel, 2);
		header.Children.Add(Panel);
		header.ActualThemeChanged += (FrameworkElement _, object _) =>
		{
			dialogProgress.Bar.RequestedTheme = header.ActualTheme;
		};
	}

	internal void Update(string text, int completed = 0, int total = 0)
	{
		Panel.Visibility = Visibility.Visible;
		if (!_barOnly)
			Label.Text = text;
		Bar.IsIndeterminate = total <= 0;
		if (total > 0)
		{
			Bar.Value = Math.Clamp(100.0 * (double)completed / (double)total, 0.0, 100.0);
		}
	}

	internal void Complete(string text)
	{
		Update(text, 1, 1);
	}

	internal void Stop(string text)
	{
		Panel.Visibility = Visibility.Visible;
		if (!_barOnly)
			Label.Text = text;
		Bar.IsIndeterminate = false;
		Bar.Value = 0.0;
	}
}
