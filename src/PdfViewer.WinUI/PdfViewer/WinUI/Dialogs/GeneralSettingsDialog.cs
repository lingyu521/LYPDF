using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Automation;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;
using Windows.ApplicationModel.DataTransfer;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class GeneralSettingsDialog : ContentDialog
{
	private string? _endpointPath;

	private bool _ready;

	private XamlRoot? _observedRoot;

	internal MovableDialog.DragState DragState { get; }

	internal Func<string?>? ChooseAutomationFolder { get; set; }

	internal Func<UIElement>? CreateShortcutPage { get; set; }

	internal Func<UIElement>? CreateOcrPage { get; set; }

	internal string SelectedCategory => ((SettingsCategories.SelectedItem as ListViewItem)?.Tag as string) ?? "";

	internal GeneralSettingsDialog(GeneralSettings current, AutomationConfiguration? automation = null, string? endpointPath = null)
	{
		InitializeComponent();
		SettingsShortcutsCategory.Content = UiText.L("快捷键");
		SettingsAnnotationAuthor.Header = UiText.L("批注作者");
		SettingsAnnotationAuthor.Description = UiText.L("新建批注和回复使用此名称。留空使用 Windows 用户名。");
		SettingsAnnotationAuthor.MaxLength = ViewerPreferences.AnnotationAuthorMaximumLength;
		foreach (string id in ProductIconSchemes.Ids)
		{
			string label = id switch
			{
				"coral" => "珊瑚红",
				"ice-blue" => "冰蓝",
				"green" => "青绿",
				_ => "紫蓝（默认）"
			};
			SettingsIconScheme.Items.Add(new ComboBoxItem { Tag = id, Content = UiText.L(label) });
		}
		SetValues(current);
		SetAutomationValues(automation ?? new AutomationConfiguration(), endpointPath);
		SettingsLayout.MinWidth = 520.0;
		DragState = MovableDialog.Enable(this, UiText.L("设置"));
		SettingsLayout.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			AdaptColumns();
		};
		_ready = true;
		SettingsCategories.SelectedIndex = 0;
		Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			_observedRoot = XamlRoot;
			if (_observedRoot != null)
			{
				_observedRoot.Changed += Root_Changed;
			}
			AdaptToWindow();
		};
		Closed += (ContentDialog _, ContentDialogClosedEventArgs _) =>
		{
			if (_observedRoot != null)
			{
				_observedRoot.Changed -= Root_Changed;
			}
			_observedRoot = null;
		};
	}

	internal void SetValues(GeneralSettings values)
	{
		SettingsLanguage.SelectedIndex = ((UiText.NormalizeLanguage(values.UiLanguage) == "en-US") ? 1 : 0);
		SettingsTheme.SelectedIndex = Math.Clamp(values.Theme, 0, 3);
		SettingsIconScheme.SelectedValue = ProductIconSchemes.Normalize(values.IconScheme);
		SettingsBackdrop.SelectedIndex = Math.Clamp(values.Backdrop, 0, 3);
		SettingsFont.SelectedIndex = values.SystemFont ? 1 : 0;
		SettingsAnnotationAuthor.Text = ViewerPreferences.AnnotationAuthorOverride(values.AnnotationAuthor) ?? Environment.UserName;
		SettingsPanelWidth.Value = (double.IsFinite(values.PanelWidth) ? Math.Clamp(values.PanelWidth, 260.0, 3000.0) : 340.0);
		SettingsThumbSize.Value = (double.IsFinite(values.ThumbnailSize) ? Math.Clamp(values.ThumbnailSize, 80.0, 400.0) : 140.0);
		UpdateBackdropAvailability();
	}

	private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_ready)
		{
			UpdateBackdropAvailability();
		}
	}

	private void IconScheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (SettingsIconScheme.SelectedValue is not string id)
			return;
		SettingsApplicationIcon.Source = Preview(id, "app");
		SettingsPdfIcon.Source = Preview(id, "pdf");

		static BitmapImage Preview(string scheme, string kind) => new(
			new Uri($"ms-appx:///Resources/ProductIcons/{ProductIconSchemes.Normalize(scheme)}/{kind}-preview.png"));
	}

	private void UpdateBackdropAvailability()
	{
		bool flag = SettingsTheme.SelectedIndex == 3;
		SettingsBackdrop.IsEnabled = !flag;
		SettingsBackdropHint.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
	}

	internal void SetAutomationValues(AutomationConfiguration values, string? endpointPath = null)
	{
		AutomationEnabled.IsOn = values.Enabled;
		AutomationWorkspaceRoots.Text = string.Join(Environment.NewLine, values.WorkspaceRoots);
		AutomationOutputRoots.Text = string.Join(Environment.NewLine, values.OutputRoots);
		AutomationAllowCreate.IsChecked = values.AllowCreateOutputs;
		_endpointPath = endpointPath;
		AutomationEndpoint.Text = endpointPath ?? UiText.L("保存并开启接入后生成当前窗口的连接信息。");
		AutomationCopyEndpoint.IsEnabled = endpointPath != null;
		UpdateAutomationState();
	}

	internal bool TryGetValues(out GeneralSettings values)
	{
		values = new GeneralSettings(SettingsTheme.SelectedIndex, SettingsBackdrop.SelectedIndex, SettingsFont.SelectedIndex == 1,
			SettingsPanelWidth.Value, SettingsThumbSize.Value, SettingsLanguage.SelectedIndex == 1 ? "en-US" : "zh-CN",
			ProductIconSchemes.Normalize(SettingsIconScheme.SelectedValue as string),
			ViewerPreferences.AnnotationAuthorOverride(SettingsAnnotationAuthor.Text));
		int theme = values.Theme;
		bool flag = ((theme < 0 || theme > 3));
		bool flag2 = flag;
		if (!flag2)
		{
			int backdrop = values.Backdrop;
			bool flag3 = ((backdrop < 0 || backdrop > 3));
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			int fontIndex = SettingsFont.SelectedIndex;
			bool flag3 = fontIndex < 0 || fontIndex >= SettingsFont.Items.Count;
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			int backdrop = SettingsLanguage.SelectedIndex;
			bool flag3 = ((backdrop < 0 || backdrop > 1));
			flag5 = flag3;
		}
		bool flag6 = flag5 || !double.IsFinite(values.PanelWidth);
		if (!flag6)
		{
			double panelWidth = values.PanelWidth;
			bool flag3 = ((panelWidth < 260.0 || panelWidth > 3000.0));
			flag6 = flag3;
		}
		bool flag7 = flag6 || !double.IsFinite(values.ThumbnailSize);
		if (!flag7)
		{
			double panelWidth = values.ThumbnailSize;
			bool flag3 = ((panelWidth < 80.0 || panelWidth > 400.0));
			flag7 = flag3;
		}
		if (flag7)
		{
			flag7 = !double.IsFinite(values.PanelWidth);
			if (!flag7)
			{
				double panelWidth = values.PanelWidth;
				flag5 = ((panelWidth < 260.0 || panelWidth > 3000.0));
				flag7 = flag5;
			}
			flag6 = flag7 || !double.IsFinite(values.ThumbnailSize);
			if (!flag6)
			{
				double panelWidth = values.ThumbnailSize;
				flag5 = ((panelWidth < 80.0 || panelWidth > 400.0));
				flag6 = flag5;
			}
			SelectCategory(flag6 ? "workspace" : "appearance");
			ShowError(UiText.L("请选择界面选项并输入有效数值：侧栏宽度 260–3000，缩略图大小 80–400。"));
			return false;
		}
		SettingsError.Visibility = Visibility.Collapsed;
		return true;
	}

	internal bool TryGetAutomationValues(out AutomationConfiguration values)
	{
		values = new AutomationConfiguration
		{
			Enabled = AutomationEnabled.IsOn,
			WorkspaceRoots = Paths(AutomationWorkspaceRoots.Text),
			OutputRoots = Paths(AutomationOutputRoots.Text),
			AllowCreateOutputs = (AutomationAllowCreate.IsChecked == true)
		};
		try
		{
			values.ToGrant();
			if (values.Enabled && values.WorkspaceRoots.Length == 0)
			{
				throw new ArgumentException(UiText.L("开启智能体接入前，请添加至少一个允许读取的工作文件夹。"));
			}
			if (values.AllowCreateOutputs && values.OutputRoots.Length == 0)
			{
				throw new ArgumentException(UiText.L("允许创建结果时，请添加至少一个结果文件夹。"));
			}
			SettingsError.Visibility = Visibility.Collapsed;
			return true;
		}
		catch (Exception ex) when ((ex is AutomationException || ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException))
		{
			SelectCategory("automation");
			ShowError(ex.Message);
			return false;
		}
	}

	internal void SelectCategory(string key)
	{
		ListViewItem listViewItem = SettingsCategories.Items.OfType<ListViewItem>().FirstOrDefault((ListViewItem i) => object.Equals(i.Tag, key));
		if (listViewItem == null)
		{
			throw new ArgumentException(UiText.L("未知设置分类。"), "key");
		}
		if (listViewItem.Visibility != Visibility.Visible)
		{
			SettingsSearch.Text = "";
		}
		SettingsCategories.SelectedItem = listViewItem;
	}

	internal void ShowError(string message)
	{
		SettingsError.Text = UiText.L(message);
		SettingsError.Visibility = Visibility.Visible;
	}

	private void Category_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_ready)
		{
			return;
		}
		string selectedCategory = SelectedCategory;
		SettingsAppearancePage.Visibility = ((!(selectedCategory == "appearance")) ? Visibility.Collapsed : Visibility.Visible);
		SettingsWorkspacePage.Visibility = ((!(selectedCategory == "workspace")) ? Visibility.Collapsed : Visibility.Visible);
		SettingsAutomationPage.Visibility = ((!(selectedCategory == "automation")) ? Visibility.Collapsed : Visibility.Visible);
		SettingsShortcutsPage.Visibility = selectedCategory == "shortcuts" ? Visibility.Visible : Visibility.Collapsed;
		if (selectedCategory == "shortcuts" && SettingsShortcutsPage.Content == null)
			SettingsShortcutsPage.Content = CreateShortcutPage?.Invoke();
		SettingsOcrPage.Visibility = ((!(selectedCategory == "ocr")) ? Visibility.Collapsed : Visibility.Visible);
		if (selectedCategory == "ocr" && SettingsOcrHost.Content == null && CreateOcrPage != null)
		{
			try
			{
				SettingsOcrHost.Content = CreateOcrPage();
			}
			catch (Exception ex)
			{
				ShowError(UiText.L("OCR 设置：") + ex.Message);
			}
		}
		SettingsNoResults.Visibility = ((selectedCategory.Length != 0) ? Visibility.Collapsed : Visibility.Visible);
	}

	private void Search_TextChanged(object sender, TextChangedEventArgs e)
	{
		if (!_ready)
		{
			return;
		}
		string text = SettingsSearch.Text.Trim();
		Dictionary<string, string> dictionary = new Dictionary<string, string>
		{
			["appearance"] = "外观 字体 主题 图标 关联 紫蓝 珊瑚红 冰蓝 青绿 冷灰色 背景 材质 系统 语言 中文 英文 appearance theme icon coral blue green cool gray font mica acrylic language chinese english",
			["workspace"] = "工作区 侧栏 宽度 缩略图 大小 批注作者 用户名 workspace thumbnail annotation author username",
			["automation"] = "智能体 接入 MCP 授权 目录 文件夹 输出 连接 endpoint automation",
			["shortcuts"] = "快捷键 按键 自定义 键盘 命令 shortcuts hotkeys keyboard",
			["ocr"] = "OCR 模型与设置 文字识别 离线 精度 缓存 导入 Small Tiny recognition model quality cache offline import"
		};
		foreach (ListViewItem item in SettingsCategories.Items.OfType<ListViewItem>())
		{
			item.Visibility = ((text.Length != 0 && !dictionary[(string)item.Tag].Contains(text, StringComparison.OrdinalIgnoreCase)) ? Visibility.Collapsed : Visibility.Visible);
		}
		if (!(SettingsCategories.SelectedItem is ListViewItem { Visibility: Visibility.Visible }))
		{
			SettingsCategories.SelectedItem = SettingsCategories.Items.OfType<ListViewItem>().FirstOrDefault((ListViewItem i) => i.Visibility == Visibility.Visible);
		}
	}

	private void Defaults_Click(object sender, RoutedEventArgs e)
	{
		SetValues(new GeneralSettings(2, 0, SystemFont: false, 340.0, 140.0));
		SettingsError.Visibility = Visibility.Collapsed;
	}

	private void AutomationEnabled_Toggled(object sender, RoutedEventArgs e)
	{
		if (_ready)
		{
			UpdateAutomationState();
		}
	}

	private void UpdateAutomationState()
	{
		AutomationState.Text = (AutomationEnabled.IsOn ? UiText.L("点击保存后启用；只开放下方授权的文件夹。") : UiText.L("默认关闭。保存为关闭状态会停止当前窗口的智能体连接与任务。"));
	}

	private void AddWorkspace_Click(object sender, RoutedEventArgs e)
	{
		AddFolder(AutomationWorkspaceRoots);
	}

	private void AddOutput_Click(object sender, RoutedEventArgs e)
	{
		AddFolder(AutomationOutputRoots);
	}

	private void AddFolder(TextBox target)
	{
		try
		{
			string text = ChooseAutomationFolder?.Invoke();
			if (!string.IsNullOrWhiteSpace(text))
			{
				target.Text = string.Join(Environment.NewLine, Paths(target.Text).Append(text).Distinct(StringComparer.OrdinalIgnoreCase));
			}
		}
		catch (Exception ex)
		{
			ShowError(UiText.LF($"选择文件夹失败：{ex.Message}"));
		}
	}

	private void CopyEndpoint_Click(object sender, RoutedEventArgs e)
	{
		if (_endpointPath == null)
		{
			return;
		}
		try
		{
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetText(_endpointPath);
			Clipboard.SetContent(dataPackage);
			AutomationFeedback.Text = UiText.L("已复制当前窗口的连接信息文件路径。");
		}
		catch (Exception ex)
		{
			ShowError(UiText.LF($"复制失败：{ex.Message}"));
		}
	}

	private static string[] Paths(string text)
	{
		return text.Split(new char[2] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	private void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
	{
		AdaptToWindow();
	}

	private void AdaptToWindow()
	{
		if (!(XamlRoot == null))
		{
			if (!DragState.HasUserSize)
			{
				SettingsLayout.Width = Math.Max(280.0, Math.Min(840.0, XamlRoot.Size.Width - 144.0));
				SettingsLayout.Height = Math.Max(170.0, Math.Min(500.0, XamlRoot.Size.Height - 270.0));
			}
			AdaptColumns();
		}
	}

	private void AdaptColumns()
	{
		double num = ((SettingsLayout.ActualWidth > 0.0) ? SettingsLayout.ActualWidth : SettingsLayout.Width);
		SettingsCategoryColumn.Width = new GridLength((num < 620.0) ? 126 : 176);
		SettingsBody.ColumnSpacing = ((num < 620.0) ? 12 : 20);
	}
}
