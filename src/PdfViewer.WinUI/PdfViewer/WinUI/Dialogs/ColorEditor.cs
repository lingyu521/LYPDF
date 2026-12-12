using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using Windows.UI;

namespace PdfViewer.WinUI.Dialogs;

public sealed class ColorEditor : StackPanel
{
	private bool _sync;

	private bool _ready;

	private readonly TextBox[] _channels = new TextBox[3];

	private readonly Slider[] _sliders = new Slider[3];

	private readonly TextBox _hex = new TextBox
	{
		Width = 108.0,
		MaxLength = 7,
		PlaceholderText = "#RRGGBB"
	};

	private readonly Border _swatch = new Border
	{
		Width = 38.0,
		Height = 30.0,
		CornerRadius = new CornerRadius(3.0)
	};

	private readonly TextBlock _error = new TextBlock
	{
		TextWrapping = TextWrapping.Wrap
	};

	private readonly AciColorGrid _aci = new AciColorGrid();

	private readonly StackPanel _rgbPanel = new StackPanel
	{
		Spacing = 6.0
	};

	private readonly RadioButton _indexed = new RadioButton
	{
		Content = UiText.L("索引颜色"),
		IsChecked = true
	};

	private readonly RadioButton _trueColor = new RadioButton
	{
		Content = UiText.L("真彩色")
	};

	private static readonly List<uint> Recent = new List<uint>();

	public static uint LastColor { get; private set; } = 4278190080u;

	public uint Value { get; private set; } = 4278190080u;

	public bool IsValid
	{
		get
		{
			if (TryRead(out var _))
			{
				if (_indexed.IsChecked == true)
				{
					return _aci.IsValid;
				}
				return true;
			}
			return false;
		}
	}

	internal string HexText => _hex.Text;

	internal AciColorGrid AciGrid => _aci;

	public event EventHandler? ValueChanged;

