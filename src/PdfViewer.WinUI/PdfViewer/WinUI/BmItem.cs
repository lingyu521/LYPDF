using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using Windows.UI;
using Windows.UI.Text;

namespace PdfViewer.WinUI;

public sealed class BmItem : INotifyPropertyChanged
{
	private OutlineItem _data = new OutlineItem();

	private bool _isEditing;

	private string _editingTitle = "";

	private Thickness _indent;

	public string Title
	{
		get
		{
			return _data.Title;
		}
		set
		{
			if (!(_data.Title == value))
			{
				_data.Title = value;
				Notify("Title");
			}
		}
	}

	public int Page
	{
		get
		{
			return _data.Page;
		}
		set
		{
			if (_data.Page != value)
			{
				_data.Page = value;
				Notify("PageText");
			}
		}
	}

	public BookmarkDestination? Destination => _data.Destination;

	public string ActionType => _data.ActionType;

	public bool IsOpen
	{
		get
		{
			return _data.IsOpen;
		}
		set
		{
			if (_data.IsOpen != value)
			{
				_data.IsOpen = value;
				Notify("IsOpen");
				Notify("ExpandGlyph");
			}
		}
	}

	public string ExpandGlyph
	{
		get
		{
			if (Children.Count != 0)
			{
				if (!IsOpen)
				{
					return "▸";
				}
				return "▾";
			}
			return "";
		}
	}

	public FontWeight TitleWeight
	{
		get
		{
			if ((_data.StyleFlags & 2) == 0)
			{
				return FontWeights.Normal;
			}
			return FontWeights.Bold;
		}
	}

	public FontStyle TitleStyle
	{
		get
		{
			if ((_data.StyleFlags & 1) == 0)
			{
				return FontStyle.Normal;
			}
			return FontStyle.Italic;
		}
	}

	public Brush? TitleBrush
	{
		get
		{
			float[] color = _data.Color;
			if (color == null || color.Length != 3)
			{
				return null;
			}
			return new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)Math.Clamp((int)Math.Round(color[0] * 255f), 0, 255), (byte)Math.Clamp((int)Math.Round(color[1] * 255f), 0, 255), (byte)Math.Clamp((int)Math.Round(color[2] * 255f), 0, 255)));
		}
	}

	private bool HasDisplayColor
	{
		get
		{
			float[] color = _data.Color;
			if (color != null && color.Length == 3 && color.Max() > 0.05f)
			{
				return color.Min() < 0.95f;
			}
			return false;
		}
	}

	public Visibility DefaultTitleVisibility
	{
		get
		{
			if (!HasDisplayColor && !IsEditing)
			{
				return Visibility.Visible;
			}
			return Visibility.Collapsed;
		}
	}

	public Visibility ColoredTitleVisibility
	{
		get
		{
			if (!HasDisplayColor || IsEditing)
			{
				return Visibility.Collapsed;
			}
			return Visibility.Visible;
		}
	}

	public bool IsEditing
	{
		get
		{
			return _isEditing;
		}
		set
		{
			if (_isEditing != value)
			{
				_isEditing = value;
				Notify("EditorVisibility");
				Notify("DefaultTitleVisibility");
				Notify("ColoredTitleVisibility");
			}
		}
	}

	public string EditingTitle
	{
		get
		{
			return _editingTitle;
		}
		set
		{
			if (!(_editingTitle == value))
			{
				_editingTitle = value;
				Notify("EditingTitle");
			}
		}
	}

	public Visibility EditorVisibility
	{
		get
		{
			if (!IsEditing)
			{
				return Visibility.Collapsed;
			}
			return Visibility.Visible;
		}
	}

	public List<BmItem> Children { get; set; } = new List<BmItem>();

	public Thickness Indent
	{
		get
		{
			return _indent;
		}
		set
		{
			if (!_indent.Equals(value))
			{
				_indent = value;
				Notify("Indent");
			}
		}
	}

	public string PageText
	{
		get
		{
			if (Page >= 0)
			{
				return UiText.LF($"第 {Page + 1} 页");
			}
			if (!string.IsNullOrEmpty(ActionType))
			{
				return UiText.LF($"（{ActionType} 动作）");
			}
			return UiText.L("（无目标页）");
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	private void Notify(string name)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}

	public void RefreshBranch()
	{
		Notify("ExpandGlyph");
	}

	public void SetLocalView(int page, double x, double y, double zoom)
	{
		_data = BookmarkLocalView.Set(_data, page, x, y, zoom);
		Notify("PageText");
	}

	public OutlineItem ToOutlineItem()
	{
		OutlineItem outlineItem = _data.Clone();
		outlineItem.Children = Children.Select((BmItem c) => c.ToOutlineItem()).ToList();
		return outlineItem;
	}

	public static BmItem FromPdf(PdfDocument.PdfBookmark b)
	{
		return FromOutline(b);
	}

	public static BmItem FromOutline(OutlineItem b)
	{
		OutlineItem outlineItem = b.Clone();
		outlineItem.Children.Clear();
		return new BmItem
		{
			_data = outlineItem,
			Children = b.Children.Select(FromOutline).ToList()
		};
	}
}
