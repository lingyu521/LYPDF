using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.System;
using Windows.UI;

namespace PdfViewer.WinUI.Dialogs;

public sealed class AciColorGrid : StackPanel
{
	private readonly Grid _matrix = new Grid
	{
		Width = 432.0,
		Height = 204.0,
		HorizontalAlignment = HorizontalAlignment.Left
	};

	private readonly TextBox _index = new TextBox
	{
		Width = 80.0,
		PlaceholderText = "1–255",
		MaxLength = 3
	};

	private readonly TextBlock _details = new TextBlock
	{
		FontSize = UiTypography.Caption,
		VerticalAlignment = VerticalAlignment.Center,
		TextWrapping = TextWrapping.Wrap
	};

	private readonly Border _preview = new Border
	{
		Width = 38.0,
		Height = 32.0,
		BorderBrush = new SolidColorBrush(Colors.Gray),
		BorderThickness = new Thickness(1.0)
	};

	private readonly Dictionary<int, (Button Button, int Row, int Col)> _cells = new Dictionary<int, (Button, int, int)>();

	private bool _sync;

	private bool _dirty;

	private string _displayText = "";

	private string? _processedText;

	public uint Value { get; private set; } = 4278190080u;

	public int? SelectedIndex { get; private set; }

	public bool IsValid
	{
		get
		{
			if (!_dirty)
			{
				return _index.Text == _displayText;
			}
			return false;
		}
	}

	internal IReadOnlyDictionary<int, (Button Button, int Row, int Col)> PaletteCells => _cells;

	internal string IndexText => _index.Text;

	public event EventHandler? ColorChosen;

	public event EventHandler? ValidityChanged;

