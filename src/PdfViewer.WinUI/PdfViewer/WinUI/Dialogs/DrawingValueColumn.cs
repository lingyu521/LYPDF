using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using WinUI.TableView;

namespace PdfViewer.WinUI.Dialogs;

public sealed class DrawingValueColumn : TableViewBoundColumn
{
	private static readonly Thickness TextCellMargin = new(7.0, 2.0, 7.0, 2.0);

	public required Func<object, string> Read { get; init; }

	internal string HeaderText => Header is Button button ? AutomationProperties.GetName(button) : Header?.ToString() ?? "";

	public string? DisplayPath { get; init; }

	public string? TogglePath { get; init; }
	public string? ToggleEnabledPath { get; init; }

	public string? ElementTag { get; init; }

	public bool Wrap { get; init; }

	public bool SelectText { get; init; }

	public Func<object, bool>? CanEdit { get; init; }

	public string? FieldKey { get; init; }

	public bool IsRowHeader { get; init; }

	public Func<object, string, object?>? ParseClipboardValue { get; init; }

	public Func<object, bool>? HasValidationError { get; init; }

	public Func<object, IEnumerable<object>>? Choices { get; init; }

	public Func<object, object?>? Choice { get; init; }

	public string ChoiceDisplayMemberPath { get; init; } = "Name";

	public bool OpenChoiceOnClick { get; init; }

	public Action<object, object?, IReadOnlyList<object>>? Write { get; init; }

	public Func<object, FrameworkElement>? Display { get; init; }