	public ColorEditor()
	{
		Spacing = 6.0;
		MinWidth = 432.0;
		string text = "ColorMode" + Guid.NewGuid().ToString("N");
		_indexed.GroupName = (_trueColor.GroupName = text);
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 20.0
		};
		stackPanel.Children.Add(_indexed);
		stackPanel.Children.Add(_trueColor);
		Children.Add(stackPanel);
		Children.Add(_aci);
		Children.Add(_rgbPanel);
		_rgbPanel.Visibility = Visibility.Collapsed;
		_swatch.Visibility = Visibility.Collapsed;
		_indexed.Checked += (object _, RoutedEventArgs _) =>
		{
			Mode();
		};
		_trueColor.Checked += (object _, RoutedEventArgs _) =>
		{
			Mode();
		};
		_aci.ColorChosen += (object? _, EventArgs _) =>
		{
			SetValue(_aci.Value);
		};
		_aci.ValidityChanged += (object? _, EventArgs _) =>
		{
			if (_ready)
			{
				ShowError();
				ValueChanged?.Invoke(this, EventArgs.Empty);
			}
		};
		if (Recent.Count > 0)
		{
			StackPanel stackPanel2 = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 5.0
			};
			stackPanel2.Children.Add(new TextBlock
			{
				FontSize = UiTypography.Compact,
				Text = UiText.L("最近"),
				VerticalAlignment = VerticalAlignment.Center
			});
			foreach (uint item in Recent)
			{
				stackPanel2.Children.Add(Swatch(item));
			}
			_rgbPanel.Children.Add(stackPanel2);
		}
		StackPanel stackPanel3 = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0
		};
		stackPanel3.Children.Add(_swatch);
		stackPanel3.Children.Add(new TextBlock
		{
			FontSize = UiTypography.Compact,
			Text = "HEX",
			VerticalAlignment = VerticalAlignment.Center
		});
		stackPanel3.Children.Add(_hex);
		Children.Add(stackPanel3);
		_hex.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			if (!_sync && _ready)
			{
				if (TryHex(_hex.Text, out var color))
				{
					SetValue(color, keepHex: true);
				}
				else
				{
					ShowError();
					ValueChanged?.Invoke(this, EventArgs.Empty);
				}
			}
		};
		for (int num = 0; num < 3; num++)
		{
			int channel = num;
			StackPanel stackPanel4 = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 8.0
			};
			stackPanel4.Children.Add(new TextBlock
			{
				FontSize = UiTypography.Compact,
				Text = (new string[3] { "R", "G", "B" })[num],
				Width = 18.0,
				VerticalAlignment = VerticalAlignment.Center
			});
			_sliders[num] = new Slider
			{
				Minimum = 0.0,
				Maximum = 255.0,
				StepFrequency = 1.0,
				Width = 170.0
			};
			_channels[num] = new TextBox
			{
				Width = 58.0,
				MaxLength = 3
			};
			stackPanel4.Children.Add(_sliders[num]);
			stackPanel4.Children.Add(_channels[num]);
			_rgbPanel.Children.Add(stackPanel4);
			_sliders[num].ValueChanged += (object _, RangeBaseValueChangedEventArgs _) =>
			{
				if (!_sync && _ready)
				{
					uint num2 = (uint)(16 - channel * 8);
					SetValue((Value & (uint)(~(255 << (int)num2))) | ((uint)Math.Round(_sliders[channel].Value) << (int)num2));
				}
			};
			_channels[num].TextChanged += (object _, TextChangedEventArgs _) =>
			{
				if (!_sync && _ready)
				{
					if (byte.TryParse(_channels[0].Text, out var result) && byte.TryParse(_channels[1].Text, out var result2) && byte.TryParse(_channels[2].Text, out var result3))
					{
						Value = (uint)(-16777216 | (result << 16) | (result2 << 8) | result3);
						_sync = true;
						try
						{
							_hex.Text = $"#{result:X2}{result2:X2}{result3:X2}";
							for (int i = 0; i < 3; i++)
							{
								_sliders[i].Value = (Value >> 16 - 8 * i) & 0xFF;
							}
						}
						finally
						{
							_sync = false;
						}
						UpdateSwatch();
					}
					ShowError();
					ValueChanged?.Invoke(this, EventArgs.Empty);
				}
			};
		}
		Children.Add(_error);
		_ready = true;
		SetValue(Value);
		void Mode()
		{
			_aci.Visibility = ((_indexed.IsChecked != true) ? Visibility.Collapsed : Visibility.Visible);
			_rgbPanel.Visibility = ((_trueColor.IsChecked != true) ? Visibility.Collapsed : Visibility.Visible);
			_swatch.Visibility = ((_trueColor.IsChecked != true) ? Visibility.Collapsed : Visibility.Visible);
			ShowError();
			ValueChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private Button Swatch(uint color)
	{
		Button button = new Button
		{
			Width = 30.0,
			Height = 28.0,
			Padding = new Thickness(2.0),
			Content = new Border
			{
				Width = 22.0,
				Height = 18.0,
				Background = Brush(color)
			}
		};
		ToolTipService.SetToolTip(button, $"#{color & 0xFFFFFF:X6}");
		button.Click += (object _, RoutedEventArgs _) =>
		{
			SetValue(color);
		};
		return button;
	}

	private static SolidColorBrush Brush(uint c)
	{
		return new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
	}

	private void UpdateSwatch()
	{
		_swatch.Background = Brush(Value);
		_aci.SetColor(Value);
	}

	public void SetValue(uint color, bool keepHex = false)
	{
		Value = 0xFF000000u | (color & 0xFFFFFF);
		_sync = true;
		try
		{
			for (int i = 0; i < 3; i++)
			{
				byte b = (byte)(Value >> 16 - 8 * i);
				_channels[i].Text = b.ToString();
				_sliders[i].Value = (int)b;
			}
			if (!keepHex)
			{
				_hex.Text = $"#{Value & 0xFFFFFF:X6}";
			}
		}
		finally
		{
			_sync = false;
		}
		UpdateSwatch();
		ShowError();
		ValueChanged?.Invoke(this, EventArgs.Empty);
	}

	public static bool TryHex(string text, out uint color)
	{
		string text2 = text.Trim().TrimStart('#');
		color = 0u;
		if (text2.Length != 6 || !uint.TryParse(text2, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result))
		{
			return false;
		}
		color = 0xFF000000u | result;
		return true;
	}

	private bool TryRead(out uint color)
	{
		color = 0u;
		if (byte.TryParse(_channels[0]?.Text, out var result) && byte.TryParse(_channels[1]?.Text, out var result2) && byte.TryParse(_channels[2]?.Text, out var result3) && TryHex(_hex.Text, out color))
		{
			return color == (uint)(-16777216 | (result << 16) | (result2 << 8) | result3);
		}
		return false;
	}

	public bool TryCommit()
	{
		if (_indexed.IsChecked == true && !_aci.TryCommit())
		{
			return false;
		}
		if (!byte.TryParse(_channels[0].Text, out var result) || !byte.TryParse(_channels[1].Text, out var result2) || !byte.TryParse(_channels[2].Text, out var result3) || !TryHex(_hex.Text, out var color))
		{
			return false;
		}
		uint num = (uint)(-16777216 | (result << 16) | (result2 << 8) | result3);
		if (num == color)
		{
			if (Value != num)
			{
				SetValue(num);
			}
			return true;
		}
		if (color == Value)
		{
			SetValue(num);
			return true;
		}
		if (num == Value)
		{
			SetValue(color);
			return true;
		}
		return false;
	}

	private void ShowError()
	{
		TextBlock error = _error;
		string text;
		if (IsValid)
		{
			text = "";
		}
		else
		{
			text = ((_indexed.IsChecked == true && !_aci.IsValid) ? UiText.L("请输入 1–255 的 ACI 颜色编号。") : UiText.L("请输入 0–255 的 RGB 和六位 HEX 颜色。"));
		}
		error.Text = text;
	}

	public void Remember()
	{
		if (IsValid)
		{
			LastColor = Value;
			Recent.Remove(Value);
			Recent.Insert(0, Value);
			if (Recent.Count > 8)
			{
				Recent.RemoveAt(8);
			}
		}
	}

	internal string ChannelText(int index)
	{
		return _channels[index].Text;
	}

	internal double SliderValue(int index)
	{
		return _sliders[index].Value;
	}

	internal void SetSlider(int index, double value)
	{
		_sliders[index].Value = value;
	}

	internal void SetTextInputs(string r, string g, string b)
	{
		_channels[0].Text = r;
		_channels[1].Text = g;
		_channels[2].Text = b;
	}

	internal void SetHex(string hex)
	{
		_hex.Text = hex;
	}

	internal void SelectAci(int index)
	{
		_aci.SelectIndex(index);
	}

	internal void SelectTrueColor(bool trueColor)
	{
		if (trueColor)
		{
			_trueColor.IsChecked = true;
		}
		else
		{
			_indexed.IsChecked = true;
		}
	}

	internal static Style FlyoutStyle()
	{
		return new Style
		{
			TargetType = typeof(FlyoutPresenter),
			Setters = 
			{
				(SetterBase)new Setter(FrameworkElement.MaxWidthProperty, 540.0),
				(SetterBase)new Setter(FrameworkElement.MaxHeightProperty, 600.0)
			}
		};
	}
}