	public AciColorGrid()
	{
		Spacing = 8.0;
		Children.Add(new TextBlock
		{
			Text = UiText.L("ACI 索引颜色 · 1–255"),
			FontSize = UiTypography.Compact
		});
		for (int i = 0; i < 24; i++)
		{
			_matrix.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
		}
		for (int j = 0; j < 14; j++)
		{
			RowDefinitionCollection rowDefinitions = _matrix.RowDefinitions;
			RowDefinition rowDefinition = new RowDefinition();
			RowDefinition rowDefinition2 = rowDefinition;
			bool flag = ((j == 5 || j == 11));
			rowDefinition2.Height = new GridLength(flag ? 8 : ((j >= 12) ? 24 : 14), GridUnitType.Star);
			rowDefinitions.Add(rowDefinition);
		}
		Style style = (Style)XamlReader.Load("<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Button\">\n <Setter Property=\"MinWidth\" Value=\"0\"/><Setter Property=\"MinHeight\" Value=\"0\"/><Setter Property=\"Padding\" Value=\"0\"/>\n <Setter Property=\"HorizontalAlignment\" Value=\"Stretch\"/><Setter Property=\"VerticalAlignment\" Value=\"Stretch\"/>\n <Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"Button\"><Border Background=\"{TemplateBinding Background}\" BorderBrush=\"{TemplateBinding BorderBrush}\" BorderThickness=\"{TemplateBinding BorderThickness}\"><ContentPresenter Content=\"{TemplateBinding Content}\" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"/></Border></ControlTemplate></Setter.Value></Setter>\n</Style>");
		foreach (var item3 in AciPalette.Cells())
		{
			int index = item3.Index;
			int item = item3.Row;
			int item2 = item3.Column;
			uint rgb = AciPalette.GetRgb(index);
			Button button = new Button
			{
				Style = style,
				Background = Brush(rgb),
				BorderBrush = Brush(16777215u),
				BorderThickness = new Thickness(0.5),
				Tag = index,
				IsTabStop = false
			};
			string value = $"ACI {index} · #{rgb:X6} · RGB {rgb >> 16}, {(rgb >> 8) & 0xFF}, {rgb & 0xFF}";
			ToolTipService.SetToolTip(button, value);
			AutomationProperties.SetName(button, value);
			button.Click += (object _, RoutedEventArgs _) =>
			{
				SelectIndex(index);
			};
			button.PointerEntered += (object _, PointerRoutedEventArgs _) =>
			{
				Describe(0xFF000000u | rgb, index);
			};
			button.PointerExited += (object _, PointerRoutedEventArgs _) =>
			{
				Describe(Value, SelectedIndex);
			};
			button.KeyDown += (object _, KeyRoutedEventArgs e) =>
			{
				Move(index, e);
			};
			Grid.SetRow(button, item);
			Grid.SetColumn(button, item2);
			_matrix.Children.Add(button);
			_cells.Add(index, (button, item, item2));
		}
		Children.Add(_matrix);
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("颜色编号"),
			FontSize = UiTypography.Compact,
			VerticalAlignment = VerticalAlignment.Center
		});
		stackPanel.Children.Add(_index);
		stackPanel.Children.Add(_preview);
		stackPanel.Children.Add(_details);
		Children.Add(stackPanel);
		_index.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			ProcessIndexText();
		};
		Children.Add(new TextBlock
		{
			Text = UiText.L("ACI 7 = 纸面黑色；255 = 白色。"),
			FontSize = UiTypography.Caption,
			Opacity = 0.7
		});
		SetColor(Value);
	}

	private static SolidColorBrush Brush(uint c)
	{
		return new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
	}

	public void SelectIndex(int index)
	{
		if (!AciPalette.TryGetRgb(index, out var rgb))
		{
			throw new ArgumentOutOfRangeException("index");
		}
		SetColor(0xFF000000u | rgb, index);
		ColorChosen?.Invoke(this, EventArgs.Empty);
	}

	public void SetColor(uint color, int? index = null)
	{
		color = 0xFF000000u | (color & 0xFFFFFF);
		int? num = SelectedIndex;
		int? num3 = index ?? (num is int selected && AciPalette.GetRgb(selected) == (color & 0xFFFFFF)
			? selected : AciPalette.FindIndex(color));
		if (num.HasValue)
		{
			int valueOrDefault2 = num.GetValueOrDefault();
			_cells[valueOrDefault2].Button.Content = null;
			_cells[valueOrDefault2].Button.BorderThickness = new Thickness(0.5);
			_cells[valueOrDefault2].Button.BorderBrush = Brush(16777215u);
			_cells[valueOrDefault2].Button.IsTabStop = false;
		}
		else
		{
			_cells[7].Button.IsTabStop = false;
		}
		Value = color;
		SelectedIndex = num3;
		_dirty = false;
		_sync = true;
		try
		{
			_displayText = num3?.ToString() ?? "";
			if (_index.Text != _displayText)
			{
				_index.Text = _displayText;
			}
		}
		finally
		{
			_sync = false;
		}
		if (num3.HasValue)
		{
			int valueOrDefault3 = num3.GetValueOrDefault();
			Button item = _cells[valueOrDefault3].Button;
			item.BorderThickness = new Thickness(1.0);
			item.BorderBrush = Brush(0u);
			item.Content = new Border
			{
				BorderBrush = Brush(16777215u),
				BorderThickness = new Thickness(1.0)
			};
			item.IsTabStop = true;
		}
		else
		{
			_cells[7].Button.IsTabStop = true;
		}
		Describe(color, num3);
	}

	private void Describe(uint color, int? index)
	{
		_preview.Background = Brush(color);
		string description = index is int aci ? $"ACI {aci}" : UiText.L("真彩色");
		_details.Text = $"{description}\nRGB {(color >> 16) & 0xFF}, {(color >> 8) & 0xFF}, {color & 0xFF}";
	}

	private void Move(int index, KeyRoutedEventArgs e)
	{
		(Button, int, int) tuple = _cells[index];
		int row = tuple.Item2;
		int col = tuple.Item3;
		switch (e.Key)
		{
		default:
			return;
		case VirtualKey.Left:
			col--;
			break;
		case VirtualKey.Right:
			col++;
			break;
		case VirtualKey.Up:
			row -= ((row != 6 && row != 12) ? 1 : 2);
			break;
		case VirtualKey.Down:
			row += ((row != 4 && row != 10) ? 1 : 2);
			break;
		}
		KeyValuePair<int, (Button, int, int)>[] array = (from c in _cells
			where c.Value.Row == row
			orderby Math.Abs(c.Value.Col - col)
			select c).ToArray();
		if (array.Length != 0 && col >= 0 && col < 24)
		{
			int key = array[0].Key;
			SelectIndex(key);
			_cells[key].Button.Focus(FocusState.Keyboard);
		}
		e.Handled = true;
	}

	private void ProcessIndexText()
	{
		if (!_sync && !(_index.Text == _displayText) && (!_dirty || !(_index.Text == _processedText)))
		{
			_processedText = _index.Text;
			_dirty = true;
			if (int.TryParse(_index.Text, out var result) && result >= 1 && result <= 255)
			{
				SelectIndex(result);
			}
			ValidityChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	internal bool TryCommit()
	{
		ProcessIndexText();
		return IsValid;
	}

	internal void SetIndexText(string text)
	{
		_index.Text = text;
		ProcessIndexText();
	}
}