	public override FrameworkElement GenerateElement(TableViewCell cell, object? item)
	{
		if (item == null)
		{
			return new TextBlock();
		}
		if (TogglePath != null)
		{
			cell.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			cell.VerticalContentAlignment = VerticalAlignment.Stretch;
			cell.Resources["TableViewCellSelectionBrush"] = new SolidColorBrush(Colors.Transparent);
			cell.Resources["TableViewCellBackgroundSelected"] = new SolidColorBrush(Colors.Transparent);
			DrawingTableCheckBox drawingTableCheckBox = new DrawingTableCheckBox
			{
				Tag = ElementTag,
				MinWidth = 0.0,
				MinHeight = 0.0,
				Padding = new Thickness(0.0),
				Background = new SolidColorBrush(Colors.Transparent),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Center,
				VerticalContentAlignment = VerticalAlignment.Center
			};
			AutomationProperties.SetName(drawingTableCheckBox, Header?.ToString() ?? "");
			drawingTableCheckBox.SetBinding(ToggleButton.IsCheckedProperty, new Binding
			{
				Source = item,
				Path = new PropertyPath(TogglePath),
				Mode = BindingMode.TwoWay
			});
			if (ToggleEnabledPath != null)
			{
				drawingTableCheckBox.SetBinding(Control.IsEnabledProperty, new Binding
				{
					Source = item,
					Path = new PropertyPath(ToggleEnabledPath),
					Mode = BindingMode.OneWay
				});
			}
			return drawingTableCheckBox;
		}
		if (OpenChoiceOnClick && Choices != null)
		{
			TextBlock textBlock = new TextBlock
			{
				Text = Read(item),
				FontSize = UiTypography.Caption,
				TextTrimming = TextTrimming.CharacterEllipsis,
				VerticalAlignment = VerticalAlignment.Center,
				Tag = ElementTag + ":name"
			};
			if (DisplayPath != null)
			{
				textBlock.SetBinding(TextBlock.TextProperty, new Binding
				{
					Source = item,
					Path = new PropertyPath(DisplayPath),
					Mode = BindingMode.OneWay
				});
			}
			Grid grid = new Grid
			{
				ColumnSpacing = 5.0
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			grid.Children.Add(textBlock);
			FontIcon fontIcon = new FontIcon
			{
				Glyph = "\ue70d",
				FontFamily = new FontFamily("Segoe MDL2 Assets"),
				FontSize = 9.0,
				VerticalAlignment = VerticalAlignment.Center
			};
			Grid.SetColumn(fontIcon, 1);
			grid.Children.Add(fontIcon);
			DrawingChoiceButton button = new DrawingChoiceButton
			{
				Content = grid,
				DataContext = item,
				Tag = ElementTag,
				MinWidth = 0.0,
				MinHeight = 26.0,
				Padding = new Thickness(6.0, 0.0, 6.0, 0.0),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				IsEnabled = (CanEdit?.Invoke(item) ?? true),
				CaptureItems = () => (cell.TableView as DrawingTableView)?.CaptureEditingItems(item, this) ?? [item]
			};
			button.SetBinding(Control.BackgroundProperty, new Binding
			{
				Source = cell,
				Path = new PropertyPath("Background"),
				Mode = BindingMode.OneWay
			});
			button.SetBinding(Control.ForegroundProperty, new Binding
			{
				Source = cell,
				Path = new PropertyPath("Foreground"),
				Mode = BindingMode.OneWay
			});
			textBlock.SetBinding(TextBlock.ForegroundProperty, new Binding
			{
				Source = cell,
				Path = new PropertyPath("Foreground"),
				Mode = BindingMode.OneWay
			});
			ToolTipService.SetToolTip(button, Read(item));
			button.Click += (object _, RoutedEventArgs _) =>
			{
				(cell.TableView as DrawingTableView)?.OpenChoice(cell, item, this, button.TakePointerItems());
			};
			return button;
		}
		if (Display != null)
		{
			FrameworkElement frameworkElement = Display(item);
			if (frameworkElement is Button { Content: TextBlock content } button2)
			{
				button2.SetBinding(Control.ForegroundProperty, new Binding
				{
					Source = cell,
					Path = new PropertyPath("Foreground"),
					Mode = BindingMode.OneWay
				});
				content.SetBinding(TextBlock.ForegroundProperty, new Binding
				{
					Source = cell,
					Path = new PropertyPath("Foreground"),
					Mode = BindingMode.OneWay
				});
			}
			return frameworkElement;
		}
		TextBlock textBlock2 = new TextBlock
		{
			Text = Read(item),
			Margin = TextCellMargin,
			FontSize = UiTypography.Caption,
			VerticalAlignment = VerticalAlignment.Center,
			TextTrimming = TextTrimming.CharacterEllipsis,
			TextWrapping = ((!Wrap) ? TextWrapping.NoWrap : TextWrapping.Wrap),
			IsTextSelectionEnabled = false,
			Tag = ElementTag
		};
		if (IsRowHeader)
		{
			textBlock2.FontWeight = FontWeights.SemiBold;
			textBlock2.HorizontalAlignment = HorizontalAlignment.Center;
		}
		if (DisplayPath != null)
		{
			textBlock2.SetBinding(TextBlock.TextProperty, new Binding
			{
				Source = item,
				Path = new PropertyPath(DisplayPath),
				Mode = BindingMode.OneWay
			});
			textBlock2.SetBinding(ToolTipService.ToolTipProperty, new Binding
			{
				Source = item,
				Path = new PropertyPath(DisplayPath),
				Mode = BindingMode.OneWay
			});
		}
		else
		{
			ToolTipService.SetToolTip(textBlock2, Read(item));
		}
		return textBlock2;
	}

	public override FrameworkElement GenerateEditingElement(TableViewCell cell, object? item)
	{
		if (Choices != null)
		{
			return new ComboBox
			{
				DataContext = item,
				ItemsSource = Choices(item),
				SelectedItem = Choice?.Invoke(item),
				DisplayMemberPath = ChoiceDisplayMemberPath,
				Tag = ElementTag,
				MinHeight = 28.0,
				MinWidth = 0.0,
				Padding = new Thickness(5.0, 0.0, 5.0, 0.0),
				FontSize = UiTypography.Caption,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
		}
		var label = cell.Content as TextBlock;
		return new TextBox
		{
			DataContext = item,
			Text = Read(item),
			Tag = ElementTag,
			MaxLength = 1024,
			MinHeight = 0,
			MinWidth = 0,
			Margin = TextCellMargin,
			Height = label is { ActualHeight: > 0 } ? label.ActualHeight : double.NaN,
			Padding = new Thickness(0),
			BorderThickness = new Thickness(0),
			FontFamily = label?.FontFamily ?? cell.FontFamily,
			FontSize = label?.FontSize ?? UiTypography.Caption,
			FontWeight = label?.FontWeight ?? cell.FontWeight,
			TextAlignment = label?.TextAlignment ?? TextAlignment.Left,
			VerticalContentAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Center
		};
	}

	public override void RefreshElement(TableViewCell cell, object? item)
	{
		FrameworkElement frameworkElement = cell.Content as FrameworkElement;
		bool flag = (object)frameworkElement != null;
		if (flag)
		{
			bool flag2 = ((frameworkElement is TextBox || frameworkElement is ComboBox));
			flag = flag2;
		}
		if (flag)
		{
			(cell.TableView as DrawingTableView)?.Diagnostic?.Invoke($"refresh editor slot={cell.Slot} null={item == null} same={frameworkElement.DataContext == item}");
			if (item == null || frameworkElement.DataContext == item)
			{
				return;
			}
		}
		cell.Content = GenerateElement(cell, item);
	}

	public override object? GetCellContent(object? item)
	{
		if (item != null)
		{
			return Read(item);
		}
		return "";
	}

	public override object? GetClipboardContent(object? item)
	{
		return GetCellContent(item);
	}
}
