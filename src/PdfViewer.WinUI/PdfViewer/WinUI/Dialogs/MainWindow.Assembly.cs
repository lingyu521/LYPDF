using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using PdfViewer.Services.Automation;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;
using PdfViewer.Services.Theme;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	[DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

	private async void MenuCombine_Click(object sender, RoutedEventArgs e)
	{
		await ShowAssemblyDialogAsync(split: false);
	}

	private async void MenuSplit_Click(object sender, RoutedEventArgs e)
	{
		await ShowAssemblyDialogAsync(split: true);
	}

	private async Task ShowAssemblyDialogAsync(bool split)
	{
		if (_assemblyDialog != null || _assemblyCompletionDialog != null || _assemblyCompletionPending || DialogHost.IsOpen || _shutdownRequested || _closePromptActive)
		{
			return;
		}
		FinishInlineText();
		ObservableCollection<AssemblyRow> rows = new ObservableCollection<AssemblyRow>();
		if (_doc != null && !string.IsNullOrWhiteSpace(_docPath))
		{
			rows.Add(new AssemblyRow
			{
				Path = _docPath
			});
		}
		const double mergePageCountWidth = 54;
		const double mergeRotationWidth = 118;
		double dialogVerticalMargin = split ? 48 : 24;
		using var metadataLifetime = new CancellationTokenSource();
		var pendingMetadata = new Queue<AssemblyRow>();
		Task metadataTask = Task.CompletedTask;
		ListView list = new ListView
		{
			Tag = "assemblyTableList",
			ItemsSource = rows,
			SelectionMode = ListViewSelectionMode.Single,
			Padding = new Thickness(0.0, 0.0, 24.0, 0.0),
			MinHeight = 0.0,
			HorizontalContentAlignment = HorizontalAlignment.Stretch,
			CanDragItems = true,
			CanReorderItems = true,
			AllowDrop = true
		};
		ToolTipService.SetToolTip(list, UiText.L("拖动文件行调整顺序；也可从文件资源管理器拖入 PDF。"));
		ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
		ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
		Style style = new Style(typeof(ListViewItem));
		style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 34.0));
		style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 34.0));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0.0)));
		style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
		style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
		list.ItemContainerStyle = style;
		const string splitColumns = """<ColumnDefinition Width="150"/><ColumnDefinition Width="72"/><ColumnDefinition Width="96"/>""";
		const string splitCells = """
			<TextBox Grid.Column="2" Text="{Binding Range, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" PlaceholderText="RANGE_HINT" ToolTipService.ToolTip="RANGE_EXAMPLES" AutomationProperties.Name="RANGE_NAME" FontSize="{ThemeResource UiCompactFontSize}" Height="30" MinHeight="30" Padding="6,3" VerticalAlignment="Center" Tag="assemblyRowRange"/>
			<CheckBox Grid.Column="3" IsChecked="{Binding Reverse, Mode=TwoWay}" AutomationProperties.Name="REVERSE_NAME" HorizontalAlignment="Center" VerticalAlignment="Center" MinWidth="0" MinHeight="0" Padding="0" Tag="assemblyRowReverse"/>
			<ComboBox Grid.Column="4" ItemsSource="{Binding RotationChoices}" SelectedIndex="{Binding Rotation, Mode=TwoWay}" AutomationProperties.Name="ROTATION_NAME" FontSize="{ThemeResource UiCompactFontSize}" Height="30" MinHeight="30" HorizontalAlignment="Stretch" VerticalAlignment="Center" Padding="6,3" Tag="assemblyRowRotation"/>
			""";
		string mergeColumns = FormattableString.Invariant($"""<ColumnDefinition Width="{mergePageCountWidth}"/><ColumnDefinition Width="{mergeRotationWidth}"/>""");
		const string mergeCells = """
			<TextBlock Grid.Column="2" Text="{Binding PageCountDisplay}" FontSize="{ThemeResource UiCompactFontSize}" VerticalAlignment="Center" Tag="assemblyRowPageCount"/>
			<TextBlock Grid.Column="3" Text="{Binding DocumentRotationDisplay}" ToolTipService.ToolTip="{Binding DocumentRotationDetails}" FontSize="{ThemeResource UiCompactFontSize}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" Tag="assemblyRowDocumentRotation"/>
			""";
		string text = """
			<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
			  <Grid ColumnSpacing="8" Height="34" Padding="0" Tag="assemblyTableRow">
			    <Grid.ColumnDefinitions><ColumnDefinition Width="28"/><ColumnDefinition Width="*"/>MODE_COLUMNS</Grid.ColumnDefinitions>
			    <TextBlock Grid.Column="0" Text="{Binding Number}" FontSize="{ThemeResource UiCompactFontSize}" VerticalAlignment="Center" HorizontalAlignment="Center" Tag="assemblyRowNumber"/>
			    <TextBlock Grid.Column="1" Text="{Binding FileName}" ToolTipService.ToolTip="{Binding Path}" FontSize="{ThemeResource UiCompactFontSize}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" Tag="assemblyRowFile"/>
			    MODE_CELLS
			  </Grid>
			</DataTemplate>
			""";
		text = text.Replace("MODE_COLUMNS", split ? splitColumns : mergeColumns).Replace("MODE_CELLS", split ? splitCells : mergeCells);
		text = text.Replace("RANGE_HINT", Xml(UiText.L("全部"))).Replace("RANGE_EXAMPLES", Xml(UiText.L("全部 / 奇数 / 偶数 / 1-5,8 / 5-1"))).Replace("RANGE_NAME", Xml(UiText.L("所选文件页码")))
			.Replace("REVERSE_NAME", Xml(UiText.L("倒序页面")))
			.Replace("ROTATION_NAME", Xml(UiText.L("旋转页面")));
		list.ItemTemplate = (DataTemplate)XamlReader.Load(text);
		list.ContainerContentChanging += (ListViewBase _, ContainerContentChangingEventArgs e) =>
		{
			if (!e.InRecycleQueue)
			{
				object item3 = e.Item;
				AssemblyRow row = item3 as AssemblyRow;
				if (row != null)
				{
					if (e.ItemContainer.Tag is RoutedEventHandler value)
					{
						e.ItemContainer.GotFocus -= value;
					}
					RoutedEventHandler routedEventHandler = (object obj2, RoutedEventArgs e2) =>
					{
						list.SelectedItem = row;
					};
					e.ItemContainer.GotFocus += routedEventHandler;
					e.ItemContainer.Tag = routedEventHandler;
				}
			}
		};
		Grid header = new Grid
		{
			ColumnSpacing = 8.0,
			Height = 26.0,
			Margin = new Thickness(0.0, 0.0, 24.0, 0.0),
			Tag = "assemblyTableHeader"
		};
		GridLength[] array = new GridLength[5]
		{
			new GridLength(28.0),
			new GridLength(1.0, GridUnitType.Star),
			new GridLength(150.0),
			new GridLength(72.0),
			new GridLength(96.0)
		};
		if (!split)
			array = [array[0], array[1], new GridLength(mergePageCountWidth), new GridLength(mergeRotationWidth)];
		int columnCount = array.Length;
		foreach (GridLength width in array.Take(columnCount))
		{
			header.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = width
			});
		}
		int num2 = 0;
		string[] array2 = split ? new string[5]
		{
			"#",
			UiText.L("文件名"),
			UiText.L("所选文件页码"),
			UiText.L("倒序页面"),
			UiText.L("旋转页面")
		} : ["#", UiText.L("文件名"), UiText.L("页数"), UiText.L("文档旋转角度")];
		foreach (string text2 in array2.Take(columnCount))
		{
			TextBlock textBlock = new TextBlock
			{
				Text = text2,
				FontSize = UiTypography.Caption,
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			Grid.SetColumn(textBlock, num2++);
			header.Children.Add(textBlock);
			ToolTipService.SetToolTip(textBlock, text2);
		}
		TextBlock empty = new TextBlock
		{
			Text = UiText.L("请添加 PDF 文件。"),
			FontSize = UiTypography.Compact,
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Center,
			IsHitTestVisible = false,
			Tag = "assemblyTableEmpty"
		};
		Grid grid = new Grid();
		grid.Children.Add(list);
		grid.Children.Add(empty);
		Grid grid2 = new Grid
		{
			RowSpacing = 0.0,
			Tag = "assemblyTable"
		};
		grid2.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid2.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid2.Children.Add(header);
		Grid.SetRow(grid, 1);
		grid2.Children.Add(grid);
		Border tableBorder = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='3' Padding='6,0' />", RootGrid);
		tableBorder.Child = grid2;
		FrameworkElement tableRegion = tableBorder;
		AssemblyPreview? preview = null;
		if (!split)
		{
			var area = new Grid { Tag = "assemblyTableWithPreview" };
			var files = new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star), MinWidth = 274 };
			var details = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 166 };
			area.ColumnDefinitions.Add(files);
			area.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			area.ColumnDefinitions.Add(details);
			var splitter = new DrawingPreviewSplitter(area, files, details, assembly: true);
			Grid.SetColumn(splitter, 1);
			var surface = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='3' Padding='8,4' />", RootGrid);
			Grid.SetColumn(surface, 2);
			area.Children.Add(tableBorder);
			area.Children.Add(splitter);
			area.Children.Add(surface);
			preview = new AssemblyPreview(surface, CaptureAssemblyPreviewSource);
			tableRegion = area;
		}
		Button button = new Button
		{
			Content = UiText.L("添加文件…"),
			Tag = "assemblyAdd"
		};
		Button button2 = new Button
		{
			Content = UiText.L("加入已打开文件"),
			Tag = "assemblyAddOpened"
		};
		Button button3 = new Button
		{
			Content = UiText.L("添加文件夹…"),
			Tag = "assemblyAddFolder"
		};
		Button up = new Button
		{
			Content = UiText.L("上移"),
			Tag = "assemblyMoveUp"
		};
		Button down = new Button
		{
			Content = UiText.L("下移"),
			Tag = "assemblyMoveDown"
		};
		Button remove = new Button
		{
			Content = UiText.L("移除"),
			Tag = "assemblyRemove"
		};
		ToolbarFlowPanel toolbar = new ToolbarFlowPanel
		{
			Spacing = 6.0,
			Tag = "assemblyToolbar"
		};
		Button[] array3 = new Button[6] { button, button2, button3, up, down, remove };
		foreach (Button button4 in array3)
		{
			button4.FontSize = UiTypography.Compact;
			button4.MinHeight = 30.0;
			button4.Height = 30.0;
			button4.Padding = new Thickness(8.0, 2.0, 8.0, 2.0);
			toolbar.Children.Add(button4);
		}
		ComboBox mode = new ComboBox
		{
			Header = UiText.L("拆分方式"),
			ItemsSource = new string[6]
			{
				UiText.L("每页，以页标签命名"),
				UiText.L("相同页标签归为一组"),
				UiText.L("按书签层级"),
				UiText.L("固定页数"),
				UiText.L("自定义分组"),
				UiText.L("目标文件大小（MB）")
			},
			SelectedIndex = 0,
			Tag = "assemblySplitMode"
		};
		TextBox parameter = new TextBox
		{
			Header = UiText.L("分组参数"),
			Text = "1",
			PlaceholderText = UiText.L("书签层级 / 每份页数 / 1-3;4-8 / MB"),
			Visibility = Visibility.Collapsed,
			Tag = "assemblySplitParameter"
		};
		mode.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			parameter.Visibility = ((mode.SelectedIndex < 2) ? Visibility.Collapsed : Visibility.Visible);
			parameter.Text = ((mode.SelectedIndex == 4) ? "1-3;4-6" : "1");
		};
		TextBox output = new TextBox
		{
			Header = UiText.L("输出文件夹"),
			Text = ((_docPath == null) ? Environment.GetFolderPath(Environment.SpecialFolder.Personal) : System.IO.Path.GetDirectoryName(_docPath)),
			Tag = "assemblyOutputFolder"
		};
		Button button5 = new Button
		{
			Content = UiText.L("选择输出文件夹…"),
			VerticalAlignment = VerticalAlignment.Bottom,
			Height = 32.0,
			FontSize = UiTypography.Compact,
			Tag = "assemblyBrowseOutput"
		};
		button5.Click += (object _, RoutedEventArgs _) =>
		{
			string text3 = Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(this), output.Text, UiText.L("文件夹"), "*", UiText.L("输出文件夹"), pickFolder: true);
			if (text3 != null)
			{
				output.Text = text3;
			}
		};
		TextBox naming = new TextBox
		{
			Header = UiText.L("输出文件名"),
			Text = UiText.L("合并"),
			Tag = "assemblyOutputName"
		};
		CheckBox labels = new CheckBox
		{
			Content = UiText.L("保留页标签"),
			IsChecked = true
		};
		CheckBox bookmarks = new CheckBox
		{
			Content = UiText.L("保留书签页目标（适合页面显示）"),
			IsChecked = true
		};
		CheckBox sourceFolders = new CheckBox
		{
			Content = UiText.L("每个来源文件建立一级书签"),
			IsChecked = !split,
			Visibility = (split ? Visibility.Collapsed : Visibility.Visible)
		};
		CheckBox blanks = new CheckBox
		{
			Content = UiText.L("来源文件之间插入空白页"),
			Visibility = (split ? Visibility.Collapsed : Visibility.Visible)
		};
		CheckBox open = new CheckBox
		{
			Content = UiText.L("完成后打开输出（最多 10 份）"),
			IsChecked = !split,
			Tag = "assemblyOpenAfter"
		};
		ComboBox outputMode = new ComboBox
		{
			ItemsSource = new string[2]
			{
				UiText.L("普通 PDF（保留图层）"),
				UiText.L("纯图 PDF")
			},
			SelectedIndex = 0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Height = 32.0,
			MinHeight = 32.0,
			FontSize = UiTypography.Compact,
			Tag = "assemblyOutputMode"
		};
		ComboBox rasterDpi = new ComboBox
		{
			ItemsSource = new string[7] { "72", "96", "150", "200", "300", "600", "1200" },
			IsEditable = true,
			SelectedIndex = 4,
			IsEnabled = false,
			Height = 32.0,
			MinHeight = 32.0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			FontSize = UiTypography.Compact,
			Tag = "assemblyRasterDpi"
		};
		AutomationProperties.SetName(outputMode, UiText.L("输出类型"));
		AutomationProperties.SetName(rasterDpi, UiText.L("分辨率（DPI）"));
		Grid grid3 = new Grid
		{
			ColumnSpacing = 8.0,
			Tag = "assemblyRasterOptions"
		};
		array = new GridLength[4]
		{
			GridLength.Auto,
			new GridLength(1.0, GridUnitType.Star),
			GridLength.Auto,
			new GridLength(130.0)
		};
		foreach (GridLength width2 in array)
		{
			grid3.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = width2
			});
		}
		TextBlock textBlock2 = new TextBlock
		{
			Text = UiText.L("输出类型"),
			FontSize = UiTypography.Compact,
			VerticalAlignment = VerticalAlignment.Center
		};
		TextBlock textBlock3 = new TextBlock
		{
			Text = UiText.L("分辨率（DPI）"),
			FontSize = UiTypography.Compact,
			VerticalAlignment = VerticalAlignment.Center
		};
		int num3 = 0;
		FrameworkElement[] array4 = new FrameworkElement[4] { textBlock2, outputMode, textBlock3, rasterDpi };
		foreach (FrameworkElement frameworkElement in array4)
		{
			Grid.SetColumn(frameworkElement, num3++);
			grid3.Children.Add(frameworkElement);
		}
		TextBlock outputHint = new TextBlock
		{
			FontSize = UiTypography.Caption,
			TextWrapping = TextWrapping.Wrap,
			Tag = "assemblyOutputHint"
		};
		TextBlock status = new TextBlock
		{
			FontSize = UiTypography.Caption,
			Text = (split ? UiText.L("保留原文件与批注；重名自动加序号。") : UiText.L("保留来源文件；同名输出须确认后替换。")),
			TextWrapping = TextWrapping.Wrap,
			MinHeight = split ? 0 : 36,
			Tag = "assemblyStatus"
		};
		ToolTipService.SetToolTip(status, split ? UiText.L("保留原文件与批注。重名自动加序号；书签转为适合页面视图，外部动作、命名目标、交互表单及签名域会明确提示。") : UiText.L("合并使用指定文件名；不会覆盖来源文件或已打开的文档。同名输出需逐次确认。"));
		TextBlock replaceMessage = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Compact,
			Tag = "assemblyReplacePath"
		};
		Button button6 = new Button
		{
			Content = UiText.L("替换此文件"),
			Tag = "assemblyReplaceConfirm"
		};
		Button replaceNo = new Button
		{
			Content = UiText.L("保留现有文件"),
			Tag = "assemblyReplaceCancel"
		};
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0
		};
		stackPanel.Children.Add(replaceNo);
		stackPanel.Children.Add(button6);
		StackPanel stackPanel2 = new StackPanel
		{
			Spacing = 6.0
		};
		stackPanel2.Children.Add(replaceMessage);
		stackPanel2.Children.Add(stackPanel);
		Border replacePanel = DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderBrush='{ThemeResource CardBorder}' Background='{ThemeResource CardBg}' BorderThickness='1' Padding='10' CornerRadius='3' />", RootGrid);
		replacePanel.Child = stackPanel2;
		replacePanel.Tag = "assemblyReplacePrompt";
		replacePanel.Visibility = Visibility.Collapsed;
		TaskCompletionSource<bool> replaceAnswer = null;
		button6.Click += (object _, RoutedEventArgs _) =>
		{
			replaceAnswer?.TrySetResult(result: true);
		};
		replaceNo.Click += (object _, RoutedEventArgs _) =>
		{
			replaceAnswer?.TrySetResult(result: false);
		};
		Button stop = new Button
		{
			Content = UiText.L("停止"),
			Visibility = Visibility.Collapsed,
			Height = 30.0,
			MinHeight = 30.0,
			Tag = "assemblyStop"
		};
		Button openFolder = new Button
		{
			Content = UiText.L("打开输出目录"),
			Visibility = Visibility.Collapsed,
			Height = 30.0,
			MinHeight = 30.0,
			Tag = "assemblyOpenFolder"
		};
		string completedFolder = null;
		openFolder.Click += (object _, RoutedEventArgs _) =>
		{
			if (completedFolder != null)
			{
				OpenOutputFolder(completedFolder);
			}
		};
		mode.Header = null;
		parameter.Header = null;
		mode.Height = 32.0;
		parameter.Height = 32.0;
		Grid splitOptions = new Grid
		{
			ColumnSpacing = 8.0,
			Height = 32.0,
			Tag = "assemblySplitOptions"
		};
		array = new GridLength[4]
		{
			GridLength.Auto,
			new GridLength(2.0, GridUnitType.Star),
			GridLength.Auto,
			new GridLength(0.0)
		};
		foreach (GridLength width3 in array)
		{
			splitOptions.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = width3
			});
		}
		TextBlock textBlock4 = new TextBlock
		{
			Text = UiText.L("拆分方式"),
			VerticalAlignment = VerticalAlignment.Center,
			FontSize = UiTypography.Compact
		};
		TextBlock parameterCaption = new TextBlock
		{
			Text = UiText.L("分组参数"),
			VerticalAlignment = VerticalAlignment.Center,
			FontSize = UiTypography.Compact,
			Visibility = Visibility.Collapsed
		};
		int num4 = 0;
		array4 = new FrameworkElement[4] { textBlock4, mode, parameterCaption, parameter };
		foreach (FrameworkElement frameworkElement2 in array4)
		{
			Grid.SetColumn(frameworkElement2, num4++);
			splitOptions.Children.Add(frameworkElement2);
		}
		mode.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			bool flag = mode.SelectedIndex >= 2;
			parameterCaption.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
			splitOptions.ColumnDefinitions[3].Width = (flag ? new GridLength(1.0, GridUnitType.Star) : new GridLength(0.0));
		};
		Grid grid4 = new Grid
		{
			ColumnSpacing = 12.0,
			Tag = "assemblyOptions"
		};
		grid4.ColumnDefinitions.Add(new ColumnDefinition());
		grid4.ColumnDefinitions.Add(new ColumnDefinition());
		CheckBox[] source = new CheckBox[5] { labels, bookmarks, sourceFolders, blanks, open };
		int num5 = 0;
		foreach (CheckBox item4 in source.Where((CheckBox c) => c.Visibility == Visibility.Visible))
		{
			item4.Content = new TextBlock
			{
				Text = (string)item4.Content,
				TextWrapping = TextWrapping.Wrap,
				FontSize = UiTypography.Compact
			};
			item4.FontSize = UiTypography.Compact;
			item4.MinHeight = 28.0;
			item4.VerticalContentAlignment = VerticalAlignment.Center;
			item4.Padding = new Thickness(8.0, 0.0, 0.0, 0.0);
			int num6 = num5 / 2;
			if (grid4.RowDefinitions.Count <= num6)
			{
				grid4.RowDefinitions.Add(new RowDefinition
				{
					Height = GridLength.Auto
				});
			}
			Grid.SetRow(item4, num6);
			Grid.SetColumn(item4, num5 % 2);
			grid4.Children.Add(item4);
			num5++;
		}
		double dialogMaxWidth = split ? 1048.0 : 1320.0;
		StackPanel body = new StackPanel
		{
			Spacing = 4.0,
			MinWidth = 560.0,
			MaxWidth = dialogMaxWidth - 48.0,
			Tag = "assemblyBody"
		};
		UIElement[] array5 = new UIElement[2] { toolbar, tableRegion };
		foreach (UIElement item in array5)
		{
			body.Children.Add(item);
		}
		if (split)
		{
			body.Children.Add(splitOptions);
		}
		else
		{
			body.Children.Add(grid3);
			body.Children.Add(outputHint);
		}
		Grid destinationRow = split ? Row(output, button5) : Row(output, button5, naming);
		if (!split)
		{
			destinationRow.ColumnDefinitions[0].Width = new GridLength(1.0, GridUnitType.Star);
			destinationRow.ColumnDefinitions[2].Width = new GridLength(1.25, GridUnitType.Star);
		}
		array5 = new UIElement[6]
		{
			destinationRow,
			grid4,
			replacePanel,
			status,
			stop,
			openFolder
		};
		foreach (UIElement item2 in array5)
		{
			if (split || item2 == destinationRow || item2 == grid4)
				body.Children.Add(item2);
		}
		Grid? mergeLayout = null;
		ScrollViewer? mergeViewport = null;
		if (!split)
		{
			mergeViewport = new ScrollViewer
			{
				Content = body,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollMode = ScrollMode.Disabled,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				Tag = "assemblyOptionsViewport"
			};
			var messageViewport = new ScrollViewer
			{
				Content = status,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollMode = ScrollMode.Disabled,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				MaxHeight = 76,
				MinHeight = 36
			};
			var footer = new StackPanel { Spacing = 4, Children = { replacePanel, messageViewport, stop, openFolder } };
			mergeLayout = new Grid
			{
				MinWidth = body.MinWidth,
				MaxWidth = body.MaxWidth,
				RowSpacing = 8,
				RowDefinitions =
				{
					new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
					new RowDefinition { Height = GridLength.Auto }
				},
				Children = { mergeViewport, footer }
			};
			Grid.SetRow(footer, 1);
			mergeLayout.Height = Math.Clamp(DialogHost.ComputeMaxHeight(RootGrid.XamlRoot, dialogVerticalMargin) - 160, 180, 662);
		}
		Control[] array6 = new Control[4] { parameter, output, naming, mode };
		foreach (Control obj in array6)
		{
			obj.FontSize = UiTypography.Compact;
			obj.MinHeight = 32.0;
		}
		ContentDialog dialog = new ContentDialog
		{
			Content = (FrameworkElement?)mergeLayout ?? body,
			PrimaryButtonText = (split ? UiText.L("拆分") : UiText.L("合并")),
			PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
			CloseButtonText = UiText.L("取消"),
			MaxWidth = dialogMaxWidth,
			HorizontalContentAlignment = HorizontalAlignment.Stretch
		};
		dialog.Resources["ContentDialogMaxWidth"] = dialogMaxWidth;
		dialog.Resources["ContentDialogMinWidth"] = Math.Clamp((RootGrid.XamlRoot?.Size.Width ?? 1200.0) - 96.0,
			split ? 600.0 : 560.0, split ? 780.0 : 1060.0);
		LocalScrollDialog.Enable(dialog);
		MovableDialog.DragState drag = MovableDialog.Enable(dialog, split ? UiText.L("拆分 PDF") : UiText.L("合并 PDF"));
		DialogProgress progress = new DialogProgress(dialog, "assemblyProgress");
		CancellationTokenSource? cancellation = null;
		bool busy;
		bool completed;
		bool closeRequested = false;
		bool showingFailure = false;
		ScrollViewer globalScroll;
		double chromeHeight;
		AssemblyRow[]? reorderingRows = null;
		try
		{
			busy = false;
			completed = false;
			stop.Click += (object _, RoutedEventArgs _) => CancelOutput();
			List<string> completedResults = null;
			bool openCompleted = false;
			string completionText = null;
			outputMode.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
			{
				UpdateOutputMode();
			};
			UpdateOutputMode();
			globalScroll = null;
			chromeHeight = 156.0;
			rows.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs args) =>
			{
				Reindex();
				if (!split && args.Action == NotifyCollectionChangedAction.Add && args.NewItems != null)
					QueueMetadata(args.NewItems.OfType<AssemblyRow>());
			};
			list.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
			{
				UpdateTableHeight();
				if (reorderingRows == null)
					preview?.Select(list.SelectedItem as AssemblyRow);
			};
			_assemblyDropReceiver = AddPaths;
			button.Click += async (object _, RoutedEventArgs _) =>
			{
				try
				{
					Windows.Storage.Pickers.FileOpenPicker fileOpenPicker = new Windows.Storage.Pickers.FileOpenPicker();
					InitializeWithWindow.Initialize(fileOpenPicker, WindowNative.GetWindowHandle(this));
					fileOpenPicker.FileTypeFilter.Add(".pdf");
					AddPaths((await fileOpenPicker.PickMultipleFilesAsync()).Select((StorageFile f) => f.Path));
				}
				catch (Exception ex)
				{
					ReportAddFailure(ex);
				}
			};
			button2.Click += (object _, RoutedEventArgs _) =>
			{
				AddPaths(from s in _book.Sessions
					where s.Doc != null && !string.IsNullOrWhiteSpace(s.FilePath)
					select s.FilePath);
			};
			button3.Click += (object _, RoutedEventArgs _) =>
			{
				try
				{
					string folder = Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(this), null, UiText.L("文件夹"), "*", UiText.L("选择 PDF 文件夹"), pickFolder: true);
					if (folder != null)
					{
						AddPaths(Directory.EnumerateFiles(folder).OrderBy(System.IO.Path.GetFileName, StringComparer.CurrentCultureIgnoreCase));
					}
				}
				catch (Exception ex)
				{
					ReportAddFailure(ex);
				}
			};
			up.Click += (object _, RoutedEventArgs _) =>
			{
				MoveRow(list.SelectedIndex, list.SelectedIndex - 1);
			};
			down.Click += (object _, RoutedEventArgs _) =>
			{
				MoveRow(list.SelectedIndex, list.SelectedIndex + 1);
			};
			remove.Click += (object _, RoutedEventArgs _) =>
			{
				int selectedIndex = list.SelectedIndex;
				if (selectedIndex >= 0)
				{
					rows.RemoveAt(selectedIndex);
					if (rows.Count > 0)
					{
						list.SelectedIndex = Math.Min(selectedIndex, rows.Count - 1);
					}
				}
			};
			list.DragItemsStarting += (object _, DragItemsStartingEventArgs e) =>
			{
				if (busy | completed)
				{
					e.Cancel = true;
				}
				else
				{
					BeginReorder();
					e.Data.SetData("application/x-lypdf-assembly-row", true);
					e.Data.RequestedOperation = DataPackageOperation.Move;
				}
			};
			list.DragItemsCompleted += (ListViewBase _, DragItemsCompletedEventArgs e) =>
			{
				try
				{
					Reindex();
					AssemblyRow assemblyRow = e.Items.OfType<AssemblyRow>().FirstOrDefault();
					if (assemblyRow != null && rows.Contains(assemblyRow))
					{
						list.SelectedItem = assemblyRow;
					}
				}
				finally
				{
					EndReorder();
				}
			};
			dialog.AllowDrop = true;
			dialog.AddHandler(UIElement.DragOverEvent, (DragEventHandler)((object _, DragEventArgs e) =>
			{
				if (!(busy | completed) && !e.DataView.Contains("application/x-lypdf-assembly-row") && e.DataView.Contains(StandardDataFormats.StorageItems))
				{
					e.AcceptedOperation = DataPackageOperation.Copy;
					e.DragUIOverride.Caption = UiText.L("添加 PDF 文件");
					e.Handled = true;
				}
			}), handledEventsToo: true);
			dialog.AddHandler(UIElement.DropEvent, (DragEventHandler)(async (object _, DragEventArgs e) =>
			{
				if ((busy | completed) || e.DataView.Contains("application/x-lypdf-assembly-row") || !e.DataView.Contains(StandardDataFormats.StorageItems))
				{
					return;
				}
				DragOperationDeferral deferral = e.GetDeferral();
				try
				{
					AddPaths(await DroppedFilePathsAsync(e.DataView));
				}
				catch (Exception ex)
				{
					ReportAddFailure(ex);
				}
				finally
				{
					e.Handled = true;
					deferral.Complete();
				}
			}), handledEventsToo: true);
			dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
			{
				DependencyObject parent = VisualTreeHelper.GetParent((FrameworkElement?)mergeLayout ?? body);
				while (parent != null && (object)parent != dialog)
				{
					if (parent is ScrollViewer scrollViewer && (object)globalScroll == null)
					{
						globalScroll = scrollViewer;
					}
					parent = VisualTreeHelper.GetParent(parent);
				}
				UpdateTableHeight();
			};
			((FrameworkElement?)mergeLayout ?? body).LayoutUpdated += (object? _, object _) =>
			{
				UpdateTableHeight();
			};
			Reindex();
			if (!split)
				QueueMetadata(rows);
			if (rows.Count > 0)
			{
				list.SelectedIndex = 0;
			}
			dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
			{
				if (busy)
				{
					args.Cancel = true;
					closeRequested = split;
					CancelOutput();
				}
			};
			dialog.PrimaryButtonClick += async (ContentDialog _, ContentDialogButtonClickEventArgs args) =>
			{
				args.Cancel = true;
				if (!busy && !completed)
				{
					if (_pendingOpenRequests <= 0)
					{
						using var operation = new CancellationTokenSource();
						cancellation = _assemblyCancel = operation;
						CancellationToken token = operation.Token;
						busy = (_assemblyBusy = true);
						try
						{
							AssemblyRow[] inputs = rows.Select((AssemblyRow row) => new AssemblyRow
							{
								Path = row.Path,
								Range = split ? row.Range : "",
								Reverse = split && row.Reverse,
								Rotation = row.Rotation,
								PageRotations = new Dictionary<int, int>(row.PageRotations)
							}).ToArray();
							if (inputs.Length == 0)
							{
								throw new IOException(UiText.L("请添加 PDF 文件。"));
							}
							int splitMode = mode.SelectedIndex;
							string value = parameter.Text;
							string root = System.IO.Path.GetFullPath(output.Text);
							string pattern = (split ? "{文件名}_{名称}" : naming.Text);
							bool keepLabels = labels.IsChecked == true;
							bool keepBookmarks = bookmarks.IsChecked == true;
							bool groupSources = sourceFolders.IsChecked == true;
							bool separator = blanks.IsChecked == true;
							bool imageOnly = !split && outputMode.SelectedIndex == 1;
							int resolution = 300;
							if (imageOnly && (!int.TryParse(rasterDpi.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out resolution) || resolution < 72 || resolution > 1200))
							{
								throw new FormatException(UiText.L("分辨率须为 72–1200 之间的整数 DPI。"));
							}
							SetInputsEnabled(enabled: false);
							dialog.IsPrimaryButtonEnabled = false;
							status.Text = string.Empty;
							AssemblyMergeDestination.Approval approval = null;
							if (!split)
							{
								string target = AssemblyMergeDestination.OutputPath(root, pattern);
								string[] protectedPaths = inputs.Select((AssemblyRow row) => row.Path).Concat(from session in _book.Sessions
									where session.Doc != null && !string.IsNullOrEmpty(session.FilePath)
									select session.FilePath).ToArray();
								approval = await Task.Run(() => AssemblyMergeDestination.Capture(target, protectedPaths), token);
								if (approval.Identity != null)
								{
									replaceMessage.Text = UiText.L("已有同名文件。请选择保留现有文件或替换。") + Environment.NewLine + approval.Path;
									replaceAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
									replacePanel.Visibility = Visibility.Visible;
									replaceNo.Focus(FocusState.Programmatic);
									progress.Update(UiText.L("等待确认替换输出文件"));
									bool flag;
									try
									{
										flag = await replaceAnswer.Task.WaitAsync(token);
									}
									finally
									{
										replaceAnswer = null;
										replacePanel.Visibility = Visibility.Collapsed;
									}
									if (!flag)
									{
										status.Text = UiText.L("已保留现有文件。可更改输出文件名或目录后再合并。");
										progress.Stop(UiText.L("未替换输出文件"));
										return;
									}
								}
							}
							stop.IsEnabled = true;
							stop.Visibility = Visibility.Visible;
							progress.Update(UiText.L("正在准备 PDF 输出…"));
							openFolder.Visibility = Visibility.Collapsed;
							foreach (Control item5 in toolbar.Children.OfType<Control>())
							{
								item5.IsEnabled = false;
							}
							string retainedBackup = null;
							Task<List<string>> task = ExportAssemblyAsync(inputs, split, splitMode, value, root, pattern, keepLabels, keepBookmarks, groupSources, separator, token, null, (OutputProgress message) =>
							{
								DispatcherQueue.TryEnqueue(() =>
								{
									if (ReferenceEquals(cancellation, operation) && !completed && !token.IsCancellationRequested)
									{
										progress.Update(message.Text, message.Completed, message.Total);
									}
								});
							}, imageOnly ? new int?(resolution) : ((int?)null), approval, (string path) =>
							{
								retainedBackup = path;
							});
							_assemblyTask = task;
							List<string> list2 = await task;
							status.Text = UiText.LF($"完成：{list2.Count} 份 PDF，保存到 {root}。");
							TxtStatus.Text = status.Text;
							if (retainedBackup != null)
							{
								TextBlock textBlock5 = status;
								textBlock5.Text = textBlock5.Text + Environment.NewLine + UiText.L("原文件备份保留：") + retainedBackup;
								TxtStatus.Text = status.Text;
							}
							completed = true;
							completedFolder = root;
							openFolder.Visibility = Visibility.Visible;
							progress.Complete(UiText.L("输出完成"));
							dialog.PrimaryButtonText = UiText.L("输出完成");
							if (split && splitMode == 5 && double.TryParse(value, out var limitMb))
							{
								int num7 = Enumerable.Count(list2, (string f) => (double)new FileInfo(f).Length > limitMb * 1024.0 * 1024.0);
								if (num7 > 0)
								{
									status.Text += UiText.LF($" 其中 {num7} 份单页超过目标大小，保留原始内容。");
									TxtStatus.Text = status.Text;
								}
							}
							if (split)
							{
								if (open.IsChecked == true)
								{
									foreach (string item6 in list2.Take(10))
									{
										if (token.IsCancellationRequested)
										{
											break;
										}
										await OpenPdfAsync(item6, forceReload: false, assemblyOutput: true);
									}
								}
							}
							else
							{
								completedResults = list2;
								openCompleted = open.IsChecked == true;
								completionText = status.Text;
								_assemblyCompletionPending = true;
								closeRequested = true;
							}
							return;
						}
						catch (OperationCanceledException)
						{
							status.Text = split ? UiText.L("已取消，没有提交输出文件。") : UiText.L("已取消合并，可修改参数后重新合并。");
							progress.Stop(UiText.L("输出已取消"));
							return;
						}
						catch (Exception ex2)
						{
							string reason = ex2 switch
							{
								PdfAssemblyLayerException layer => UiText.L(layer.Reason) + " " + layer.SourceName,
								AssemblyMergeDestination.RecoveryException recovery => UiText.L(recovery.Message) + recovery.BackupPath,
								AssemblyMergeDestination.UnconfirmedSaveException uncertain => UnconfirmedSaveDetails(uncertain),
								_ => UiText.L(ex2.Message)
							};
							progress.Stop(UiText.L("输出未完成"));
							Logger.Warn("PDF 合并拆分：" + ex2);
							ShowFailure(UiText.L("未完成：") + reason);
							return;
						}
						finally
						{
							busy = (_assemblyBusy = false);
							cancellation = _assemblyCancel = null;
							_assemblyTask = null;
							SetInputsEnabled(!completed);
							dialog.IsPrimaryButtonEnabled = !completed;
							stop.Visibility = Visibility.Collapsed;
							if (closeRequested)
							{
								dialog.Hide();
							}
						}
					}
					status.Text = UiText.L("正在打开文件，请稍候再输出。");
				}
			};
			bool editorClosedNormally = false;
			_assemblyDialog = dialog;
			try
			{
				await DialogHost.ShowAsync(dialog, RootGrid, dialogVerticalMargin);
				editorClosedNormally = true;
			}
			finally
			{
				if (!editorClosedNormally)
				{
					_assemblyCompletionPending = false;
				}
				EndReorder();
				_assemblyDialog = null;
				_assemblyDropReceiver = null;
				_assemblyCancel = null;
				metadataLifetime.Cancel();
				await metadataTask;
				if (preview != null)
					await preview.DisposeAsync();
			}
			try
			{
				if (completedResults == null || _shutdownRequested || _closePromptActive || !(RootGrid.XamlRoot != null))
				{
					return;
				}
				StackPanel stackPanel3 = new StackPanel
				{
					Spacing = 8.0,
					MaxWidth = 680.0
				};
				stackPanel3.Children.Add(new TextBlock
				{
					Text = completionText,
					TextWrapping = TextWrapping.Wrap,
					Tag = "assemblyCompletionMessage"
				});
				Button button7 = new Button
				{
					Content = UiText.L("打开输出目录"),
					Tag = "assemblyCompletionOpenFolder"
				};
				button7.Click += (object _, RoutedEventArgs _) =>
				{
					OpenOutputFolder(completedFolder);
				};
				stackPanel3.Children.Add(button7);
				ContentDialog contentDialog = new ContentDialog
				{
					Content = stackPanel3,
					CloseButtonText = UiText.L("确定"),
					DefaultButton = ContentDialogButton.Close,
					Tag = "assemblyCompletionDialog"
				};
				MovableDialog.Enable(contentDialog, UiText.L("合并完成"));
				_assemblyCompletionDialog = contentDialog;
				try
				{
					await DialogHost.ShowAsync(contentDialog, RootGrid);
				}
				finally
				{
					_assemblyCompletionDialog = null;
					_assemblyCompletionPending = false;
				}
				if (!openCompleted || _shutdownRequested || _closePromptActive)
				{
					return;
				}
				foreach (string item7 in completedResults.Take(10))
				{
					if (_shutdownRequested || _closePromptActive)
					{
						break;
					}
					await OpenPdfAsync(item7);
				}
			}
			finally
			{
				_assemblyCompletionPending = false;
			}
		}
		finally
		{
			cancellation?.Dispose();
		}
		void CancelOutput()
		{
			if (cancellation is { IsCancellationRequested: false } operation)
			{
				stop.IsEnabled = false;
				progress.Update(UiText.L("正在取消，请稍候…"));
				operation.Cancel();
			}
		}
		void AddPaths(IEnumerable<string> paths)
		{
			if (busy || completed || showingFailure)
			{
				return;
			}
			try
			{
				foreach (string item8 in paths.Where((string p) => System.IO.Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
				{
					string path = System.IO.Path.GetFullPath(item8);
					if (File.Exists(path) && !rows.Any((AssemblyRow r) => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
					{
						rows.Add(new AssemblyRow
						{
							Path = path
						});
					}
				}
				if (list.SelectedIndex < 0 && rows.Count > 0)
				{
					list.SelectedIndex = 0;
				}
			}
			catch (Exception ex)
			{
				ReportAddFailure(ex);
			}
		}
		void QueueMetadata(IEnumerable<AssemblyRow> added)
		{
			foreach (AssemblyRow row in added)
				if (!row.HasMetadata && !pendingMetadata.Contains(row))
					pendingMetadata.Enqueue(row);
			if (metadataTask.IsCompleted)
				metadataTask = LoadMetadataAsync(metadataLifetime.Token);
		}
		async Task LoadMetadataAsync(CancellationToken token)
		{
			while (pendingMetadata.TryDequeue(out AssemblyRow? row))
			{
				if (token.IsCancellationRequested)
					return;
				if (!rows.Contains(row) || row.HasMetadata)
					continue;
				try
				{
					var openSource = CaptureAssemblyPreviewSource(row.Path);
					int[] rotations;
					using (await PdfiumGate.EnterAsync(token))
					{
						rotations = await Task.Run(() =>
						{
							token.ThrowIfCancellationRequested();
							using var source = openSource();
							return Enumerable.Range(0, source.PageCount).Select(source.GetPageRotation).ToArray();
						}, token);
					}
					if (!token.IsCancellationRequested && rows.Contains(row))
						row.SetMetadata(rotations);
				}
				catch (OperationCanceledException) when (token.IsCancellationRequested)
				{
					return;
				}
				catch (Exception error)
				{
					if (!token.IsCancellationRequested && rows.Contains(row))
						row.SetMetadata([]);
					Logger.Warn("[ASSEMBLY-METADATA] " + error.Message);
				}
			}
		}
		void ReportAddFailure(Exception error)
		{
			Logger.Warn("添加合并拆分来源：" + error);
			ShowFailure(UiText.L("添加文件失败：") + error.Message);
		}
		void ShowFailure(string message)
		{
			status.Text = message;
			if (showingFailure || closeRequested || _shutdownRequested || _closePromptActive || !ReferenceEquals(_assemblyDialog, dialog))
			{
				return;
			}
			showingFailure = true;
			try
			{
				const uint WarningIcon = 0x30;
				// WinUI allows one ContentDialog per XamlRoot. Keep the editor open under an owned Windows prompt.
				MessageBoxW(WindowNative.GetWindowHandle(this), message, split ? UiText.L("拆分 PDF") : UiText.L("合并 PDF"), WarningIcon);
			}
			finally
			{
				showingFailure = false;
			}
		}
		void BeginReorder()
		{
			if (reorderingRows == null)
			{
				reorderingRows = rows.ToArray();
				AssemblyRow[] array7 = reorderingRows;
				for (int i = 0; i < array7.Length; i++)
				{
					array7[i].SuspendBindings();
				}
			}
		}
		void EndReorder()
		{
			if (reorderingRows != null)
			{
				AssemblyRow[] array7 = reorderingRows;
				list.UpdateLayout();
				reorderingRows = null;
				AssemblyRow[] array8 = array7;
				for (int i = 0; i < array8.Length; i++)
				{
					array8[i].ResumeBindings();
				}
				preview?.Select(list.SelectedItem as AssemblyRow);
			}
		}
		void MoveRow(int from, int to)
		{
			if ((busy | completed) || from < 0 || from >= rows.Count || to < 0 || to >= rows.Count || from == to)
			{
				return;
			}
			BeginReorder();
			try
			{
				AssemblyRow assemblyRow = rows[from];
				rows.Move(from, to);
				list.SelectedItem = assemblyRow;
				list.ScrollIntoView(assemblyRow);
			}
			finally
			{
				EndReorder();
			}
		}
		void Reindex()
		{
			for (int i = 0; i < rows.Count; i++)
			{
				rows[i].Number = i + 1;
			}
			UpdateTableHeight();
		}
		static Grid Row(params FrameworkElement[] controls)
		{
			Grid grid5 = new Grid
			{
				ColumnSpacing = 8.0
			};
			for (int i = 0; i < controls.Length; i++)
			{
				grid5.ColumnDefinitions.Add(new ColumnDefinition
				{
					Width = ((controls[i] is Button) ? GridLength.Auto : new GridLength((i != 0) ? 1 : 2, GridUnitType.Star))
				});
				Grid.SetColumn(controls[i], i);
				grid5.Children.Add(controls[i]);
			}
			return grid5;
		}
		void SetInputsEnabled(bool enabled)
		{
			Visit(body, enabled);
			preview?.SetEnabled(enabled);
			UpdateOutputMode();
			UpdateTableHeight();
		}
		void UpdateOutputMode()
		{
			bool flag = outputMode.SelectedIndex == 1;
			rasterDpi.IsEnabled = flag && !busy && !completed;
			outputHint.Text = (flag ? UiText.L("按指定 DPI 重新渲染可见内容；图层、文字和批注将转为图像。可输入 72–1200 的整数。") : UiText.L("合并同名图层并关联各来源图形；显隐和锁定状态以首次出现的图层为准。"));
		}
		void UpdateTableHeight()
		{
			if (mergeLayout != null && !drag.HasUserSize)
			{
				double height = Math.Clamp(DialogHost.ComputeMaxHeight(RootGrid.XamlRoot, dialogVerticalMargin) - 160, 180, 662);
				if (Math.Abs(height - mergeLayout.Height) > 0.5)
					mergeLayout.Height = height;
			}
			double desiredHeight = split ? Math.Clamp(rows.Count, 1, 5) * 34.0
				: drag.HasUserSize ? double.PositiveInfinity : 340.0;
			FrameworkElement surface = drag.Surface;
			if ((object)surface != null && surface.ActualHeight > 0.0 && (object)globalScroll != null && globalScroll.ViewportHeight > 0.0)
			{
				double num7 = surface.ActualHeight - globalScroll.ViewportHeight;
				if (double.IsFinite(num7) && num7 >= 64.0 && num7 <= 400.0 && Math.Abs(chromeHeight - num7) > 0.5)
				{
					chromeHeight = num7;
				}
			}
			double num8 = ((drag.HasUserSize && !double.IsNaN(body.Height)) ? body.Height : Math.Max(34.0, DialogHost.ComputeMaxHeight(RootGrid.XamlRoot, dialogVerticalMargin) - chromeHeight));
			if (drag.HasUserSize && (object)globalScroll != null && globalScroll.ViewportHeight > 0.0)
			{
				num8 = Math.Min(num8, globalScroll.ViewportHeight);
			}
			if (mergeViewport is { ViewportHeight: > 0 } viewport)
				num8 = Math.Min(num8, viewport.ViewportHeight);
			double tableChrome = Math.Max(header.Height, header.ActualHeight) + 2.0;
			double num9 = body.Children.Where(c => c != tableRegion && c.Visibility == Visibility.Visible).Sum(c => Math.Max(c.DesiredSize.Height, c.ActualSize.Y)) + body.Spacing * (body.Children.Count(c => c.Visibility == Visibility.Visible) - 1) + tableChrome + (split ? 8.0 : 20.0);
			double num10 = Math.Min(desiredHeight, Math.Max(34.0, num8 - num9));
			if (double.IsNaN(list.Height) || Math.Abs(list.Height - num10) > 0.5)
			{
				list.Height = num10;
			}
			bool flag = (double)rows.Count * 34.0 > num10 + 0.5;
			ScrollBarVisibility scrollBarVisibility = (flag ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
			ScrollMode scrollMode = (flag ? ScrollMode.Enabled : ScrollMode.Disabled);
			if (ScrollViewer.GetVerticalScrollBarVisibility(list) != scrollBarVisibility)
			{
				ScrollViewer.SetVerticalScrollBarVisibility(list, scrollBarVisibility);
			}
			if (ScrollViewer.GetVerticalScrollMode(list) != scrollMode)
			{
				ScrollViewer.SetVerticalScrollMode(list, scrollMode);
			}
			empty.Visibility = ((rows.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
			up.IsEnabled = !busy && !completed && list.SelectedIndex > 0;
			down.IsEnabled = !busy && !completed && list.SelectedIndex >= 0 && list.SelectedIndex < rows.Count - 1;
			remove.IsEnabled = !busy && !completed && list.SelectedIndex >= 0;
		}
		void Visit(UIElement element, bool enabled)
		{
			if ((object)element != stop && (object)element != openFolder && (object)element != replacePanel)
			{
				if (element is Control control)
				{
					control.IsEnabled = enabled;
				}
				if (element is Panel panel)
				{
					{
						foreach (UIElement child2 in panel.Children)
						{
							Visit(child2, enabled);
						}
						return;
					}
				}
				if (element is Border { Child: { } child })
				{
					Visit(child, enabled);
				}
			}
		}
		static string Xml(string value)
		{
			return SecurityElement.Escape(value);
		}
	}

	private async Task WaitForAssemblyOutputAsync()
	{
		while (!_shutdownRequested && (_assemblyBusy || _assemblyCompletionPending || _assemblyCompletionDialog != null))
		{
			await Task.Delay(25);
		}
	}

	private async Task<List<string>> ExportAssemblyAsync(AssemblyRow[] rows, bool split, int mode, string parameter, string outputFolder, string template, bool labels, bool bookmarks, bool sourceBookmarks, bool separators, CancellationToken cancellation, Action<string>? progress = null, Action<OutputProgress>? taskProgress = null, int? rasterDpi = null, AssemblyMergeDestination.Approval? mergeApproval = null, Action<string>? onRetainedBackup = null)
	{
		Directory.CreateDirectory(outputFolder);
		List<PdfDocument> copies = new List<PdfDocument>();
		List<PdfAssemblyInput> inputs = new List<PdfAssemblyInput>();
		List<(string Name, byte[] Bytes)> payloads = new List<(string, byte[])>();
		using (await PdfiumGate.EnterAsync(cancellation))
		{
			try
			{
				int loaded = 0;
				foreach (AssemblyRow row in rows)
				{
					if (_shutdownRequested)
					{
						throw new OperationCanceledException();
					}
					taskProgress?.Invoke(new OutputProgress(UiText.LF($"读取来源 PDF：{loaded}/{rows.Length}"), loaded, rows.Length));
					cancellation.ThrowIfCancellationRequested();
					string sourceName = System.IO.Path.GetFileName(row.Path);
					try
					{
						TabSession? session = _book.FindByPath(row.Path);
						PdfDocument copy = session?.Doc is { IsDisposed: false } doc
							? ReadOnlySnapshot(doc, session)
							: await Task.Run(() => new PdfDocument(row.Path), cancellation);
						copies.Add(copy);
						if (copy.HasSignatures)
						{
							throw new IOException(UiText.L("含证书签名的来源暂不支持合并或拆分；请先准备确认过外观的静态副本。"));
						}
						int[] pages = PdfAssembly.ParsePages(row.Range, copy.PageCount);
						if (row.Reverse)
						{
							Array.Reverse(pages);
						}
						inputs.Add(new PdfAssemblyInput(copy, pages, System.IO.Path.GetFileNameWithoutExtension(sourceName), row.Rotation)
						{
							PageRotations = row.PageRotations
						});
					}
					catch (Exception error) when (error is not OperationCanceledException)
					{
						throw new IOException(UiText.L(error.Message) + Environment.NewLine + UiText.L("源文件") + ": " + sourceName, error);
					}
					loaded++;
					taskProgress?.Invoke(new OutputProgress(UiText.LF($"读取来源 PDF：{loaded}/{rows.Length}"), loaded, rows.Length));
				}
				await Task.Run(() =>
				{
					if (!split)
					{
						byte[] array2;
						if (rasterDpi.HasValue)
						{
							int valueOrDefault = rasterDpi.GetValueOrDefault();
							array2 = PdfAssemblyRaster.Combine(inputs, valueOrDefault, labels, bookmarks, sourceBookmarks, separators, cancellation, (int done, int total) =>
							{
								taskProgress?.Invoke(new OutputProgress(UiText.LF($"生成纯图页面：{done}/{total}"), done, total));
							}, (int done, int total) =>
							{
								taskProgress?.Invoke(new OutputProgress(UiText.LF($"渲染图像分块：{done}/{total}"), done, total));
							});
						}
						else
						{
							array2 = PdfAssembly.Combine(inputs, labels, bookmarks, sourceBookmarks, separators, cancellation, (int done, int total) =>
							{
								taskProgress?.Invoke(new OutputProgress(UiText.LF($"合并页面：{done}/{total}"), done, total));
							});
						}
						byte[] item = array2;
						payloads.Add((template, item));
						return;
					}
					foreach (PdfAssemblyInput source in inputs)
					{
						cancellation.ThrowIfCancellationRequested();
						taskProgress?.Invoke(new OutputProgress(UiText.L("正在计算拆分范围…")));
						// Only bookmark splitting needs a serialized source for range discovery.
						List<PdfSplitPart> list = mode switch
						{
							0 or 1 => PdfAssembly.ByLabels(source.Pages, ReadLabels(), groupIdentical: mode == 1),
							2 => PdfAssembly.ByBookmarks(source.Pages, ReadBookmarks(), int.Parse(parameter)),
							3 => PdfAssembly.ByCount(source.Pages, int.Parse(parameter)),
							4 => PdfAssembly.ByRanges(source.Pages, source.Document.PageCount, parameter),
							5 => SizeParts(source, parameter, labels, bookmarks, cancellation),
							_ => throw new FormatException(UiText.L("请选择拆分方式。")),
						};

						string[] ReadLabels()
						{
							var result = new string[source.Document.PageCount];
							foreach (int page in source.Pages)
							{
								cancellation.ThrowIfCancellationRequested();
								if (result[page] != null) continue;
								string label = source.Document.GetPageLabel(page);
								result[page] = string.IsNullOrEmpty(label) ? (page + 1).ToString() : label;
							}
							return result;
						}

						List<OutlineItem> ReadBookmarks()
						{
							using var stream = new MemoryStream();
							if (!PdfiumSave.SaveTo(source.Document.DocPtr, stream).ok)
								throw new IOException(UiText.L("读取书签失败。"));
							cancellation.ThrowIfCancellationRequested();
							return PdfOutlineWriter.ReadPageOutlines(stream.ToArray());
						}

						if (list.Count == 0)
						{
							throw new IOException(UiText.L("没有可拆分的页面。"));
						}
						int num2 = 0;
						foreach (PdfSplitPart item4 in list)
						{
							cancellation.ThrowIfCancellationRequested();
							num2++;
							progress?.Invoke(UiText.LF($"处理 {source.Name}：{num2}/{list.Count}…"));
							taskProgress?.Invoke(new OutputProgress(UiText.LF($"拆分文件：{num2 - 1}/{list.Count}"), num2 - 1, list.Count));
							string outputName = mode == 0 ? item4.Name :
								template.Replace("{文件名}", source.Name).Replace("{名称}", item4.Name).Replace("{序号}", num2.ToString())
									.Replace("{起页}", (item4.Pages.Min() + 1).ToString())
									.Replace("{止页}", (item4.Pages.Max() + 1).ToString());
							byte[] item3 = PdfAssembly.Combine(new PdfAssemblyInput[1] { source with
							{
								Pages = item4.Pages
							} }, labels, bookmarks, sourceBookmarks: false, separators: false, cancellation);
							payloads.Add((outputName, item3));
							taskProgress?.Invoke(new OutputProgress(UiText.LF($"拆分文件：{num2}/{list.Count}"), num2, list.Count));
							if (((IEnumerable<(string, byte[])>)payloads).Sum((Func<(string, byte[]), long>)(((string Name, byte[] Bytes) p) => p.Bytes.Length)) > 536870912)
							{
								throw new IOException(UiText.L("本批次输出超过 512 MB，请缩小页范围或分批处理。"));
							}
						}
					}
				}, cancellation);
			}
			finally
			{
				foreach (PdfDocument item5 in copies)
				{
					item5.Dispose();
				}
			}
		}
		cancellation.ThrowIfCancellationRequested();
		taskProgress?.Invoke(new OutputProgress(UiText.L("正在保存输出文件…")));
		if (mergeApproval != null)
		{
			if (_book.FindByPath(mergeApproval.Path)?.Doc != null)
			{
				throw new IOException(UiText.L("合并输出不能覆盖来源文件或已打开的文档。请选择其他文件名或目录。"));
			}
			return await Task.Run(() => AssemblyMergeDestination.Publish(mergeApproval, payloads.Single().Bytes, cancellation, (int done, int total) =>
			{
				taskProgress?.Invoke(new OutputProgress(UiText.LF($"保存文件：{done}/{total}"), done, total));
			}, null, null, onRetainedBackup), cancellation);
		}
		return await Task.Run(() => WriteAssemblyOutputs(outputFolder, payloads, cancellation, (int done, int total) =>
		{
			taskProgress?.Invoke(new OutputProgress(UiText.LF($"保存文件：{done}/{total}"), done, total));
		}), cancellation);
	}

	private static List<PdfSplitPart> SizeParts(PdfAssemblyInput source, string parameter, bool labels, bool bookmarks, CancellationToken cancellation)
	{
		if (!double.TryParse(parameter, out var result) || !double.IsFinite(result) || result <= 0.0 || result > 2048.0)
		{
			throw new FormatException(UiText.L("请输入大于零且不超过 2048 的 MB 大小。"));
		}
		long num = (long)(result * 1024.0 * 1024.0);
		List<PdfSplitPart> list = new List<PdfSplitPart>();
		int num4;
		for (int i = 0; i < source.Pages.Length; i += num4)
		{
			int num2 = 1;
			int num3 = source.Pages.Length - i;
			num4 = 1;
			while (num2 <= num3)
			{
				cancellation.ThrowIfCancellationRequested();
				int num5 = (num2 + num3) / 2;
				if (PdfAssembly.Combine(new PdfAssemblyInput[1] { source with
				{
					Pages = source.Pages.Skip(i).Take(num5).ToArray()
				} }, labels, bookmarks, sourceBookmarks: false, separators: false, cancellation).Length <= num)
				{
					num4 = num5;
					num2 = num5 + 1;
				}
				else
				{
					num3 = num5 - 1;
				}
			}
			list.Add(new PdfSplitPart((list.Count + 1).ToString(), source.Pages.Skip(i).Take(num4).ToArray()));
		}
		return list;
	}

	private static List<string> WriteAssemblyOutputs(string folder, List<(string Name, byte[] Bytes)> payloads, CancellationToken cancellation, Action<int, int>? progress = null)
	{
		string fullPath = System.IO.Path.GetFullPath(folder);
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		List<(string, string, byte[])> list = new List<(string, string, byte[])>();
		List<(string, byte[])> list2 = new List<(string, byte[])>();
		try
		{
			foreach (var payload in payloads)
			{
				cancellation.ThrowIfCancellationRequested();
				string name;
				if (!payload.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
				{
					(name, _) = payload;
				}
				else
				{
					string item = payload.Name;
					name = item.Substring(0, item.Length - 4);
				}
				string text = PdfAssembly.SafeFileName(name);
				string text2 = System.IO.Path.Combine(fullPath, text + ".pdf");
				int num = 2;
				while (File.Exists(text2) || Directory.Exists(text2) || !hashSet.Add(text2))
				{
					text2 = System.IO.Path.Combine(fullPath, $"{text} ({num++}).pdf");
				}
				string text3 = System.IO.Path.Combine(fullPath, ".lypdf-" + Guid.NewGuid().ToString("N") + ".tmp");
				list.Add((text3, text2, payload.Bytes));
				using FileStream fileStream = new FileStream(text3, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				for (int i = 0; i < payload.Bytes.Length; i += 1048576)
				{
					cancellation.ThrowIfCancellationRequested();
					fileStream.Write(payload.Bytes, i, Math.Min(1048576, payload.Bytes.Length - i));
				}
				fileStream.Flush(flushToDisk: true);
			}
			cancellation.ThrowIfCancellationRequested();
			foreach (var item2 in list)
			{
				cancellation.ThrowIfCancellationRequested();
				File.Move(item2.Item1, item2.Item2, overwrite: false);
				list2.Add((item2.Item2, item2.Item3));
				progress?.Invoke(list2.Count, list.Count);
			}
			return list2.Select(((string Target, byte[] Bytes) p) => p.Target).ToList();
		}
		catch
		{
			foreach (var item3 in list2)
			{
				if (File.Exists(item3.Item1) && File.ReadAllBytes(item3.Item1).SequenceEqual(item3.Item2))
				{
					File.Delete(item3.Item1);
				}
			}
			throw;
		}
		finally
		{
			foreach (var item4 in list)
			{
				if (File.Exists(item4.Item1))
				{
					File.Delete(item4.Item1);
				}
			}
		}
	}

	private void InitFileDrop()
	{
		RootGrid.AddHandler(UIElement.DragOverEvent, new DragEventHandler(RootGrid_DragOver), handledEventsToo: true);
		RootGrid.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(RootGrid_DragOver), handledEventsToo: true);
		RootGrid.AddHandler(UIElement.DropEvent, new DragEventHandler(RootGrid_Drop), handledEventsToo: true);
		UIElement[] array = new UIElement[5] { RootGrid, Scroller, ContentHost, SidePanel, StartPage };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].AllowDrop = true;
		}
		_shellFileDrop = new Win32ShellFileDrop(WindowNative.GetWindowHandle(this), (string[] paths) =>
		{
			DispatcherQueue.TryEnqueue(async () =>
			{
				if (TryDropIntoAssembly(paths) || FileDropBlocked)
				{
					return;
				}
				try
				{
					if (await OpenDroppedPdfsAsync(paths) == 0)
					{
						TxtStatus.Text = UiText.L("请拖入有效 PDF 文件。");
					}
				}
				catch (Exception ex)
				{
					TxtStatus.Text = UiText.L("拖入打开失败：") + ex.Message;
				}
			});
		});
		Closed += (object _, WindowEventArgs _) =>
		{
			_shellFileDrop?.Dispose();
		};
	}

	private bool TryDropIntoAssembly(IEnumerable<string> paths)
	{
		if (!_shutdownRequested && !_closePromptActive && !_assemblyBusy)
		{
			ContentDialog assemblyDialog = _assemblyDialog;
			if ((object)assemblyDialog != null && assemblyDialog.IsLoaded && _assemblyDropReceiver != null)
			{
				try
				{
					_assemblyDropReceiver(paths);
				}
				catch (Exception ex)
				{
					TxtStatus.Text = UiText.L("添加文件失败：") + ex.Message;
				}
				return true;
			}
		}
		return false;
	}
}
