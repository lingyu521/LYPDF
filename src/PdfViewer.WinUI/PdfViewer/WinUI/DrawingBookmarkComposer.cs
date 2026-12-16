using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

internal sealed class DrawingBookmarkComposer : StackPanel
{
	private static readonly string[] DefaultFilenameFields =
		[DrawingFolderNameOptions.Discipline, "drawingNumber", "revision", "drawingTitle"];

	private sealed record Separator(string Label, string Value);

	private readonly TextBox _format;

	private readonly ToolbarFlowPanel _available = new ToolbarFlowPanel
	{
		Spacing = 4.0
	};

	private readonly ToolbarFlowPanel _selected = new ToolbarFlowPanel
	{
		Spacing = 4.0
	};

	private readonly ComboBox _separator;

	private TextBlock? _preview;

	private readonly TextBlock _mode = new TextBlock
	{
		TextWrapping = TextWrapping.Wrap,
		FontSize = UiTypography.Caption
	};

	private List<(string Key, string Name)> _fields = new List<(string, string)>();

	private List<string> _parts = new List<string>();

	private int _index = -1;

	private bool _changing;

	private bool _simple = true;

	private readonly bool _filenameMode;

	private bool _enabled = true;

	private string _filenameSeparator = DrawingBookmarkFormat.DefaultSeparator;

	private readonly UiThemePalette _palette;
	private readonly SolidColorBrush _unfilled = new(Microsoft.UI.Colors.Transparent);
	private readonly List<(string Key, string Name, Button Button, TextBlock Icon)> _fieldButtons = [];

	private readonly ToolbarFlowPanel _tools;

	private readonly Button _left;

	private readonly Button _right;

	private readonly Button _delete;

	internal TextBox FormatEditor => _format;

	internal IReadOnlyList<string> SelectedFields => _parts.ToArray();

	internal string SelectedSeparator => SeparatorValue();

	public event Action? FormatChanged;

	internal void SetNameExample(string? name)
	{
		if (_preview != null)
			_preview.Text = UiText.L("名称示例：") + (name ?? "—");
	}

