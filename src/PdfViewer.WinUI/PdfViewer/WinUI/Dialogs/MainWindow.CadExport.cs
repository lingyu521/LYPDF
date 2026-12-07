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
	private ModelessDialogWindow? _cadExportWindow;
	private CadConversionWorkerClient? _cadWorkerProbeClient;

	private async void MenuExportCad_Click(object sender, RoutedEventArgs e)
	{
		await ShowCadExportAsync();
	}

	private async Task ShowCadExportAsync()
	{
		if (_shutdownRequested || _closePromptActive)
		{
			return;
		}
		if (_cadExportOpening || _cadExportDialog != null || _cadExportBusy)
		{
			_cadExportWindow?.Activate();
			TxtStatus.Text = UiText.L("CAD 导出窗口正在打开或已打开。");
			Logger.Info("[CAD] Duplicate open ignored; preparing=" + _cadExportPreparing + " busy=" + _cadExportBusy);
			return;
		}
		if (DialogHost.IsOpen)
		{
			TxtStatus.Text = UiText.L("请先关闭当前对话框，再打开 CAD 导出。");
			Logger.Info("[CAD] Open deferred because another modal dialog is active.");
			return;
		}
		_cadExportOpening = true;
		Logger.Info("[CAD] Export menu invoked.");
		try
		{
			await ShowCadExportCoreAsync();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			TxtStatus.Text = UiText.L("CAD 导出失败：") + CadFailureText(ex2);
			Logger.Warn("[CAD] dialog: " + ex2);
		}
		finally
		{
			_cadExportOpening = false;
		}
	}

	private async Task ShowCadExportCoreAsync()
	{
		FinishInlineText();
		bool flag = _contentTextEditor != null;
		if (flag)
		{
			flag = !(await CompleteContentTextAsync());
		}
		if (flag)
		{
			Logger.Info("[CAD] Open stopped because inline text could not be committed: " + TxtStatus.Text);
			return;
		}
		PdfDocument document = _doc;
		if (document == null || document.IsDisposed)
		{
			TxtStatus.Text = UiText.L("请先打开 PDF。");
			return;
		}
		TabSession session = _s;
		int currentPage = _page;
		int[] sourceSelection = ThumbList.SelectedItems.OfType<ThumbItem>().Select(item => item.Page).Distinct().Order().ToArray();
		int contentVersion = document.ContentVersion;
		CadPage[] pageFrames = Array.Empty<CadPage>();
		bool preparing = true;
		bool metadataReady = false;
		ComboBox scope = OutputChoice(UiText.L("页面范围"), UiText.L("所有页"), UiText.L("当前页"), UiText.L("指定页"), UiText.L("缩略图选中页"));
		scope.Tag = "cadScope";
		TextBox range = new TextBox
		{
			Header = UiText.L("页序号（如 1-3,5,8）"),
			Text = (currentPage + 1).ToString(),
			IsEnabled = false,
			Tag = "cadPages"
		};
		ComboBox format = OutputChoice(UiText.L("CAD 格式"), "DWG", "DXF");
		format.Tag = "cadFormat";
		ComboBox version = OutputChoice(UiText.L("CAD 版本"), "2018", "2013");
		version.Tag = "cadVersion";
		NumberBox scale = new NumberBox
		{
			Header = UiText.L("输出比例 1:N（N=1 为纸面原尺寸）"),
			Value = 1.0,
			Minimum = 1E-06,
			Maximum = 1000000.0,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
			Tag = "cadScale"
		};
		ComboBox arrangement = OutputChoice(UiText.L("模型空间排版"), UiText.L("自动网格"), UiText.L("横向排列"), UiText.L("纵向排列"));
		arrangement.Tag = "cadArrangement";
		NumberBox columns = new NumberBox
		{
			Header = UiText.L("每行张数（0 为自动）"),
			Value = 0.0,
			Minimum = 0.0,
			Maximum = 10000.0,
			SmallChange = 1.0,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
			Tag = "cadColumns"
		};
		NumberBox gap = new NumberBox
		{
			Header = UiText.L("页间距（纸面毫米）"),
			Value = 20.0,
			Minimum = 0.0,
			Maximum = 100000.0,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
			Tag = "cadGap"
		};
		CheckBox weights = new CheckBox
		{
			Content = UiText.L("忽略导出线宽"),
			IsChecked = true,
			Tag = "cadIgnoreLineWeights"
		};
		CheckBox blocks = new CheckBox
		{
			Content = UiText.L("每页生成独立块"),
			IsChecked = true,
			Tag = "cadPageBlocks"
		};
		CheckBox visible = new CheckBox
		{
			Content = UiText.L("仅导出当前可见图层内容"),
			Tag = "cadVisibleOnly"
		};
		string pdfDirectory = System.IO.Path.GetDirectoryName(document.FilePath) ?? "";
		string customDirectory = pdfDirectory;
		ComboBox location = OutputChoice(UiText.L("保存位置"), UiText.L("与 PDF 同目录"), UiText.L("指定目录"));
		location.Tag = "cadOutputLocation";
		TextBox folder = new TextBox
		{
			Text = pdfDirectory,
			IsReadOnly = true,
			MinWidth = 0.0,
			Tag = "cadOutputFolder"
		};
		AutomationProperties.SetName(folder, UiText.L("输出目录"));
		Button browse = new Button
		{
			Content = UiText.L("浏览…"),
			IsEnabled = false,
			VerticalAlignment = VerticalAlignment.Bottom,
			Tag = "cadBrowseFolder"
		};
		bool changingLocation = false;
		location.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			changingLocation = true;
			folder.Text = ((location.SelectedIndex == 0) ? pdfDirectory : customDirectory);
			folder.IsReadOnly = location.SelectedIndex == 0;
			browse.IsEnabled = location.SelectedIndex == 1;
			changingLocation = false;
		};
		folder.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			if (!changingLocation && location.SelectedIndex == 1)
			{
				customDirectory = folder.Text;
			}
			ToolTipService.SetToolTip(folder, folder.Text);
		};
		browse.Click += (object _, RoutedEventArgs _) =>
		{
			nint owner = _cadExportWindow?.Handle ?? 0;
			string text = Win32FileDialog.OpenFile(owner != 0 ? owner : WindowNative.GetWindowHandle(this), folder.Text, UiText.L("目录"), "*", UiText.L("选择输出目录"), pickFolder: true);
			if (text != null)
			{
				folder.Text = text;
			}
		};
		TextBox name = new TextBox
		{
			Header = UiText.L("文件名（不含扩展名）"),
			Text = System.IO.Path.GetFileNameWithoutExtension(document.FilePath),
			Tag = "cadOutputName"
		};
		TextBlock summary = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption,
			Tag = "cadLayoutSummary"
		};
		TextBlock status = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			IsTextSelectionEnabled = true,
			Tag = "cadStatus"
		};
		ProgressBar progressBar = new ProgressBar
		{
			Minimum = 0.0,
			Maximum = 100.0,
			Height = 5.0,
			Visibility = Visibility.Collapsed,
			Tag = "cadProgress"
		};
		TextBlock progressText = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption,
			Visibility = Visibility.Collapsed,
			Tag = "cadProgressText"
		};
		TextBox resultPath = ResultPath("cadResultPath", UiText.L("CAD 文件"));
		TextBox reportPath = ResultPath("cadReportPath", UiText.L("转换报告："));
		Button stop = new Button
		{
			Content = UiText.L("取消输出"),
			Visibility = Visibility.Collapsed,
			Tag = "cadCancel"
		};
		Button openFolder = new Button
		{
			Content = UiText.L("打开输出目录"),
			Visibility = Visibility.Collapsed,
			Tag = "cadOpenFolder"
		};
		Canvas canvas = new Canvas
		{
			Width = 280.0,
			Height = 280.0,
			Tag = "cadLayoutPreview"
		};
		StackPanel preview = new StackPanel
		{
			Spacing = 8.0,
			MaxWidth = 300.0,
			VerticalAlignment = VerticalAlignment.Top
		};
		preview.Children.Add(new TextBlock
		{
			Text = UiText.L("排版示意"),
			FontSize = UiTypography.Body
		});
		Viewbox child = new Viewbox
		{
			Child = canvas,
			Stretch = Stretch.Uniform,
			MaxHeight = 280.0
		};
		preview.Children.Add(new Border
		{
			Child = child,
			Padding = new Thickness(8.0),
			BorderThickness = new Thickness(1.0),
			BorderBrush = new SolidColorBrush(Colors.Gray)
		});
		preview.Children.Add(new TextBlock
		{
			Text = UiText.L("页面在 CAD 模型空间内按纸面边框排版，边框单独成层。模型单位为毫米，Z=0。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 10.0
		};
		stackPanel.Children.Add(OutputRow(scope, range));
		stackPanel.Children.Add(OutputRow(format, version));
		stackPanel.Children.Add(scale);
		stackPanel.Children.Add(OutputRow(arrangement, columns));
		stackPanel.Children.Add(gap);
		stackPanel.Children.Add(OutputRow(weights, blocks));
		stackPanel.Children.Add(visible);
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("保留 PDF 图层结构，图元颜色均为 ByLayer；图层主色统一匹配 ACI 索引色，纯黑和纯白使用 7 号色。颜色近似可能存在色差，图片像素保持原色。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("优先匹配原字体；缺失中文使用宋体，西文使用 Arial，并创建 CAD 文字样式。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("替换字体可能改变字形。无法可靠转换的局部内容保留为透明图片，报告列出原因；图片资源目录须与 CAD 一起复制。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("每次最多转换 100 万个对象及 256 MiB 解码图片。复杂图纸超限时请选择较少页面分批输出。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		Grid grid = OutputRow(folder, browse);
		grid.ColumnDefinitions[1].Width = GridLength.Auto;
		Grid item = OutputRow(location, name);
		StackPanel stackPanel2 = new StackPanel
		{
			Spacing = 6.0,
			Tag = "cadOutputSettings"
		};
		stackPanel2.Children.Add(item);
		stackPanel2.Children.Add(grid);
		Grid panel = new Grid
		{
			ColumnSpacing = 18.0
		};
		panel.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(280.0)
		});
		panel.ColumnDefinitions.Add(new ColumnDefinition());
		panel.Children.Add(preview);
		ScrollViewer scrollViewer = new ScrollViewer
		{
			Content = stackPanel,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Tag = "cadParameterScroll"
		};
		Grid.SetColumn(scrollViewer, 1);
		panel.Children.Add(scrollViewer);
		Grid grid2 = new Grid
		{
			RowSpacing = 6.0
		};
		grid2.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid2.RowDefinitions.Add(new RowDefinition());
		grid2.Children.Add(summary);
		Grid.SetRow(panel, 1);
		grid2.Children.Add(panel);
		StackPanel resultPanel = new StackPanel
		{
			Spacing = 4.0,
			Visibility = Visibility.Collapsed,
			Tag = "cadResultPanel"
		};
		resultPanel.Children.Add(ResultRow(UiText.L("CAD 文件"), resultPath));
		resultPanel.Children.Add(ResultRow(UiText.L("转换报告："), reportPath));
		StackPanel stackPanel3 = new StackPanel
		{
			Spacing = 6.0
		};
		stackPanel3.Children.Add(progressText);
		stackPanel3.Children.Add(progressBar);
		stackPanel3.Children.Add(new ScrollViewer
		{
			Content = status,
			MaxHeight = 64.0,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
		});
		stackPanel3.Children.Add(resultPanel);
		StackPanel stackPanel4 = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 10.0
		};
		stackPanel4.Children.Add(stop);
		stackPanel4.Children.Add(openFolder);
		stackPanel3.Children.Add(stackPanel4);
		var workspaceRoot = new Grid { Background = ContractBrush("HeaderBg") };
		Grid body = new Grid
		{
			RowSpacing = 10.0,
			MinWidth = 0.0,
			Height = Math.Max(250.0, Math.Min(600.0, DialogHost.ComputeMaxHeight(RootGrid.XamlRoot, 64.0) - 156.0))
		};
		body.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		body.RowDefinitions.Add(new RowDefinition());
		body.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		body.Children.Add(stackPanel2);
		Grid.SetRow(grid2, 1);
		body.Children.Add(grid2);
		Grid.SetRow(stackPanel3, 2);
		body.Children.Add(stackPanel3);
		ContentDialog dialog = new ContentDialog
		{
			Content = body,
			PrimaryButtonText = UiText.L("开始导出 CAD"),
			CloseButtonText = UiText.L("关闭"),
			PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
			DefaultButton = ContentDialogButton.None,
			IsPrimaryButtonEnabled = false
		};
		dialog.Resources["ContentDialogMaxWidth"] = 1150.0;
		dialog.Resources["ContentDialogMinWidth"] = Math.Max(320.0, Math.Min(1050.0, (RootGrid.XamlRoot?.Size.Width ?? 1100.0) - 64.0));
		MovableDialog.DragState drag = MovableDialog.Enable(dialog, UiText.L("导出 CAD（DWG/DXF）"));
		LocalScrollDialog.Enable(dialog);
		ScrollViewer globalScroll = null;
		double chromeHeight = 156.0;
		bool sizing = false;
		dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			DependencyObject parent = VisualTreeHelper.GetParent(body);
			while (parent != null && (object)parent != dialog)
			{
				if (parent is ScrollViewer scrollViewer2 && (object)globalScroll == null)
				{
					globalScroll = scrollViewer2;
				}
				parent = VisualTreeHelper.GetParent(parent);
			}
			FitLayout();
		};
		body.LayoutUpdated += (object? _, object _) =>
		{
			FitLayout();
		};
		_cadExportDialog = dialog;
		var exportWindow = new ModelessDialogWindow(dialog, workspaceRoot, UiText.L("导出 CAD（DWG/DXF）"));
		_cadExportWindow = exportWindow;
		_cadExportLastResult = null;
		CancellationTokenSource cancel = new CancellationTokenSource();
		bool running;
		bool completed;
		bool closeAfterCancel = false;
		CancellationTokenSource? jobCancellation = null;
		try
		{
			_cadExportCancel = cancel;
			running = false;
			completed = false;
			scope.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
			{
				range.IsEnabled = scope.SelectedIndex == 2;
				RefreshPreview();
			};
			ComboBox[] array = new ComboBox[3] { format, version, arrangement };
			for (int num = 0; num < array.Length; num++)
			{
				array[num].SelectionChanged += (object _, SelectionChangedEventArgs _) =>
				{
					columns.IsEnabled = arrangement.SelectedIndex == 0;
					RefreshPreview();
				};
			}
			NumberBox[] array2 = new NumberBox[3] { scale, columns, gap };
			for (int num = 0; num < array2.Length; num++)
			{
				array2[num].ValueChanged += (NumberBox _, NumberBoxValueChangedEventArgs _) =>
				{
					RefreshPreview();
				};
			}
			range.TextChanged += (object _, TextChangedEventArgs _) =>
			{
				RefreshPreview();
			};
			RefreshPreview();
			dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
			{
				_cadExportPreparationTask = PreparePagesAsync();
			};
			stop.Click += (object _, RoutedEventArgs _) =>
			{
				if (running) jobCancellation?.Cancel();
				else if (preparing) cancel.Cancel();
				if (preparing | running)
				{
					status.Text = UiText.L("正在取消，请稍候…");
					progressText.Text = status.Text;
					stop.IsEnabled = false;
				}
			};
			openFolder.Click += (object _, RoutedEventArgs _) =>
			{
				CadExportResult cadExportLastResult = _cadExportLastResult;
				if ((object)cadExportLastResult != null)
				{
					Process.Start(new ProcessStartInfo(System.IO.Path.GetDirectoryName(cadExportLastResult.OutputPath))
					{
						UseShellExecute = true
					});
				}
			};
			dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs args) =>
			{
				if (preparing)
				{
					cancel.Cancel();
				}
				if (running)
				{
					args.Cancel = true;
					closeAfterCancel = true;
					jobCancellation?.Cancel();
					status.Text = UiText.L("正在取消，请稍候…");
				}
			};
			dialog.PrimaryButtonClick += async (ContentDialog _, ContentDialogButtonClickEventArgs args) =>
			{
				Logger.Info($"[CAD] Confirmation received: ready={metadataReady} preparing={preparing} running={running} completed={completed} cancelled={cancel.IsCancellationRequested}");
				ContentDialogButtonClickDeferral deferral = args.GetDeferral();
				args.Cancel = true;
				if ((!metadataReady | preparing | running | completed) || cancel.IsCancellationRequested)
				{
					deferral.Complete();
					return;
				}
				try
				{
					Logger.Info("[CAD] Export confirmation invoked.");
					CadExportOptions cadExportOptions = Options();
					string text = name.Text.Trim();
					bool flag2 = text.Length == 0;
					if (!flag2)
					{
						bool flag3 = ((text == "." || text == ".."));
						flag2 = flag3;
					}
					if (flag2 || text.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
					{
						throw new ArgumentException(UiText.L("请输入有效的文件名前缀。"));
					}
					string target = System.IO.Path.Combine(System.IO.Path.GetFullPath(((location.SelectedIndex == 0) ? pdfDirectory : folder.Text).Trim()), text + ((cadExportOptions.Format == CadExportFormat.Dwg) ? ".dwg" : ".dxf"));
					using var job = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
					jobCancellation = job;
					running = (_cadExportBusy = true);
					stop.IsEnabled = true;
					dialog.IsPrimaryButtonEnabled = false;
					InputsEnabled(enabled: false);
					stop.Visibility = Visibility.Visible;
					status.Text = "";
					progressText.Text = UiText.L("正在检查 CAD 输出位置…");
					progressText.Visibility = Visibility.Visible;
					progressBar.Value = 0.0;
					progressBar.IsIndeterminate = true;
					progressBar.Visibility = Visibility.Visible;
					resultPanel.Visibility = Visibility.Collapsed;
					openFolder.Visibility = Visibility.Collapsed;
					Progress<CadProgress> progress = new Progress<CadProgress>((CadProgress value) =>
					{
						if (running && !job.IsCancellationRequested)
						{
							UpdateProgress(value);
						}
					});
					_cadExportTask = ExportCadSnapshotAsync(document, session, contentVersion, target, cadExportOptions, progress, job.Token);
					await _cadExportTask;
					completed = true;
					openFolder.Visibility = Visibility.Visible;
					CadExportResult cadExportLastResult = _cadExportLastResult;
					status.Text = UiText.LF($"已导出 {cadExportLastResult.Pages.Count} 页、{cadExportLastResult.EntityCount} 个 CAD 对象；{cadExportLastResult.Warnings.Count} 项提示。");
					resultPath.Text = cadExportLastResult.OutputPath;
					reportPath.Text = cadExportLastResult.ReportPath;
					resultPanel.Visibility = Visibility.Visible;
					progressBar.IsIndeterminate = false;
					progressBar.Value = 100.0;
					progressText.Text = UiText.L("导出完成");
					TxtStatus.Text = status.Text;
					dialog.PrimaryButtonText = UiText.L("导出完成");
				}
				catch (OperationCanceledException)
				{
					StopProgress();
					status.Text = UiText.L("CAD 导出已取消。");
				}
				catch (Exception ex3)
				{
					StopProgress();
					status.Text = UiText.L("CAD 导出失败：") + CadFailureText(ex3);
					Logger.Warn("[CAD] " + ex3);
				}
				finally
				{
					running = (_cadExportBusy = false);
					jobCancellation = null;
					_cadExportTask = null;
					bool sourceAvailable = !document.IsDisposed && session.Doc == document && document.ContentVersion == contentVersion;
					bool canStartAgain = !completed && !cancel.IsCancellationRequested && sourceAvailable;
					InputsEnabled(canStartAgain);
					stop.Visibility = Visibility.Collapsed;
					dialog.IsPrimaryButtonEnabled = canStartAgain;
					if (!completed && !sourceAvailable && !closeAfterCancel)
						status.Text += " " + UiText.L("源标签已关闭或文档已变更，请关闭此窗口后重新开始导出。");
					deferral.Complete();
					if (closeAfterCancel) DispatcherQueue.TryEnqueue(dialog.Hide);
				}
			};
			try
			{
				await exportWindow.ShowAsync(this, RootGrid.ActualTheme);
			}
			finally
			{
				cancel.Cancel();
				Task cadExportPreparationTask = _cadExportPreparationTask;
				if (cadExportPreparationTask != null)
				{
					try
					{
						await cadExportPreparationTask;
					}
					catch (Exception ex)
					{
						Logger.Warn("[CAD] Preparation cleanup: " + ex.Message);
					}
				}
				_cadExportPreparationTask = null;
				_cadExportPreparing = false;
				_cadExportDialog = null;
				_cadExportWindow = null;
				_cadExportCancel = null;
			}
		}
		finally
		{
			if (cancel != null)
			{
				((IDisposable)cancel).Dispose();
			}
		}
		void FitLayout()
		{
			if (sizing)
			{
				return;
			}
			sizing = true;
			try
			{
				FrameworkElement surface = drag.Surface;
				if ((object)surface != null && surface.ActualHeight > 0.0 && (object)globalScroll != null && globalScroll.ViewportHeight > 0.0)
				{
					double num2 = surface.ActualHeight - globalScroll.ViewportHeight;
					if (double.IsFinite(num2) && num2 >= 64.0 && num2 <= 400.0)
					{
						chromeHeight = num2;
					}
				}
				if (!drag.HasUserSize)
				{
					double hostHeight = workspaceRoot.ActualHeight;
					double available = hostHeight > 0 ? hostHeight : DialogHost.ComputeMaxHeight(RootGrid.XamlRoot, 64.0);
					double num3 = Math.Max(230.0, available - chromeHeight);
					if (Math.Abs(body.Height - num3) > 0.5)
					{
						body.Height = num3;
					}
				}
				bool flag2 = body.ActualWidth >= 820.0 && panel.ActualHeight >= 280.0;
				preview.Visibility = ((!flag2) ? Visibility.Collapsed : Visibility.Visible);
				GridLength gridLength = (flag2 ? new GridLength(280.0) : new GridLength(0.0));
				if (panel.ColumnDefinitions[0].Width != gridLength)
				{
					panel.ColumnDefinitions[0].Width = gridLength;
				}
				panel.ColumnSpacing = (flag2 ? 18 : 0);
			}
			finally
			{
				sizing = false;
			}
		}
		void InputsEnabled(bool enabled)
		{
			Control[] array3 = new Control[15]
			{
				scope, range, format, version, scale, arrangement, columns, gap, weights, blocks,
				visible, location, folder, browse, name
			};
			for (int i = 0; i < array3.Length; i++)
			{
				array3[i].IsEnabled = enabled;
			}
			range.IsEnabled = enabled && scope.SelectedIndex == 2;
			columns.IsEnabled = enabled && arrangement.SelectedIndex == 0;
			browse.IsEnabled = enabled && location.SelectedIndex == 1;
		}
		CadExportOptions Options()
		{
			if (!double.IsFinite(columns.Value) || columns.Value != Math.Truncate(columns.Value))
			{
				throw new ArgumentException(UiText.L("每行张数必须为整数，0 表示自动。"));
			}
			if (!double.IsFinite(scale.Value) || scale.Value < 1E-06 || scale.Value > 1000000.0)
			{
				throw new ArgumentException(UiText.L("输出比例 N 必须在 0.000001–1000000 内。"));
			}
			if (!double.IsFinite(gap.Value) || gap.Value < 0.0 || gap.Value > 100000.0)
			{
				throw new ArgumentException(UiText.L("页间距必须在 0–100000 毫米内。"));
			}
			int[] array3;
			try
			{
				if (scope.SelectedIndex == 3)
				{
					array3 = ReferenceEquals(session, _book.Active)
						? ThumbList.SelectedItems.OfType<ThumbItem>().Select(item => item.Page).Distinct().Order().ToArray()
						: sourceSelection;
					if (array3.Length == 0)
						throw new ArgumentException(UiText.L("请先在缩略图中选中页面，或改用指定页范围。"));
				}
				else array3 = OutputPages(scope, range, currentPage, pageFrames.Length);
			}
			catch (FormatException)
			{
				throw new ArgumentException(UiText.LF($"请输入 1–{pageFrames.Length} 内的页码或范围，例如 1-5,8。"));
			}
			if (array3.Distinct().Count() != array3.Length)
			{
				throw new ArgumentException(UiText.L("导出页范围不能包含重复页面。"));
			}
			CadExportOptions cadExportOptions = new CadExportOptions
			{
				Pages = array3,
				Format = ((format.SelectedIndex != 0) ? CadExportFormat.Dxf : CadExportFormat.Dwg),
				Version = ((version.SelectedIndex == 0) ? CadDrawingVersion.R2018 : CadDrawingVersion.R2013),
				Scale = scale.Value,
				Arrangement = (CadArrangement)arrangement.SelectedIndex,
				Columns = (int)columns.Value,
				PageGapMm = gap.Value,
				IgnoreLineWeights = (weights.IsChecked == true),
				PageBlocks = (blocks.IsChecked == true),
				VisibleOnly = (visible.IsChecked == true)
			};
			CadLayout.Validate(cadExportOptions, pageFrames.Length);
			return cadExportOptions;
		}
		async Task PreparePagesAsync()
		{
			_cadExportPreparing = true;
			Stopwatch clock = Stopwatch.StartNew();
			status.Text = UiText.L("正在读取 CAD 导出页面信息…");
			progressText.Text = status.Text;
			progressText.Visibility = Visibility.Visible;
			progressBar.Value = 0.0;
			progressBar.IsIndeterminate = true;
			progressBar.Visibility = Visibility.Visible;
			stop.Visibility = Visibility.Visible;
			Logger.Info("[CAD] Page metadata preparation started.");
			try
			{
				using (await PdfiumGate.EnterAsync(cancel.Token))
				{
					ValidateDocument();
					pageFrames = await Task.Run(() => Enumerable.Range(0, document.PageCount).Select((int index) =>
					{
						cancel.Token.ThrowIfCancellationRequested();
						(double, double) tuple = CadSceneExtractor.PageSizeMm(document, index);
						return new CadPage(index, (index + 1).ToString(), tuple.Item1, tuple.Item2, Array.Empty<CadEntity>());
					}).ToArray(), cancel.Token);
					ValidateDocument();
				}
				preparing = false;
				metadataReady = true;
				StopProgress();
				RefreshPreview();
				Logger.Info($"[CAD] Page metadata ready: pages={pageFrames.Length} elapsedMs={clock.Elapsed.TotalMilliseconds:F1}");
			}
			catch (OperationCanceledException)
			{
				StopProgress();
				status.Text = UiText.L("CAD 导出已取消。");
				dialog.IsPrimaryButtonEnabled = false;
				Logger.Info("[CAD] Page metadata preparation cancelled.");
			}
			catch (Exception ex3)
			{
				StopProgress();
				status.Text = UiText.L("无法读取 CAD 导出页面：") + CadFailureText(ex3);
				TxtStatus.Text = status.Text;
				dialog.IsPrimaryButtonEnabled = false;
				Logger.Warn("[CAD] Page metadata preparation failed: " + ex3);
			}
			finally
			{
				preparing = false;
				_cadExportPreparing = false;
				stop.Visibility = Visibility.Collapsed;
			}
		}
		void RefreshPreview()
		{
			if (!metadataReady)
			{
				dialog.IsPrimaryButtonEnabled = false;
			}
			else if (!(running | completed) && !document.IsDisposed && session.Doc == document && document.ContentVersion == contentVersion)
			{
				if (!cancel.IsCancellationRequested)
				{
					try
					{
						CadExportOptions cadExportOptions = Options();
						CadPage[] array3 = cadExportOptions.Pages.Select((int index) => pageFrames[index]).ToArray();
						IReadOnlyList<CadPagePlacement> readOnlyList = CadLayout.Arrange(new CadScene(array3, Array.Empty<CadLayer>(), Array.Empty<CadWarning>()), cadExportOptions);
						double num2 = readOnlyList.Min((CadPagePlacement p) => p.X);
						double num3 = readOnlyList.Min((CadPagePlacement p) => p.Y);
						double num4 = readOnlyList.Max((CadPagePlacement p) => p.X + p.Width) - num2;
						double num5 = readOnlyList.Max((CadPagePlacement p) => p.Y + p.Height) - num3;
						double num6 = Math.Min(260.0 / Math.Max(1.0, num4), 260.0 / Math.Max(1.0, num5));
						canvas.Children.Clear();
						foreach (CadPagePlacement item2 in readOnlyList.Take(500))
						{
							double num7 = item2.Width * num6;
							double num8 = item2.Height * num6;
							Microsoft.UI.Xaml.Shapes.Rectangle rectangle = new Microsoft.UI.Xaml.Shapes.Rectangle
							{
								Width = num7,
								Height = num8,
								Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(byte.MaxValue, 107, 158, byte.MaxValue)),
								StrokeThickness = 1.0
							};
							double num9 = 10.0 + (item2.X - num2) * num6;
							double num10 = 10.0 + (num5 - (item2.Y - num3) - item2.Height) * num6;
							Canvas.SetLeft(rectangle, num9);
							Canvas.SetTop(rectangle, num10);
							canvas.Children.Add(rectangle);
							if (num7 > 20.0 && num8 > 18.0)
							{
								TextBlock textBlock = new TextBlock
								{
									Text = (array3[item2.PageIndex].SourcePage + 1).ToString(),
									FontSize = UiTypography.Caption
								};
								Canvas.SetLeft(textBlock, num9 + 3.0);
								Canvas.SetTop(textBlock, num10 + 2.0);
								canvas.Children.Add(textBlock);
							}
						}
						summary.Text = UiText.LF($"{readOnlyList.Count} 页，整体尺寸 {num4:F1} × {num5:F1} mm，比例 1:{cadExportOptions.Scale:G}。");
						status.Text = "";
						dialog.IsPrimaryButtonEnabled = true;
						return;
					}
					catch (Exception ex2)
					{
						canvas.Children.Clear();
						summary.Text = UiText.L("请检查页面范围、比例及排版参数。");
						status.Text = ex2.Message;
						dialog.IsPrimaryButtonEnabled = false;
						return;
					}
				}
				dialog.IsPrimaryButtonEnabled = false;
			}
		}
		static TextBox ResultPath(string tag, string caption)
		{
			TextBox box = new TextBox
			{
				IsReadOnly = true,
				TextWrapping = TextWrapping.Wrap,
				AcceptsReturn = true,
				FontSize = UiTypography.Caption,
				MinWidth = 0.0,
				MinHeight = 30.0,
				MaxHeight = 70.0,
				Padding = new Thickness(8.0, 4.0, 24.0, 4.0),
				Tag = tag
			};
			AutomationProperties.SetName(box, caption);
			ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Disabled);
			ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
			box.TextChanged += (object _, TextChangedEventArgs _) =>
			{
				ToolTipService.SetToolTip(box, caption + "\n" + box.Text);
			};
			return box;
		}
		static Grid ResultRow(string caption, TextBox path)
		{
			Grid grid3 = new Grid
			{
				ColumnSpacing = 8.0,
				ColumnDefinitions = 
				{
					new ColumnDefinition
					{
						Width = new GridLength(128.0)
					},
					new ColumnDefinition()
				},
				Children = { (UIElement)new TextBlock
				{
					Text = caption,
					FontSize = UiTypography.Caption,
					TextWrapping = TextWrapping.Wrap,
					VerticalAlignment = VerticalAlignment.Center
				} }
			};
			Grid.SetColumn(path, 1);
			grid3.Children.Add(path);
			return grid3;
		}
		void StopProgress()
		{
			progressBar.IsIndeterminate = false;
			progressBar.Visibility = Visibility.Collapsed;
			progressText.Visibility = Visibility.Collapsed;
		}
		void UpdateProgress(CadProgress value)
		{
			progressText.Text = CadProgressText(value);
			bool flag2 = value.TotalPages > 0;
			if (flag2)
			{
				string stage = value.Stage;
				bool flag3 = ((stage == "extract" || stage == "convert"));
				flag2 = flag3;
			}
			bool flag4 = flag2;
			progressBar.IsIndeterminate = !flag4;
			if (flag4)
			{
				progressBar.Value = Math.Clamp(100.0 * (double)value.CompletedPages / (double)value.TotalPages, 0.0, 100.0);
			}
		}
		void ValidateDocument()
		{
			cancel.Token.ThrowIfCancellationRequested();
			if (_shutdownRequested || _closePromptActive || document.IsDisposed || session.Doc != document || document.ContentVersion != contentVersion)
			{
				throw new IOException(UiText.L("原文档已改变，请重新开始输出。"));
			}
		}
	}

	private string CadProgressText(CadProgress progress)
	{
		string text = progress.Stage switch
		{
			"destination" => UiText.L("正在检查 CAD 输出位置…"), 
			"snapshot" => UiText.L("正在创建 CAD 导出快照…"), 
			"launch" => UiText.L("正在启动 CAD 转换组件…"), 
			"extract" => UiText.L("读取 PDF 图形"), 
			"convert" => UiText.L("转换 CAD 对象"), 
			"write" => UiText.L("保存 CAD 文件"), 
			"complete" => UiText.L("正在完成 CAD 输出"), 
			"commit" => UiText.L("保存 CAD 文件"), 
			"validate" => UiText.L("检查 CAD 文件"), 
			_ => UiText.L("正在转换 CAD"), 
		};
		bool flag;
		switch (progress.Stage)
		{
		case "destination":
		case "snapshot":
		case "launch":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			return text + " · " + UiText.LF($"{progress.CompletedPages}/{progress.TotalPages} 页，{progress.EntityCount} 个对象");
		}
		return text;
	}

	private string CadFailureText(Exception error)
	{
		if (!(error is CadConversionException ex))
		{
			return error.Message;
		}
		string result;
		switch (ex.Code)
		{
		case "entity_limit":
			result = UiText.L("对象数量超过本次转换上限，请选择较少页面分批导出。");
			break;
		case "image_budget":
		case "memory_budget":
			result = UiText.L("图片或内存用量超过本次转换上限，请选择较少页面分批导出。");
			break;
		case "complexity_limit":
			result = UiText.L("页面内容过于复杂，超过转换保护上限，请选择较少页面重试。");
			break;
		case "incomplete_content":
		case "unsupported_content":
			result = UiText.L("部分页面内容无法可靠转换，已停止输出以避免缺少内容。");
			break;
		case "hidden_layer_content":
			result = UiText.L("隐藏图层的特殊内容无法完整转换；请先显示所需图层，或选择仅导出当前可见图层内容。");
			break;
		case "pattern_content":
			result = UiText.L("所选页面包含当前无法可靠转换的 PDF 图案填充，请先简化副本或选择不含此填充的页面。");
			break;
		case "invalid_options":
		case "invalid_job":
			result = UiText.L("转换参数无效，请检查页面、比例和排版设置。");
			break;
		case "input_missing":
			result = UiText.L("导出快照已不可用，请关闭此对话框后重试。");
			break;
		case "component_missing":
		case "component_start_failed":
			result = UiText.L("CAD 转换组件缺失或无法启动，请使用完整的软件目录。");
			break;
		case "output_exists":
			result = UiText.L("CAD、报告或图片目录已存在，请修改文件名。");
			break;
		case "output_directory_missing":
			result = UiText.L("输出目录已不可用，请重新选择目录。");
			break;
		case "access_denied":
		case "output_io":
			result = UiText.L("无法写入输出目录，请检查目录权限和可用磁盘空间。");
			break;
		case "worker_start_timeout":
			result = UiText.L("CAD 转换进程启动超时，可重试本次导出。");
			break;
		case "worker_idle_timeout":
			result = UiText.L("CAD 转换长时间没有进度，已停止。请尝试分批导出。");
			break;
		case "worker_total_timeout":
			result = UiText.L("CAD 转换达到总时限，已停止。请减少单次导出的页数。");
			break;
		case "worker_exit_timeout":
			result = UiText.L("CAD 转换进程未能及时退出，请重试本次导出。");
			break;
		case "worker_protocol":
		case "native_failure":
			result = UiText.L("CAD 转换进程未能正常完成，原 PDF 未修改。");
			break;
		case "cancelled":
			result = UiText.L("CAD 导出已取消。");
			break;
		default:
			result = UiText.L("CAD 转换未能完成，原 PDF 未修改；请检查日志并尝试较少页面。");
			break;
		}
		return result;
	}

	private async Task ExportCadSnapshotAsync(PdfDocument document, TabSession session, int revision, string target, CadExportOptions options, IProgress<CadProgress> progress, CancellationToken cancellation)
	{
		ValidateDocument();
		string missingDirectory = UiText.L("请选择已经存在的输出目录。");
		string outputExists = UiText.L("输出文件已存在，请修改文件名。");
		progress.Report(new CadProgress("destination", 0, 0));
		Logger.Info("[CAD] Checking output destination in background.");
		await Task.Run(() =>
		{
			cancellation.ThrowIfCancellationRequested();
			bool flag = Directory.Exists(System.IO.Path.GetDirectoryName(target));
			cancellation.ThrowIfCancellationRequested();
			if (!flag)
			{
				throw new ArgumentException(missingDirectory);
			}
			bool flag2 = File.Exists(target);
			cancellation.ThrowIfCancellationRequested();
			bool flag3 = !flag2 && Directory.Exists(target);
			cancellation.ThrowIfCancellationRequested();
			if (flag2 | flag3)
			{
				throw new IOException(outputExists);
			}
		}, cancellation);
		ValidateDocument();
		string temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LYPDF-Cad-" + Guid.NewGuid().ToString("N"));
		string input = System.IO.Path.Combine(temporary, "snapshot.pdf");
		try
		{
			progress.Report(new CadProgress("snapshot", 0, 0));
			await Task.Run(() => Directory.CreateDirectory(temporary), cancellation);
			byte[] bytes;
			using (await PdfiumGate.EnterAsync(cancellation))
			{
				ValidateDocument();
				bytes = await Task.Run(() =>
				{
					using PdfDocument document2 = ReadOnlySnapshot(document, session);
					return ReadOnlySnapshotBytes(document2);
				}, cancellation);
				ValidateDocument();
			}
			await File.WriteAllBytesAsync(input, bytes, cancellation);
			// The worker owns a private snapshot by this point; the reader can switch or close the source tab.
			cancellation.ThrowIfCancellationRequested();
			progress.Report(new CadProgress("launch", 0, 0));
			Logger.Info("[CAD] Starting conversion component in background.");
			_cadExportLastResult = await Task.Run(async () =>
			{
				cancellation.ThrowIfCancellationRequested();
				return await (_cadWorkerProbeClient ?? new CadConversionWorkerClient()).ExportAsync(input, target, options, progress, cancellation,
					RecordCadWorkerExitForReport).ConfigureAwait(continueOnCapturedContext: false);
			}, cancellation);
		}
		finally
		{
			await Task.Run(() =>
			{
				try
				{
					if (File.Exists(input))
					{
						File.Delete(input);
					}
					if (Directory.Exists(temporary))
					{
						Directory.Delete(temporary, recursive: false);
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException))
				{
					Logger.Warn("[CAD] temporary snapshot cleanup: " + ex.Message);
				}
			});
		}
		void ValidateDocument()
		{
			cancellation.ThrowIfCancellationRequested();
			if (_shutdownRequested || _closePromptActive || document.IsDisposed || session.Doc != document || document.ContentVersion != revision)
			{
				throw new IOException(UiText.L("原文档已改变，请重新开始输出。"));
			}
		}
	}
}
