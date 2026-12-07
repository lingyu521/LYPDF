using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;

namespace PdfViewer.WinUI.Dialogs;

internal sealed class InsertPagesDialog
{
	private readonly int _docPageCount;

	private readonly int _currentPage;

	private readonly bool _newDocument;

	private FrameworkElement? _owner;

	private ComboBox _presetBox;

	private ComboBox _beforeAfterBox;

	private TextBox _pageBox;

	private TextBox _countBox;

	private RadioButton _portrait;

	private TextBlock _preview;

	private TextBlock _err;

	public int TargetPage { get; private set; }

	public bool InsertAfter { get; private set; }

	public int PageCount { get; private set; } = 1;

	public PageSizePreset Preset { get; private set; } = PageSizePresets.Find("A4");

	public PageOrientation Orientation { get; private set; }

	private InsertPagesDialog(int currentPage, int docPageCount, bool newDocument = false)
	{
		_currentPage = currentPage;
		_docPageCount = docPageCount;
		_newDocument = newDocument;
	}

	public static async Task<InsertPagesDialog?> ShowAsync(FrameworkElement owner, int anchorPage, bool insertAfter, int docPageCount)
	{
		anchorPage = Math.Clamp(anchorPage, 0, Math.Max(0, docPageCount - 1));
		InsertPagesDialog self = new InsertPagesDialog(anchorPage, docPageCount)
		{
			_owner = owner
		};
		return (await DialogHost.ShowAsync(self.Build(insertAfter), owner, 120.0) == ContentDialogResult.Primary) ? self : null;
	}

	public static async Task<InsertPagesDialog?> ShowNewDocumentAsync(FrameworkElement owner)
	{
		InsertPagesDialog dialog = new(0, 0, newDocument: true);
		return await DialogHost.ShowAsync(dialog.Build(insertAfter: false, owner), owner, 120.0) == ContentDialogResult.Primary
			? dialog : null;
	}