	internal void UseHighlightedPreview(FrameworkElement owner)
	{
		_mode.Visibility = Visibility.Collapsed;
		Border border = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource DrawingNamePreviewBg}' CornerRadius='3' Padding='8,6' Tag='drawingNamePreviewSurface'><TextBlock Foreground='{ThemeResource DrawingNamePreviewFg}' FontSize='12' TextWrapping='Wrap' Tag='drawingNamePreview'/></Border>", owner);
		_preview = (TextBlock)border.Child;
		Children.Add(border);
		SetNameExample(null);
	}

	internal void SetEnabled(bool enabled)
	{
		_enabled = enabled;
		foreach (Control item in _tools.Children.OfType<Control>())
		{
			item.IsEnabled = enabled;
		}
		Render();
	}

	public DrawingBookmarkComposer(FrameworkElement owner, TextBox format, bool compact = false, bool simpleOnly = false, bool filenameMode = false, string? title = null)
	{
		_palette = UiThemePalette.For(owner);
		_format = format;
		_filenameMode = filenameMode;
		Spacing = 5.0;
		Tag = "drawingBookmarkComposer";
		_separator = (filenameMode ? new DrawingRenameSeparator
		{
			MinWidth = 100.0,
			Width = 110.0,
			IsEditable = true,
			IsTextSearchEnabled = false,
			Tag = "drawingNameSeparator"
		} : new ComboBox
		{
			MinWidth = 100.0,
			DisplayMemberPath = "Label",
			Tag = "drawingNameSeparator"
		});
		Children.Add(new TextBlock
		{
			Text = UiText.L(title ?? (filenameMode ? "文件名称组合" : "书签名称组合")),
			FontSize = UiTypography.Compact
		});
		Children.Add(_available);
		// Keep the field bank distinct from the editable sequence, including in high contrast.
		_selected.Margin = new Thickness(0, 3, 0, 0);
		Children.Add(_selected);
		ToolbarFlowPanel toolbarFlowPanel = (_tools = new ToolbarFlowPanel
		{
			Spacing = 5.0
		});
		toolbarFlowPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("分隔符"),
			VerticalAlignment = VerticalAlignment.Center,
			FontSize = UiTypography.Compact
		});
		toolbarFlowPanel.Children.Add(_separator);
		_left = Command(UiText.L("左移"), "drawingPartLeft");
		_right = Command(UiText.L("右移"), "drawingPartRight");
		_delete = Command(UiText.L("移除"), "drawingPartRemove");
		Button button = Command(UiText.L("清空"), "drawingPartsClear");
		Button[] array = new Button[4] { _left, _right, _delete, button };
		foreach (Button item in array)
		{
			toolbarFlowPanel.Children.Add(item);
		}
		if (simpleOnly)
		{
			Button button2 = Command(UiText.L("默认组合"), "drawingPartsDefault");
			button2.Click += (object _, RoutedEventArgs _) =>
			{
				UseDefault();
			};
			toolbarFlowPanel.Children.Add(button2);
		}
		_left.Click += (object _, RoutedEventArgs _) =>
		{
			Move(-1);
		};
		_right.Click += (object _, RoutedEventArgs _) =>
		{
			Move(1);
		};
		_delete.Click += (object _, RoutedEventArgs _) =>
		{
			if (_index >= 0 && _index < _parts.Count)
			{
				_parts.RemoveAt(_index);
				_index = Math.Min(_index, _parts.Count - 1);
				Write();
			}
		};
		button.Click += (object _, RoutedEventArgs _) =>
		{
			_parts.Clear();
			_index = -1;
			_simple = true;
			Write();
		};
		Children.Add(toolbarFlowPanel);
		if (!compact)
		{
			Children.Add(_mode);
		}
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 4.0
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("日常请点击字段组合；需要固定前后缀时，可在此手动编辑占位符。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		_format.Header = null;
		_format.Tag = "drawingBookmarkFormat";
		stackPanel.Children.Add(_format);
		if (!simpleOnly)
		{
			if (compact)
			{
				Button button3 = Command(UiText.L("高级格式"), "drawingFormatAdvanced");
				button3.Flyout = new Flyout
				{
					Content = stackPanel
				};
				stackPanel.Width = 360.0;
				Children.Add(button3);
			}
			else
			{
				Children.Add(new Expander
				{
					Header = UiText.L("高级格式"),
					Content = stackPanel,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					HorizontalContentAlignment = HorizontalAlignment.Stretch,
					Tag = "drawingFormatAdvanced"
				});
			}
		}
		else
		{
			stackPanel.Children.Remove(_format);
			_format.Visibility = Visibility.Collapsed;
			_format.IsTabStop = false;
		}
		_separator.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			if (!_changing && _simple)
			{
				if (_filenameMode && _separator.SelectedItem is ComboBoxItem comboBoxItem)
				{
					_filenameSeparator = (string)comboBoxItem.Tag;
					_changing = true;
					try
					{
						_separator.Text = (string)comboBoxItem.Content;
					}
					finally
					{
						_changing = false;
					}
				}
				Write();
			}
		};
		if (filenameMode)
		{
			_separator.RegisterPropertyChangedCallback(ComboBox.TextProperty, (DependencyObject _, DependencyProperty _) =>
			{
				if (!_changing)
				{
					string text = _separator.Text ?? "";
					if (_separator.SelectedItem is ComboBoxItem comboBoxItem && object.Equals(comboBoxItem.Content, text))
					{
						text = (string)comboBoxItem.Tag;
					}
					if (text.Length > 16)
					{
						text = text.Substring(0, 16);
					}
					if (!(text == _filenameSeparator))
					{
						_filenameSeparator = text;
						Write();
					}
				}
			});
			_parts = DefaultFilenameFields.ToList();
			SelectFilenameSeparator();
			Render();
			return;
		}
		_format.RegisterPropertyChangedCallback(TextBox.TextProperty, (DependencyObject _, DependencyProperty _) =>
		{
			if (!_changing)
			{
				Read();
			}
		});
		Read();
	}

	private static Button Command(string title, string tag)
	{
		return new Button
		{
			Content = title,
			Tag = tag,
			Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
			FontSize = UiTypography.Compact
		};
	}

	public void UseDefault()
	{
		string[] array = _filenameMode ? DefaultFilenameFields :
			new[] { "drawingNumber", "revision", "drawingTitle" }.Where(key => _fields.Any(field => field.Key == key)).ToArray();
		if (array.Length == 0)
		{
			array = ["page"];
		}
		if (_filenameMode)
		{
			_parts = array.ToList();
			_index = -1;
			_filenameSeparator = DrawingBookmarkFormat.DefaultSeparator;
			SelectFilenameSeparator();
			Write();
		}
		else
		{
			_index = -1;
			string format = DrawingBookmarkFormat.Compose(array, DrawingBookmarkFormat.DefaultSeparator);
			// With only one field, the format has no separator to trigger the text callback.
			if (_format.Text == format) Read();
			else _format.Text = format;
		}
	}

	public void SetFields(IEnumerable<(string Key, string Name)> fields)
	{
		_fields = fields.ToList();
		_available.Children.Clear();
		_fieldButtons.Clear();
		IEnumerable<(string Key, string Name)> choices = _fields;
		if (!_filenameMode) choices = choices.Append(("page", UiText.L("页码")));
		foreach (var field in choices)
		{
			var button = Command("", "drawingAddToken:" + field.Key);
			// Reserve the same width for both glyphs so changing membership never reflows the rows.
			var icon = new TextBlock { Width = 15, TextAlignment = TextAlignment.Center,
				FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = UiTypography.Body, VerticalAlignment = VerticalAlignment.Center };
			button.Content = new StackPanel
			{
				Orientation = Orientation.Horizontal, Spacing = 4,
				Children = { icon, new TextBlock { Text = field.Name, FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center } }
			};
			AutomationProperties.SetName(button, field.Name);
			button.CornerRadius = new CornerRadius(4);
			button.Resources["ButtonBackgroundPointerOver"] = _palette.Brush("DrawingFieldAddHover");
			button.Resources["ButtonBackgroundPressed"] = _palette.Brush("DrawingFieldAddPressed");
			button.Resources["ButtonForegroundPointerOver"] = button.Resources["ButtonForegroundPressed"] = _palette.Brush("DrawingFieldAddFg");
			button.Resources["ButtonBorderBrushPointerOver"] = button.Resources["ButtonBorderBrushPressed"] = _palette.Brush("DrawingFieldAddBorder");
			if (!_filenameMode && field.Key == "page")
			{
				// Page can occur only once. A disabled add command must still show membership.
				button.Resources["ButtonBackgroundDisabled"] = _palette.Brush("DrawingFieldAddBg");
				button.Resources["ButtonForegroundDisabled"] = _palette.Brush("DrawingFieldAddFg");
				button.Resources["ButtonBorderBrushDisabled"] = _palette.Brush("DrawingFieldAddBorder");
			}
			_fieldButtons.Add((field.Key, field.Name, button, icon));
			button.Click += (object _, RoutedEventArgs _) =>
			{
				if (!_simple)
				{
					TextBox format = _format;
					format.Text = format.Text + SeparatorValue() + "{" + field.Key + "}";
					return;
				}
				bool isPageField = field.Key == "page";
				if (_filenameMode ? _parts.Count >= 32 :
					_parts.Count >= 33 || (isPageField ? _parts.Contains("page") : _parts.Count(part => part != "page") >= 32))
				{
					return;
				}
				_parts.Add(field.Key);
				_index = _parts.Count - 1;
				Write();
			};
			_available.Children.Add(button);
		}
		Render();
	}

	public void RemoveField(string key)
	{
		if (_simple)
		{
			_parts.RemoveAll((string p) => p == key);
			_index = Math.Min(_index, _parts.Count - 1);
			Write();
		}
		else
		{
			_format.Text = _format.Text.Replace("{" + key + "}", "");
		}
	}

	private string Label(string key)
	{
		string text;
		if (!(key == "page"))
		{
			text = _fields.FirstOrDefault(((string Key, string Name) f) => f.Key == key).Name;
			if (text == null)
			{
				return key;
			}
		}
		else
		{
			text = UiText.L("页码");
		}
		return text;
	}

	private string SeparatorValue()
	{
		string text;
		if (!_filenameMode)
		{
			text = (_separator.SelectedItem as Separator)?.Value;
			if (text == null)
			{
				return DrawingBookmarkFormat.DefaultSeparator;
			}
		}
		else
		{
			text = _filenameSeparator;
		}
		return text;
	}

	private void SelectFilenameSeparator()
	{
		_changing = true;
		try
		{
			ComboBoxItem[] array = new string[5] { "-", "_", " ", ".", "" }.Select((string value) => new ComboBoxItem
			{
				Content = ((value == " ") ? UiText.L("空格") : ((value.Length == 0) ? UiText.L("无分隔符") : value)),
				Tag = value
			}).ToArray();
			_separator.ItemsSource = array;
			_separator.SelectedItem = array.FirstOrDefault((ComboBoxItem item) => object.Equals(item.Tag, _filenameSeparator));
			_separator.Text = ((_separator.SelectedItem is ComboBoxItem comboBoxItem) ? ((string)comboBoxItem.Content) : _filenameSeparator);
		}
		finally
		{
			_changing = false;
		}
	}

	private void Read()
	{
		_changing = true;
		try
		{
			_simple = DrawingBookmarkFormat.TryDecompose(_format.Text, out string[] keys, out string separator);
			_parts = keys.ToList();
			_index = Math.Min(_index, _parts.Count - 1);
			List<Separator> list = new List<Separator>
			{
				new Separator(UiText.L("长横线"), " — "),
				new Separator(UiText.L("空格"), " "),
				new Separator(UiText.L("下划线"), "_"),
				new Separator(UiText.L("短横线"), "-"),
				new Separator(UiText.L("无分隔符"), "")
			};
			if (!list.Any((Separator s) => s.Value == separator))
			{
				list.Add(new Separator(UiText.L("自定义"), separator));
			}
			_separator.ItemsSource = list;
			_separator.SelectedItem = list.First((Separator s) => s.Value == separator);
		}
		finally
		{
			_changing = false;
		}
		Render();
		FormatChanged?.Invoke();
	}

	private void Write()
	{
		if (_filenameMode)
		{
			Render();
			FormatChanged?.Invoke();
			return;
		}
		try
		{
			string text = DrawingBookmarkFormat.Compose(_parts, SeparatorValue());
			_changing = true;
			if (_format.Text != text)
			{
				_format.Text = text;
			}
			_simple = true;
		}
		catch (ArgumentException)
		{
			Read();
			return;
		}
		finally
		{
			_changing = false;
		}
		Render();
		FormatChanged?.Invoke();
	}

	private void Move(int direction)
	{
		int num = _index + direction;
		if (_index >= 0 && num >= 0 && num < _parts.Count)
		{
			List<string> parts = _parts;
			int index = _index;
			List<string> parts2 = _parts;
			int index2 = num;
			string value = _parts[num];
			string value2 = _parts[_index];
			parts[index] = value;
			parts2[index2] = value2;
			_index = num;
			Write();
		}
	}

	private void Render()
	{
		// Reuse slots so clicking a field keeps its focus and keyboard navigation stays stable.
		while (_selected.Children.Count > _parts.Count)
			_selected.Children.RemoveAt(_selected.Children.Count - 1);
		int fieldCount = _parts.Count(key => key != "page");
		foreach (var (key, name, button, icon) in _fieldButtons)
		{
			int count = _parts.Count(part => part == key);
			bool added = count != 0;
			bool page = !_filenameMode && key == "page";
			bool canAdd = _filenameMode ? _parts.Count < 32 :
				!_simple || (_parts.Count < 33 && (page ? !added : fieldCount < 32));
			button.Background = added ? _palette.Brush("DrawingFieldAddBg") : _unfilled;
			button.Foreground = _palette.Brush(added ? "DrawingFieldAddFg" : "PanelFg");
			if (added) button.BorderBrush = _palette.Brush("DrawingFieldAddBorder");
			else button.ClearValue(Control.BorderBrushProperty);
			icon.Text = added ? "✓" : "＋";
			button.IsEnabled = _enabled && canAdd;
			bool english = UiText.CurrentLanguage == "en-US";
			string status = !added ? (english ? "Add field" : "添加字段") :
				canAdd ? (english ? $"Added {count} · Click to add again" : $"已添加 {count} 次，点击可继续添加") :
				(english ? "Already added" : "已添加");
			AutomationProperties.SetItemStatus(button, status);
			ToolTipService.SetToolTip(button, name + " · " + status);
		}
		for (int num = 0; num < _parts.Count; num++)
		{
			if (num == _selected.Children.Count)
			{
				int index = num;
				var slot = new ToggleButton
				{
					Padding = new Thickness(10, 3, 10, 3),
					FontSize = UiTypography.Compact,
					Tag = "drawingPart:" + index
				};
				slot.Click += (_, _) =>
				{
					_index = index;
					Render();
				};
				_selected.Children.Add(slot);
			}
			var part = (ToggleButton)_selected.Children[num];
			part.Content = Label(_parts[num]);
			part.IsChecked = num == _index;
			part.IsEnabled = _enabled;
		}
		_separator.IsEnabled = _enabled && _simple;
		_left.IsEnabled = _enabled && _simple && _index > 0;
		_right.IsEnabled = _enabled && _simple && _index >= 0 && _index < _parts.Count - 1;
		_delete.IsEnabled = _enabled && _simple && _index >= 0;
		_mode.Text = (_simple ? UiText.L("点击上方字段添加；选中组合项后可移动或移除。") : UiText.L("已保留原有复杂格式，可展开高级格式修改或清空后重新组合。"));
	}
}