	public ContentDialog Build(bool insertAfter, FrameworkElement? owner = null)
	{
		if (owner != null)
		{
			_owner = owner;
		}
		_presetBox = new ComboBox
		{
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		foreach (PageSizePreset item in PageSizePresets.All)
		{
			_presetBox.Items.Add(new ComboBoxItem
			{
				Content = item.Display,
				Tag = item
			});
		}
		_presetBox.SelectedIndex = IndexOf(PageSizePresets.Find("A4"));
		_presetBox.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			UpdatePreview();
		};
		_portrait = new RadioButton
		{
			Content = UiText.L("纵向"),
			IsChecked = true,
			GroupName = "orient"
		};
		RadioButton radioButton = new RadioButton
		{
			Content = UiText.L("横向"),
			GroupName = "orient"
		};
		_portrait.Checked += (object _, RoutedEventArgs _) =>
		{
			UpdatePreview();
		};
		radioButton.Checked += (object _, RoutedEventArgs _) =>
		{
			UpdatePreview();
		};
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal,
			Spacing = 12.0
		};
		stackPanel.Children.Add(_portrait);
		stackPanel.Children.Add(radioButton);
		_beforeAfterBox = new ComboBox
		{
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		_beforeAfterBox.Items.Add(new ComboBoxItem
		{
			Content = UiText.L("在此页之前")
		});
		_beforeAfterBox.Items.Add(new ComboBoxItem
		{
			Content = UiText.L("在此页之后")
		});
		_beforeAfterBox.SelectedIndex = (insertAfter ? 1 : 0);
		_pageBox = new TextBox
		{
			Text = (_currentPage + 1).ToString(CultureInfo.InvariantCulture),
			Width = 80.0
		};
		_countBox = new TextBox
		{
			Text = "1",
			Width = 80.0
		};
		_preview = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap
		};
		_err = DialogTheme.Load<TextBlock>("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource DangerFg}' TextWrapping='Wrap'/>", _owner);
		_err.Visibility = Visibility.Collapsed;
		StackPanel stackPanel2 = new StackPanel
		{
			Spacing = 8.0,
			MinWidth = 360.0
		};
		TextBlock presetLabel = Label(UiText.L("图幅"));
		AutomationProperties.SetLabeledBy(_presetBox, presetLabel);
		stackPanel2.Children.Add(presetLabel);
		stackPanel2.Children.Add(_presetBox);
		stackPanel2.Children.Add(Label(UiText.L("方向")));
		stackPanel2.Children.Add(stackPanel);
		if (!_newDocument)
		{
			TextBlock positionLabel = Label(UiText.L("插入位置"));
			AutomationProperties.SetLabeledBy(_beforeAfterBox, positionLabel);
			AutomationProperties.SetName(_pageBox, UiText.L("页码"));
			stackPanel2.Children.Add(positionLabel);
			StackPanel stackPanel3 = new StackPanel
			{
				Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal,
				Spacing = 8.0
			};
			stackPanel3.Children.Add(_beforeAfterBox);
			stackPanel3.Children.Add(new TextBlock
			{
				Text = UiText.L("第"),
				VerticalAlignment = VerticalAlignment.Center
			});
			stackPanel3.Children.Add(_pageBox);
			stackPanel3.Children.Add(new TextBlock
			{
				Text = UiText.LF($"/ {_docPageCount} 页"),
				VerticalAlignment = VerticalAlignment.Center
			});
			stackPanel2.Children.Add(stackPanel3);
		}
		TextBlock countLabel = Label(UiText.L("页数"));
		AutomationProperties.SetLabeledBy(_countBox, countLabel);
		stackPanel2.Children.Add(countLabel);
		stackPanel2.Children.Add(_countBox);
		stackPanel2.Children.Add(_preview);
		stackPanel2.Children.Add(_err);
		ContentDialog contentDialog = new ContentDialog();
		contentDialog.Title = UiText.L(_newDocument ? "新建空白 PDF" : "插入空白页");
		contentDialog.Content = new ScrollViewer
		{
			Content = stackPanel2,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		};
		contentDialog.PrimaryButtonText = UiText.L("确定");
		contentDialog.CloseButtonText = UiText.L("取消");
		contentDialog.DefaultButton = ContentDialogButton.Primary;
		contentDialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
		{
			if (args.Result == ContentDialogResult.Primary && !Validate())
			{
				args.Cancel = true;
			}
		};
		UpdatePreview();
		return contentDialog;
	}

	private static TextBlock Label(string t)
	{
		return new TextBlock
		{
			Text = t,
			Style = (Style)Application.Current.Resources["UiCaptionTextBlockStyle"]
		};
	}

	private void UpdatePreview()
	{
		Preset = ((_presetBox.SelectedItem is ComboBoxItem { Tag: var tag } && tag is PageSizePreset pageSizePreset) ? pageSizePreset : PageSizePresets.Find("A4"));
		Orientation = ((_portrait.IsChecked != true) ? PageOrientation.Landscape : PageOrientation.Portrait);
		_preview.Text = UiText.L("每页尺寸：") + Preset.Describe(Orientation);
	}

	private bool Validate()
	{
		if (!_newDocument)
		{
			if (!int.TryParse(_pageBox.Text, out var result) || result < 1 || result > Math.Max(1, _docPageCount))
			{
				Fail(UiText.LF($"页码必须在 1 到 {_docPageCount} 之间。"));
				return false;
			}
			TargetPage = result - 1;
			InsertAfter = _beforeAfterBox.SelectedIndex == 1;
		}
		if (!int.TryParse(_countBox.Text, out var result2) || result2 < 1 || result2 > PdfBlankDocument.MaximumPages)
		{
			Fail(UiText.L("页数必须在 1 到 100 之间。"));
			return false;
		}
		PageCount = result2;
		UpdatePreview();
		return true;
	}

	private void Fail(string msg)
	{
		_err.Text = msg;
		_err.Visibility = Visibility.Visible;
	}

	private static int IndexOf(PageSizePreset p)
	{
		for (int i = 0; i < PageSizePresets.All.Count; i++)
		{
			if (string.Equals(PageSizePresets.All[i].Id, p.Id, StringComparison.Ordinal))
			{
				return i;
			}
		}
		return 0;
	}
}
