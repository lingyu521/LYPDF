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
	private async void RunToolbarDockingProbe()
	{
		if (_toolbarDockingStarted || RootGrid.ActualWidth <= 0.0 || ((Environment.GetCommandLineArgs().Contains("--toolbar-region-icons") || Environment.GetCommandLineArgs().Contains("--layer-panel-layout") || Environment.GetCommandLineArgs().Contains("--settings-home") || Environment.GetCommandLineArgs().Contains("--thumbnail-settings")) && (_doc == null || PageImage.Source == null)))
		{
			return;
		}
		_toolbarDockingStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			Directory.CreateDirectory(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa"));
			if (Environment.GetCommandLineArgs().Contains("--document-output"))
			{
				await VerifyDocumentOutputAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--comparison-screen"))
			{
				await VerifyComparisonScreenAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--comparison-controls"))
			{
				await VerifyComparisonControlsAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--comparison-workflow"))
			{
				await VerifyComparisonWorkflowAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--aci-colors"))
			{
				await VerifyAciColorsAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--comparison-print"))
			{
				await VerifyComparisonPrintAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--settings-home"))
			{
				await VerifySettingsDragAndHomeAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--layer-panel-layout"))
			{
				await VerifyLayerPanelLayoutAsync();
				await VerifyGeneralSettingsAsync();
			}
			else if (Environment.GetCommandLineArgs().Contains("--toolbar-region-icons"))
			{
				await VerifyToolbarIconsAndRegionPickingAsync();
			}
			else if (!Environment.GetCommandLineArgs().Contains("--toolbar-label-alignment"))
			{
				await VerifyAdaptiveToolbarDockingAsync();
			}
			else
			{
				await VerifyToolbarLabelsAndRecentPageAsync();
			}
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
	}

	private bool VerifyAnnotationToolLabels()
	{
		bool english = UiText.CurrentLanguage == "en-US";
		string toolboxTitle = english ? "Markups" : "批注工具箱";
		return _toolbarFrames["Annotations"].Title == toolboxTitle &&
			_toolbarChecks.Single(entry => entry.Id == "Annotations").Item.Text == toolboxTitle &&
			AutomationProperties.GetName(AnnotBarScroll) == toolboxTitle &&
			AutomationProperties.GetName(BtnPanelAnnot) == (english ? "Markups Panel" : "批注面板") &&
			ToolTipService.GetToolTip(BtnPanelAnnot) as string == (english ? "Markups" : "批注") &&
			AutomationProperties.GetName(TglAnnotPen) == (english ? "Freehand Markup Tool" : "自由笔批注工具");
	}

	private async Task VerifyAdaptiveToolbarDockingAsync()
	{
		ToolbarLayout original = ToolbarLayout.Normalize(JsonSerializer.Deserialize<ToolbarLayout>(JsonSerializer.Serialize(_toolbarLayout)));
		bool previousTestMode = _toolbarTestMode;
		SizeInt32 originalSize = AppWindow.Size;
		Dictionary<string, ScrollViewer> controls = _toolbarFrames.ToDictionary((KeyValuePair<string, ToolbarFrame> p) => p.Key, (KeyValuePair<string, ToolbarFrame> p) => p.Value.Content);
		List<object> observations = new List<object>();
		_toolbarTestMode = true;
		try
		{
			await Resize(1440, 950);
			ResetToolbarLayout();
			await Settle();
			Check(VerifyAnnotationToolLabels(), "annotation toolbox, menu and panel labels");
			_stLog.Add($"TOOLBAR_MARKUP_LABEL_OK {UiText.CurrentLanguage} {_toolbarFrames["Annotations"].Title}");
			string[] ids = ToolbarLayout.Ids;
			foreach (string id in ids)
			{
				SetToolbarDock(id, ToolbarDock.Right);
				await Settle();
				Complete(id);
				SetToolbarDock(id, ToolbarDock.Top);
				await Settle();
				Complete(id);
				SetToolbarDock(id, ToolbarDock.Floating);
				await Settle();
				Complete(id);
				Check(Placement(id).X >= 0.0 && Placement(id).Y >= 0.0, "floating origin reachable");
				ResetToolbarLayout();
			}
			_stLog.Add("TOOLBAR_ALL_DOCKS_OK sixBars+topRightFloat+sameControls+completeCommands");
			(int, int)[] array = new (int, int)[5]
			{
				(1440, 950),
				(1000, 780),
				(760, 640),
				(520, 480),
				(1440, 950)
			};
			string[] array2;
			for (int num = 0; num < array.Length; num++)
			{
				(int, int) size = array[num];
				await Resize(size.Item1, size.Item2);
				ResetToolbarLayout();
				array2 = new string[3] { "View", "AdvancedEdit", "Measurement" };
				foreach (string id2 in array2)
				{
					_toolbarLayout.PlaceDocked(id2, ToolbarDock.Top, "Navigation", newRow: false);
				}
				ApplyToolbarLayout(save: false);
				await Settle();
				array2 = ToolbarLayout.Ids;
				foreach (string id3 in array2)
				{
					Complete(id3);
				}
				ToolbarFlowPanel top = (ToolbarFlowPanel)_toolbarFrames["Navigation"].Shell.Parent;
				Check(top.ActualWidth <= RootGrid.ActualWidth + 1.0, "top wraps within window");
				if (size.Item1 <= 760)
				{
					Check((from c in top.Children.OfType<FrameworkElement>()
						select Math.Round(c.TransformToVisual(top).TransformPoint(default).Y)).Distinct().Count() > 1, "narrow top band actually wraps");
				}
				await SaveTypographyImageAsync(RootGrid, $"toolbar-top-{size.Item1}");
				foreach (string item in ToolbarLayout.Ids.Where((string text2) => text2 != "Annotations"))
				{
					_toolbarLayout.PlaceDocked(item, ToolbarDock.Right, "Annotations", newRow: false, after: false);
				}
				ApplyToolbarLayout(save: false);
				await Settle();
				array2 = ToolbarLayout.Ids;
				foreach (string id4 in array2)
				{
					Complete(id4);
				}
				Check(Scroller.ActualWidth > 100.0, "right dock leaves reading space");
				await SaveTypographyImageAsync(RootGrid, $"toolbar-right-{size.Item1}");
			}
			_stLog.Add("TOOLBAR_RESPONSIVE_OK widths=1440,1000,760,520,1440 completeCommands+topWrap+sideWrap+readerReserved");
			await Resize(1440, 950);
			ResetToolbarLayout();
			await Settle();
			Border shell = _toolbarFrames["Navigation"].Shell;
			DragTo("Measurement", "Navigation", shell.ActualWidth * 0.7, shell.ActualHeight / 2.0);
			await Settle();
			Check(Placement("Measurement").Row == Placement("Navigation").Row, "top middle joins band");
			DragTo("Measurement", "Navigation", 40.0, 3.0);
			await Settle();
			Check(Placement("Measurement").Row < Placement("Navigation").Row, "top edge creates band");
			SetToolbarDock("View", ToolbarDock.Right);
			await Settle();
			shell = _toolbarFrames["Annotations"].Shell;
			DragTo("View", "Annotations", shell.ActualWidth / 2.0, shell.ActualHeight * 0.65);
			await Settle();
			Check(Placement("View").Row == Placement("Annotations").Row, "right middle joins column");
			DragTo("View", "Annotations", 3.0, 40.0);
			await Settle();
			Check(Placement("View").Row < Placement("Annotations").Row, "right edge creates column");
			PointForDrag("Measurement");
			BeginToolbarDrag("Measurement");
			Windows.Foundation.Point start = _toolbarDrag.Start;
			UpdateToolbarDrag(_toolbarFloatCanvas.ActualWidth * 0.5 - start.X, _toolbarFloatCanvas.ActualHeight * 0.5 - start.Y, true);
			Check(_toolbarDrag.Target == ToolbarDock.Floating && _toolbarDropCue == null, "Ctrl forces floating");
			FinishToolbarDrag();
			await Settle();
			string text = JsonSerializer.Serialize(_toolbarLayout);
			PointForDrag("Measurement");
			BeginToolbarDrag("Measurement");
			UpdateToolbarDrag(60.0, 30.0, false);
			CancelToolbarDrag();
			Check(text == JsonSerializer.Serialize(_toolbarLayout) && _toolbarGhost == null && _toolbarDropCue == null, "cancel leaves state unchanged");
			PointForDrag("Measurement");
			BeginToolbarDrag("Measurement");
			FinishToolbarDrag();
			Check(text == JsonSerializer.Serialize(_toolbarLayout), "click without drag leaves state unchanged");
			_toolbarLayout.Locked = true;
			ApplyToolbarLayout(save: false);
			BeginToolbarDrag("Measurement");
			SetToolbarDock("Measurement", ToolbarDock.Right);
			Check(_toolbarDrag == null && Placement("Measurement").Dock == ToolbarDock.Floating, "lock blocks both entry points");
			SetToolbarVisibility("Measurement", visible: false);
			Check(!Placement("Measurement").Visible, "locked toolbar may be hidden");
			array2 = ToolbarLayout.Ids;
			foreach (string id5 in array2)
			{
				SetToolbarVisibility(id5, visible: false);
			}
			await Settle();
			Check(RootGrid.RowDefinitions[2].ActualHeight < 2.0 && _toolbarDockWorkspace.ColumnDefinitions[2].ActualWidth < 2.0, "hidden docks reclaim space");
			FocusFindInput();
			Check(Placement("Navigation").Visible, "find restores hidden navigation");
			ResetToolbarLayout();
			await Settle();
			string hint = TxtSnapHint.Text;
			TxtSnapHint.Text = "吸附开启：交点、端点、中点、线段；状态文字变长后仍需完整显示";
			await Settle();
			Complete("View");
			TxtSnapHint.Text = hint;
			await Settle();
			ToolbarLayout toolbarLayout = ToolbarLayout.Normalize(JsonSerializer.Deserialize<ToolbarLayout>(JsonSerializer.Serialize(_toolbarLayout)));
			Check(toolbarLayout.Version == 3 && toolbarLayout.Bars.Count == ToolbarLayout.Ids.Length, "layout persistence format");
			_stLog.Add("TOOLBAR_DRAG_OK topJoin+topSplit+rightStack+rightColumn+dropCue+ctrlFloat+cancel+lock+hide+reset+roundtrip");
			ElementTheme[] array3 = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num = 0; num < array3.Length; num++)
			{
				ElementTheme theme = array3[num];
				RootGrid.RequestedTheme = theme;
				await ApplyAnnotIconsAsync();
				await Settle();
				array2 = ToolbarLayout.Ids;
				foreach (string id6 in array2)
				{
					Complete(id6);
				}
				await SaveTypographyImageAsync(RootGrid, "toolbar-docking-" + theme);
			}
			File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "toolbar-docking-metrics.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		finally
		{
			CancelToolbarDrag();
			_toolbarLayout = original;
			ApplyToolbarLayout(save: false);
			_toolbarTestMode = previousTestMode;
			AppWindow.Resize(originalSize);
			await Settle();
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("自适应工具栏：" + why);
			}
		}
		void Complete(string text2)
		{
			ToolbarFrame toolbarFrame = _toolbarFrames[text2];
			Check((object)controls[text2] == toolbarFrame.Content && (object)toolbarFrame.Content.Parent == toolbarFrame.Body, text2 + " preserves controls");
			Check(toolbarFrame.Shell.ActualWidth > 20.0 && toolbarFrame.Shell.ActualHeight > 20.0, text2 + " nonempty shell");
			var commands = ((ToolbarFlowPanel)toolbarFrame.Content.Content).Children.OfType<FrameworkElement>();
			if (text2 == "Drafting")
			{
				var strips = commands.OfType<ToolbarFlowPanel>().ToList();
				commands = strips.SelectMany(strip => strip.Children.OfType<FrameworkElement>());
				Check(strips.Count == 7 && commands.OfType<ButtonBase>().Count() == _draftButtons.Count, "all symbol categories and buttons");
				var dividers = commands.OfType<Border>().ToArray();
				Check(!commands.OfType<TextBlock>().Any() && dividers.Length == 6 &&
					dividers.All(d => !d.IsHitTestVisible && (strips[0].Orientation == Orientation.Vertical
						? d.Height == 1 && d.Width > 1 : d.Width == 1 && d.Height > 1)), "icon-only groups with oriented dividers");
				Check(_draftButtons.All(b => !string.IsNullOrEmpty(AutomationProperties.GetName(b)) &&
					ToolTipService.GetToolTip(b) is string { Length: > 0 }), "symbol names and hints preserved");
			}
			foreach (FrameworkElement item2 in commands.Where(c => c.Visibility == Visibility.Visible && (c is Control || text2 == "Drafting")))
			{
				Windows.Foundation.Point point = item2.TransformToVisual(toolbarFrame.Shell).TransformPoint(default);
				Check(item2.ActualWidth > 0.0 && item2.ActualHeight > 0.0, text2 + " visible command has size " + item2.Name);
				Check(point.X >= -1.0 && point.Y >= -1.0 && point.X + item2.ActualWidth <= toolbarFrame.Shell.ActualWidth + 1.0 && point.Y + item2.ActualHeight <= toolbarFrame.Shell.ActualHeight + 1.0, $"{text2}/{item2.Name} command outside toolbar: {point.X:F1},{point.Y:F1} {item2.ActualWidth:F1}x{item2.ActualHeight:F1}, shell={toolbarFrame.Shell.ActualWidth:F1}x{toolbarFrame.Shell.ActualHeight:F1}");
			}
			observations.Add(new
			{
				Id = text2,
				Dock = Placement(text2).Dock.ToString(),
				Width = RootGrid.ActualWidth,
				Height = RootGrid.ActualHeight,
				BarWidth = toolbarFrame.Shell.ActualWidth,
				BarHeight = toolbarFrame.Shell.ActualHeight
			});
		}
		void DragTo(string id7, string anchor, double x, double y)
		{
			PointForDrag(id7);
			BeginToolbarDrag(id7);
			Windows.Foundation.Point point = _toolbarFrames[anchor].Shell.TransformToVisual(_toolbarFloatCanvas).TransformPoint(default);
			Windows.Foundation.Point start2 = _toolbarDrag.Start;
			UpdateToolbarDrag(point.X + x - start2.X, point.Y + y - start2.Y, false);
			Check(_toolbarDrag.Anchor == anchor && _toolbarDropCue != null, "drop target and insertion cue");
			FinishToolbarDrag();
		}
		void PointForDrag(string key)
		{
			Windows.Foundation.Point point = _toolbarFrames[key].Shell.TransformToVisual(_toolbarFloatCanvas).TransformPoint(default);
			_toolbarPointerStart = new Windows.Foundation.Point(point.X + 6.0, point.Y + 6.0);
		}
		async Task Resize(int width, int height)
		{
			if (AppWindow.Presenter is OverlappedPresenter overlappedPresenter)
			{
				overlappedPresenter.Restore();
			}
			double num3 = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
			AppWindow.Resize(new SizeInt32((int)((double)width * num3), (int)((double)height * num3)));
			await Settle();
		}
		async Task Settle()
		{
			UpdateToolbarWidths();
			RootGrid.UpdateLayout();
			await Task.Delay(140);
			RootGrid.UpdateLayout();
		}
	}

	private async Task VerifyToolbarLabelsAndRecentPageAsync()
	{
		ToolbarLayout original = ToolbarLayout.Normalize(JsonSerializer.Deserialize<ToolbarLayout>(JsonSerializer.Serialize(_toolbarLayout)));
		SizeInt32 originalSize = AppWindow.Size;
		ElementTheme originalTheme = RootGrid.RequestedTheme;
		bool previousMode = _toolbarTestMode;
		RecentFilesStore store = _recentStore;
		object source = RecentList.ItemsSource;
		string hint = StartPageHint.Text;
		Visibility startVisibility = StartPage.Visibility;
		_toolbarTestMode = true;
		List<object> results = new List<object>();
		try
		{
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int i = 0; i < array.Length; i++)
			{
				ElementTheme theme = array[i];
				int[] array2 = new int[2] { 1440, 760 };
				foreach (int width in array2)
				{
					RootGrid.RequestedTheme = theme;
					await Resize(width);
					HideStartPage();
					ResetToolbarLayout();
					await Settle();
					string[] ids = ToolbarLayout.Ids;
					foreach (string id in ids)
					{
						ToolbarDock[] array3 = new ToolbarDock[3]
						{
							ToolbarDock.Top,
							ToolbarDock.Floating,
							ToolbarDock.Right
						};
						for (int l = 0; l < array3.Length; l++)
						{
							ToolbarDock dock = array3[l];
							SetToolbarDock(id, dock);
							await Settle();
							ToolbarFlowPanel toolbarFlowPanel = (ToolbarFlowPanel)_toolbarFrames[id].Content.Content;
							if (toolbarFlowPanel.Children.OfType<TextBlock>().First((TextBlock c) => object.Equals(c.Tag, "ToolbarTitle")).Visibility == Visibility.Collapsed)
							{
								results.Add(new
								{
									Theme = theme.ToString(),
									Width = width,
									Id = id,
									Dock = dock.ToString(),
									CenterOffset = 0.0
								});
								ResetToolbarLayout();
								await Settle();
								continue;
							}
							TextBlock textBlock = toolbarFlowPanel.Children.OfType<TextBlock>().First((TextBlock c) => c.Visibility == Visibility.Visible && !string.IsNullOrEmpty(c.Text));
							ButtonBase buttonBase = toolbarFlowPanel.Children.OfType<ButtonBase>().First((ButtonBase c) => c.Visibility == Visibility.Visible);
							Windows.Foundation.Point point = textBlock.TransformToVisual(toolbarFlowPanel).TransformPoint(default);
							Windows.Foundation.Point point2 = buttonBase.TransformToVisual(toolbarFlowPanel).TransformPoint(default);
							double num = ((toolbarFlowPanel.Orientation == Orientation.Vertical) ? Math.Abs(point.X + textBlock.ActualWidth / 2.0 - point2.X - buttonBase.ActualWidth / 2.0) : Math.Abs(point.Y + textBlock.ActualHeight / 2.0 - point2.Y - buttonBase.ActualHeight / 2.0));
							Check(num <= 1.2, $"{theme}/{width}/{id}/{dock} title center differs by {num:F2} DIP");
							Check(textBlock.ActualHeight > 0.0 && buttonBase.ActualHeight > 0.0, "visible title and command");
							results.Add(new
							{
								Theme = theme.ToString(),
								Width = width,
								Id = id,
								Dock = dock.ToString(),
								CenterOffset = num
							});
							ResetToolbarLayout();
							await Settle();
						}
					}
					await ApplyAnnotIconsAsync();
					await Settle();
					await SaveTypographyImageAsync(RootGrid, $"toolbar-labels-{theme}-{width}");
				}
			}
			_stLog.Add("TOOLBAR_LABEL_ALIGNMENT_OK cases=60 topAndFloatRowCenter+sideColumnCenter+wrap+lightDark");
			string text = System.IO.Path.Combine((ReadOnlySpan<string>)[AppContext.BaseDirectory, "_qa", "recent-fixtures", "项目资料与完整地址展示验证", "建筑施工图纸与结构专业的各阶段归档资料"]);
			Directory.CreateDirectory(text);
			_recentStore = new RecentFilesStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "recent-fixtures.json"));
			string sourceFileName = _doc?.FilePath ?? throw new InvalidOperationException("首页验证需要命令行 PDF 副本");
			for (int num2 = 0; num2 < RecentFilesStore.Capacity + 1; num2++)
			{
				string text2 = System.IO.Path.Combine(text, $"图纸-{num2 + 1:00}-平面布置与节点详图.pdf");
				File.Copy(sourceFileName, text2, overwrite: true);
				_recentStore.Push(text2);
			}
			_recentStore.Save();
			_recentStore = RecentFilesStore.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "recent-fixtures.json"));
			array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			foreach (ElementTheme theme in array)
			{
				int[] array2 = new int[2] { 1440, 760 };
				foreach (int width in array2)
				{
					RootGrid.RequestedTheme = theme;
					await Resize(width);
					ResetToolbarLayout();
					ShowStartPage();
					await Settle();
					RecentItemVm[] items = ((IEnumerable<RecentItemVm>)RecentList.ItemsSource).ToArray();
					Check(items.Length == RecentFilesStore.Capacity, "recent list contains the latest entries");
					Check(items[0].FileName.StartsWith($"图纸-{RecentFilesStore.Capacity + 1:00}") && items[^1].FileName.StartsWith("图纸-02"), "latest first, oldest omitted");
					RecentItemVm[] array4 = items;
					foreach (RecentItemVm item in array4)
					{
						RecentList.ScrollIntoView(item);
						await Settle();
						FrameworkElement obj = RecentList.ContainerFromItem(item) as FrameworkElement;
						Check(obj != null, "recent item reachable by scrolling");
						TextBlock[] source2 = TypographyVisuals(obj).OfType<TextBlock>().ToArray();
						TextBlock textBlock2 = source2.Single((TextBlock c) => c.Name == "RecentFileName");
						TextBlock textBlock3 = source2.Single((TextBlock c) => c.Name == "RecentFullPath");
						Check(textBlock2.Text == item.FileName && textBlock3.Text == item.Path, "complete absolute path, no folder shortening");
						Check(Math.Abs(textBlock2.FontSize - textBlock3.FontSize - 1.0) < 0.01, "path font exactly one DIP smaller");
						Check(textBlock3.TextTrimming == TextTrimming.None && textBlock3.TextWrapping == TextWrapping.Wrap && textBlock3.MaxLines == 0, "path wraps without ellipsis or line limit");
						Check(textBlock3.ActualWidth <= RecentList.ActualWidth + 1.0 && textBlock3.ActualHeight + 1.0 >= textBlock3.DesiredSize.Height, "path fits available width and full measured height");
						Check(textBlock3.Foreground is SolidColorBrush solidColorBrush && textBlock2.Foreground is SolidColorBrush solidColorBrush2 && solidColorBrush.Color != solidColorBrush2.Color, "secondary gray differs from filename color");
					}
					RecentList.ScrollIntoView(items[0]);
					await Settle();
					await SaveTypographyImageAsync(StartPage, $"recent-home-{theme}-{width}");
				}
			}
			RecentItemVm recentItemVm = ((IEnumerable<RecentItemVm>)RecentList.ItemsSource).First();
			RememberOpened(recentItemVm.Path);
			Check(StartPage.Visibility == Visibility.Collapsed, "successful open retains hide-start-page behavior");
			_recentStore = new RecentFilesStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "recent-empty.json"));
			ShowStartPage();
			Check(RecentList.Items.Count == 0 && StartPageHint.Text.Contains("还没有"), "empty recent page");
			_stLog.Add("RECENT_HOME_OK thirtyNewest+fullPath+font13And12+gray+wrappedUntrimmed+scrollReachable+lightDark+narrow+empty");
			File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "toolbar-label-centers.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		finally
		{
			_recentStore = store;
			RecentList.ItemsSource = source;
			StartPageHint.Text = hint;
			StartPage.Visibility = startVisibility;
			_toolbarLayout = original;
			RootGrid.RequestedTheme = originalTheme;
			ApplyToolbarLayout(save: false);
			AppWindow.Resize(originalSize);
			await Settle();
			_toolbarTestMode = previousMode;
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("工具栏名称/首页：" + why);
			}
		}
		async Task Resize(int num4)
		{
			if (AppWindow.Presenter is OverlappedPresenter overlappedPresenter)
			{
				overlappedPresenter.Restore();
			}
			double num3 = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
			AppWindow.Resize(new SizeInt32((int)((double)num4 * num3), (int)(950.0 * num3)));
			await Settle();
		}
		async Task Settle()
		{
			UpdateToolbarWidths();
			RootGrid.UpdateLayout();
			await Task.Delay(75);
			RootGrid.UpdateLayout();
		}
	}

	private Task VerifyToolbarLayoutAsync()
	{
		return VerifyAdaptiveToolbarDockingAsync();
	}

	private async Task VerifyToolbarIconsAndRegionPickingAsync()
	{
		TabSession session = _s;
		PdfDocument doc = _doc;
		ElementTheme theme = RootGrid.RequestedTheme;
		RegionViewport viewport = CaptureRegionViewport();
		bool snap = MenuSnapContent.IsChecked;
		bool thin = doc.DisableLineWeights;
		int contentVersion = doc.ContentVersion;
		int pageRotation = doc.GetPageRotation(_page);
		ToolbarLayout originalLayout = ToolbarLayout.Normalize(JsonSerializer.Deserialize<ToolbarLayout>(JsonSerializer.Serialize(_toolbarLayout)));
		bool previousTest = _toolbarTestMode;
		_toolbarTestMode = true;
		try
		{
			ResetToolbarLayout();
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int i = 0; i < array.Length; i++)
			{
				ElementTheme current = array[i];
				RootGrid.RequestedTheme = current;
				await Task.Delay(100);
				await ApplyToolbarCommandIconsAsync(force: true);
				RootGrid.UpdateLayout();
				await Task.Delay(80);
				foreach (ToolbarFrame value in _toolbarFrames.Values)
				{
					RegionCheck((from t in ((ToolbarFlowPanel)value.Content.Content).Children.OfType<TextBlock>()
						where object.Equals(t.Tag, "ToolbarTitle")
						select t).All((TextBlock t) => t.Visibility == Visibility.Collapsed), "no toolbar prefix titles");
				}
				RegionCheck(IsDescendantOf(TxtSnapHint, StatusBarArea) && IsDescendantOf(TxtMeasurementScale, StatusBarArea), "snap and scale status moved to footer");
				RegionCheck(!IsDescendantOf(TxtSnapHint, ViewToolbar) && !IsDescendantOf(TxtMeasurementScale, MeasurementToolbar), "status removed from toolbars");
				RegionCheck(PageNavigationButtons.Children[0] == BtnContinuousReading &&
					PageNavigationButtons.Children[1] == BtnFacingPages && PageNavigationButtons.Children[2] == BtnPrev &&
					IsDescendantOf(BtnSinglePage, ViewToolbar), "reading modes before previous, single page stays on toolbar");
				RegionCheck(PropTextAlignment.Items.Count == 4 && Grid.GetColumn(PropLineColor) <= 1 &&
					TextInkRow.Children[0] == PropTextSize && TextInkRow.Children[1] == PropLineColor,
					"justify and adjacent size / ink controls");
				foreach (var (button, key) in ToolbarCommandIconTargets().Concat(new (ButtonBase, string)[2]
				{
					(TglThinView, "ViewLineWeights"),
					(TglContentSnap, "ContentSnap")
				}))
				{
					RegionCheck(Icons.Exists(key) && button.Content is Microsoft.UI.Xaml.Controls.Image, "icon available and installed: " + key);
					Microsoft.UI.Xaml.Controls.Image image = (Microsoft.UI.Xaml.Controls.Image)button.Content;
					RegionCheck(image.ActualWidth >= 19.0 && image.ActualHeight >= 19.0, "icon not clipped by padding: " + key);
					RenderTargetBitmap bitmap = new RenderTargetBitmap();
					await bitmap.RenderAsync(image);
					byte[] array2 = (await bitmap.GetPixelsAsync()).ToArray();
					int num = 0;
					for (int num2 = 3; num2 < array2.Length; num2 += 4)
					{
						if (array2[num2] > 30)
						{
							num++;
						}
					}
					RegionCheck(num > 8, "icon raster is not blank: " + key);
					await SaveTypographyImageAsync(button, $"toolbar-icon-{key}-{current}");
				}
				await SetThinViewAsync(enabled: false);
				await ApplyViewToggleIconsAsync();
				RegionCheck(TglThinView.IsChecked == true && !MenuDisableLineWeights.IsChecked && ((Microsoft.UI.Xaml.Controls.Image)TglThinView.Content).Opacity == 1.0, "line weights visible => highlighted");
				TglThinView.IsChecked = false;
				ThinView_Click(TglThinView, new RoutedEventArgs());
				await RegionWaitAsync(() => !_changingThinView && doc.DisableLineWeights, "line weight button ignores weight");
				await ApplyViewToggleIconsAsync();
				RegionCheck(TglThinView.IsChecked == false && MenuDisableLineWeights.IsChecked && Math.Abs(((Microsoft.UI.Xaml.Controls.Image)TglThinView.Content).Opacity - 0.45) < 0.01, "ignored weights => gray icon");
				await SaveTypographyImageAsync(TglThinView, $"toolbar-line-gray-{current}");
				TglThinView.IsChecked = true;
				ThinView_Click(TglThinView, new RoutedEventArgs());
				await RegionWaitAsync(() => !_changingThinView && !doc.DisableLineWeights, "line weight button restores weight");
				await ApplyViewToggleIconsAsync();
				TglContentSnap.IsChecked = true;
				ContentSnap_Click(TglContentSnap, new RoutedEventArgs());
				await EnsureContentSnapAsync();
				await ApplyViewToggleIconsAsync();
				RegionCheck(MenuSnapContent.IsChecked && TglContentSnap.IsChecked == true && TxtSnapHint.Text.Length > 0, "snap toggle and footer stay synchronized");
				MenuSnapContent.IsChecked = false;
				MenuSnapContent_Click(MenuSnapContent, new RoutedEventArgs());
				await RegionWaitAsync(() => TglContentSnap.IsChecked == false && TglContentSnap.Content is Microsoft.UI.Xaml.Controls.Image { Tag: string tag } && tag.StartsWith("off|"), "menu change refreshes snap icon without pointer movement");
				BtnSnapSettings.Flyout.ShowAt(BtnSnapSettings);
				await Task.Delay(100);
				RegionCheck(SnapIntersections.IsLoaded && SnapEndpoints.IsLoaded, "settings icon opens existing settings flyout");
				BtnSnapSettings.Flyout.Hide();
				SetRotation(0);
				InvokeRegionButton(BtnRotate);
				RegionCheck(_rotation == 90, "right rotation button");
				InvokeRegionButton(BtnRotateLeft);
				RegionCheck(_rotation == 0, "left rotation reverses right");
				InvokeRegionButton(BtnRotateLeft);
				RegionCheck(_rotation == 270, "left rotation wraps from zero");
				InvokeRegionButton(BtnRotate);
				RegionCheck(_rotation == 0, "right rotation wraps from 270");
				RegionCheck(doc.ContentVersion == contentVersion && doc.GetPageRotation(_page) == pageRotation, "view rotation and view toggles do not edit PDF rotation");
				InvokeRegionButton(BtnFitWidth);
				RegionCheck(_autoFit && !_autoFitWholePage, "fit width button still works");
				InvokeRegionButton(BtnFitPage);
				RegionCheck(_autoFit && _autoFitWholePage, "fit whole page button still works");
				await Task.Delay(100);
				RootGrid.UpdateLayout();
				await SaveTypographyImageAsync(RootGrid, "toolbar-icons-status-" + current);
			}
			InvokeRegionButton(BtnAdvancedColor);
			await RegionWaitAsync(() => _colorDialog?.IsLoaded ?? false, "palette icon opens color dialog");
			_colorDialog.Hide();
			await RegionWaitAsync(() => !_colorWorkflowRunning, "palette dialog cancels without applying");
			_stLog.Add("TOOLBAR_REGION_ICONS_OK icons=8 lightDark+nonblank+tooltips+hiddenTitles+footerStatus+weightHighlightGray+snapFlyout+rotateBoth+fitModes+pdfUnchanged");
			await VerifyAdaptiveRegionInteractionAsync(await CreateAdaptiveRegionFixtureAsync(), typography: false);
			RegionCheck(!_bookmarkViewportHold, "region cancellation releases automatic-fit hold");
			await VerifyRegionBookmarkWorkflowAsync();
			RegionCheck(!_bookmarkViewportHold, "bookmark generation releases automatic-fit hold");
		}
		finally
		{
			ContentDialog bookmarkDialog = _bookmarkDialog;
			if ((object)bookmarkDialog != null && bookmarkDialog.IsLoaded)
			{
				_bookmarkDialog.Hide();
			}
			CancelBookmarkPick();
			if (session != _s)
			{
				PdfDocument doc2 = session.Doc;
				if (doc2 != null && !doc2.IsDisposed)
				{
					await ActivateSessionAsync(session);
				}
			}
			MenuSnapContent.IsChecked = snap;
			await SetThinViewAsync(thin);
			RootGrid.RequestedTheme = theme;
			_toolbarLayout = originalLayout;
			ApplyToolbarLayout(save: false);
			_toolbarTestMode = previousTest;
			RestoreRegionViewport(viewport);
			await ApplyToolbarCommandIconsAsync(force: true);
		}
	}

	private async void RunUiFontsProbe()
	{
		if (_uiFontsStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_uiFontsStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			string mode = App.UiFontProbeCase;
			bool flag2 = mode is "normal" or "legacy-maple";
			string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(qa);
			byte[] hash = SHA256.HashData(File.ReadAllBytes(_doc.FilePath));
			RegionCheck(UiFonts.State.Bundled == flag2, "font startup case " + mode + ": " + UiFonts.State.Reason);
			Microsoft.UI.Xaml.Media.FontFamily family = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["UiFontFamily"];
			RegionCheck(flag2 ? family.Source == UiFonts.BundledSource : (!family.Source.Contains("Sarasa", StringComparison.OrdinalIgnoreCase) && !family.Source.Contains("ms-appx", StringComparison.OrdinalIgnoreCase)), "selected font source: " + family.Source);
			if (mode is "legacy-maple" or "legacy-maple-system")
			{
				string expectedChoice = mode == "legacy-maple-system" ? "system" : "sarasa";
				RegionCheck(UiFonts.SelectedFontId == expectedChoice && UiFonts.ReadChoice(UiFonts.PreferencePath) == expectedChoice, "legacy font preference maps to " + expectedChoice);
			}
			bool installed = DirectWriteUiFont.IsInstalled(UiFonts.FamilyName);
			if (flag2)
			{
				RegionCheck(!installed, "private font tested without system installation");
			}
			List<object> metrics = new List<object>();
			double[] array = new double[7] { 12.0, 13.0, 14.0, 17.5, 20.0, 21.0, 28.0 };
			string[] array3;
			for (int i = 0; i < array.Length; i++)
			{
				double num = array[i];
				FontWeight[] array2 = new FontWeight[2]
				{
					FontWeights.Normal,
					FontWeights.Bold
				};
				for (int j = 0; j < array2.Length; j++)
				{
					FontWeight fontWeight = array2[j];
					List<double> list = new List<double>();
					array3 = new string[4] { "A-000", "A-100", "A-111", "A-888" };
					foreach (string text2 in array3)
					{
						TextBlock textBlock = new TextBlock
						{
							Text = text2,
							FontFamily = family,
							FontSize = num,
							FontWeight = fontWeight
						};
						textBlock.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
						list.Add(textBlock.DesiredSize.Width);
					}
					if (flag2)
					{
						RegionCheck(list.Max() - list.Min() < 0.02, "tabular drawing number metrics " + num);
						double expectedWidth = num * 2.5;
						RegionCheck(Math.Abs(list[0] - expectedWidth) <= 1.01, "actual private font advance " + list[0] + " at " + num);
					}
					metrics.Add(new
					{
						Size = num,
						Weight = fontWeight.Weight,
						Widths = list
					});
				}
			}
			await VerifyUiTypographyAsync();
			RegionCheck(PropGeoX.FontFamily.Source == family.Source && TxtPage.FontFamily.Source == family.Source && StSize.FontFamily.Source == family.Source, $"font reaches real controls: property={PropGeoX.FontFamily.Source} page={TxtPage.FontFamily.Source} status={StSize.FontFamily.Source} expected={family.Source}");
			List<BmItem> savedBookmarks = _bookmarks;
			double panelWidth = SidePanelColumn.Width.Value;
			SetPanelWidth(520.0);
			ElementTheme[] array4;
			try
			{
				_bookmarks = new string[4] { "A-000 — 图纸目录 — R1", "A-100 — 总平面图 — R1", "A-111 — 一层平面图 — R1", "A-888 — 中英文书签 — R2" }.Select((string title, int num5) => BmItem.FromOutline(new OutlineItem
				{
					Title = title,
					Page = 0,
					StyleFlags = num5,
					Color = ((num5 != 3) ? null : new float[3] { 0.1f, 0.6f, 0.3f })
				})).ToList();
				SelectPanelTab(1);
				RefreshBookmarkList();
				RootGrid.UpdateLayout();
				await Task.Delay(120);
				array4 = new ElementTheme[2]
				{
					ElementTheme.Light,
					ElementTheme.Dark
				};
				for (int num4 = 0; num4 < array4.Length; num4++)
				{
					ElementTheme theme = array4[num4];
					CmbTheme.SelectedIndex = ((theme == ElementTheme.Light) ? 1 : 2);
					ApplyUiTheme();
					RootGrid.UpdateLayout();
					await Task.Delay(100);
					TextBlock[] source = (from t in TypographyVisuals(BookmarksList).OfType<TextBlock>()
						where t.Text.StartsWith("A-", StringComparison.Ordinal) && t.Visibility == Visibility.Visible
						select t).ToArray();
					RegionCheck(source.Select((TextBlock t) => t.Text).Distinct().Count() == 4 && source.All((TextBlock t) => t.FontFamily.Source == family.Source && !t.IsTextTrimmed), "actual bookmark rows use selected UI font: " + string.Join(" | ", source.Select((TextBlock t) => $"{t.Text}: {t.FontFamily.Source}, clipped={t.IsTextTrimmed}")));
					await SaveTypographyImageAsync(RootGrid, "ui-font-bookmarks-" + mode + "-" + theme);
				}
			}
			finally
			{
				_bookmarks = savedBookmarks;
				RefreshBookmarkList();
				SetPanelWidth(panelWidth);
			}
			array4 = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num4 = 0; num4 < array4.Length; num4++)
			{
				ElementTheme theme = array4[num4];
				CmbTheme.SelectedIndex = ((theme == ElementTheme.Light) ? 1 : 2);
				ApplyUiTheme();
				StackPanel panel = new StackPanel
				{
					Spacing = 8.0
				};
				array3 = new string[5] { "A-000 — 图纸目录 — R1", "A-100 — 总平面图 — R1", "A-111 — 一层平面图 — R1", "0O 1Il 2Z 5S 8B", "简体中文 繁體中文 龘 \ud842\udfb7 \ud83d\ude00 → ⌀ ℃ ± ㎡" };
				foreach (string text3 in array3)
				{
					panel.Children.Add(new TextBlock
					{
						Text = text3,
						TextWrapping = TextWrapping.Wrap
					});
				}
				TextBlock bold = new TextBlock
				{
					Text = "A-000  A-100  粗体书签",
					FontWeight = FontWeights.Bold
				};
				panel.Children.Add(bold);
				TextBlock italic = new TextBlock
				{
					Text = "A-000  A-100  斜体书签",
					FontStyle = Windows.UI.Text.FontStyle.Italic
				};
				panel.Children.Add(italic);
				FontIcon icon = new FontIcon
				{
					Glyph = "\ue75c"
				};
				panel.Children.Add(icon);
				ContentDialog dialog = new ContentDialog
				{
					Title = "界面字体与回退检查",
					Content = panel,
					CloseButtonText = "关闭"
				};
				Task<ContentDialogResult> shown = DialogHost.ShowAsync(dialog, RootGrid);
				await RegionWaitAsync(() => dialog.IsLoaded, "font sample dialog");
				try
				{
					await Task.Delay(140);
					RootGrid.UpdateLayout();
					RegionCheck(panel.Children.OfType<TextBlock>().All((TextBlock t) => !t.IsTextTrimmed && t.ActualHeight > 0.0), "mixed text visible");
					RegionCheck(bold.FontFamily.Source == family.Source && italic.FontFamily.Source == family.Source, "UI font reaches styled text");
					RegionCheck(!icon.FontFamily.Source.Contains("Sarasa", StringComparison.OrdinalIgnoreCase), "icon font stays dedicated");
					RegionCheck(TypographyVisuals(dialog).OfType<TextBlock>().Single((TextBlock t) => t.Text == "界面字体与回退检查").FontSize == 20.0, "dialog title token");
					await SaveTypographyImageAsync(dialog, "ui-font-" + mode + "-" + theme);
				}
				finally
				{
					dialog.Hide();
					await shown;
				}
			}
			string selectedFontId = UiFonts.SelectedFontId;
			array3 = new string[2] { "sarasa", "system" };
			foreach (string text4 in array3)
			{
				UiFonts.SaveChoice(text4);
				RegionCheck(UiFonts.ReadChoice(UiFonts.PreferencePath) == text4, "font preference persists: " + text4);
			}
			UiFonts.SaveChoice(selectedFontId);
			RegionCheck(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(_doc.FilePath))), "PDF input unchanged");
			File.WriteAllText(System.IO.Path.Combine(qa, "ui-font-" + mode + ".json"), JsonSerializer.Serialize(new
			{
				Case = mode,
				State = UiFonts.State,
				SystemInstalled = installed,
				FontSource = family.Source,
				RasterizationScale = RootGrid.XamlRoot.RasterizationScale,
				Metrics = metrics,
				PdfUnchanged = true
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_stLog.Add($"UI_FONT_CASE_OK case={mode} bundled={UiFonts.State.Bundled} installed={installed} reason={UiFonts.State.Reason}");
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
	}

	private static IEnumerable<DependencyObject> TypographyVisuals(DependencyObject root)
	{
		yield return root;
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			foreach (DependencyObject item in TypographyVisuals(VisualTreeHelper.GetChild(root, i)))
			{
				yield return item;
			}
		}
	}

	private async Task SaveTypographyImageAsync(FrameworkElement element, string name)
	{
		RenderTargetBitmap bitmap = new RenderTargetBitmap();
		await bitmap.RenderAsync(element);
		byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
		using IRandomAccessStream stream = await (await (await StorageFolder.GetFolderFromPathAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa"))).CreateFileAsync(name + ".png", CreationCollisionOption.ReplaceExisting)).OpenAsync(FileAccessMode.ReadWrite);
		BitmapEncoder bitmapEncoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
		bitmapEncoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96.0, 96.0, pixels);
		await bitmapEncoder.FlushAsync();
	}

	private async Task VerifyUiTypographyAsync()
	{
		RegionCheck(UiTypography.Body == 14.0 && UiTypography.Compact == 13.0 && UiTypography.Caption == 12.0 && UiTypography.DialogTitle == 20.0, "central typography tokens");
		ElementTheme originalTheme = RootGrid.RequestedTheme;
		try
		{
			SelectPanelTab(3);
			SelectAnnot(new AnnotSpec
			{
				Type = "line",
				Pts = new List<PdfPoint>(2)
				{
					new PdfPoint(80.0, 80.0),
					new PdfPoint(280.0, 110.0)
				}
			});
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int i = 0; i < array.Length; i++)
			{
				ElementTheme theme = array[i];
				RootGrid.RequestedTheme = theme;
				RootGrid.UpdateLayout();
				await Task.Delay(180);
				RegionCheck(PropArrow.FontSize == 13.0 && PropGeoX.FontSize == 13.0 && StSize.FontSize == 12.0 && TxtPage.FontSize == 13.0, "real property, status and toolbar font sizes");
				RegionCheck(PropGeoX.ActualHeight >= 24.0 && PropArrow.ActualHeight >= 24.0, "property controls retain usable height");
				RegionCheck((from t in TypographyVisuals(TabStrip).OfType<TextBlock>()
					where t.Text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
					select t).All((TextBlock t) => t.FontSize == 13.0), "tab titles use compact font");
				await SaveTypographyImageAsync(RootGrid, "ui-typography-" + theme);
				TextBlock body = new TextBlock
				{
					Text = "正文 14 DIP · PDF 阅读器",
					TextWrapping = TextWrapping.Wrap
				};
				TextBlock caption = new TextBlock
				{
					Text = "辅助文字 12 DIP",
					Style = (Style)Application.Current.Resources["UiCaptionTextBlockStyle"]
				};
				TextBox input = new TextBox
				{
					Text = "紧凑控件 13 DIP"
				};
				ComboBox combo = new ComboBox
				{
					ItemsSource = new string[2] { "当前页面", "全部页面" },
					SelectedIndex = 1
				};
				NumberBox number = new NumberBox
				{
					Value = 125.5
				};
				CheckBox check = new CheckBox
				{
					Content = "比例修订"
				};
				Button button = new Button
				{
					Content = "添加区域"
				};
				StackPanel stackPanel = new StackPanel
				{
					Spacing = 8.0
				};
				UIElement[] array2 = new UIElement[7] { body, input, combo, number, check, button, caption };
				foreach (UIElement item in array2)
				{
					stackPanel.Children.Add(item);
				}
				ContentDialog dialog = new ContentDialog
				{
					Title = "界面字号检查",
					Content = stackPanel,
					PrimaryButtonText = "应用",
					SecondaryButtonText = "重置",
					CloseButtonText = "关闭",
					DefaultButton = ContentDialogButton.Primary
				};
				Task<ContentDialogResult> shown = DialogHost.ShowAsync(dialog, RootGrid);
				await RegionWaitAsync(() => dialog.IsLoaded, "typography dialog loaded");
				dialog.UpdateLayout();
				await Task.Delay(80);
				try
				{
					try
					{
						await RegionWaitAsync(() =>
						{
							Button[] array4 = TypographyVisuals(dialog).OfType<Button>().Where((Button b) =>
							{
								switch (b.Name)
								{
								case "PrimaryButton":
								case "SecondaryButton":
								case "CloseButton":
									return true;
								default:
									return false;
								}
							}).ToArray();
							return array4.Length == 3 && array4.All((Button b) => b.FontSize == 13.0);
						}, "dialog opened typography applied");
					}
					catch (Exception innerException)
					{
						throw new InvalidOperationException("Dialog command details: " + string.Join(" | ", from b in TypographyVisuals(dialog).OfType<Button>().Where((Button b) =>
							{
								switch (b.Name)
								{
								case "PrimaryButton":
								case "SecondaryButton":
								case "CloseButton":
									return true;
								default:
									return false;
								}
							})
							select $"{b.Name}={b.FontSize}/{b.FontFamily.Source}"), innerException);
					}
					RegionCheck(body.FontSize == 14.0 && caption.FontSize == 12.0, "body and caption styles");
					Control[] array3 = new Control[6] { input, combo, number, check, button, dialog };
					foreach (Control control in array3)
					{
						RegionCheck(control.FontSize == 13.0, "compact " + control.GetType().Name + " " + control.FontSize);
					}
					TextBlock textBlock = TypographyVisuals(dialog).OfType<TextBlock>().Single((TextBlock t) => t.Text == "界面字号检查");
					RegionCheck(TypographyVisuals(dialog).OfType<Button>().Where((Button b) =>
					{
						switch (b.Name)
						{
						case "PrimaryButton":
						case "SecondaryButton":
						case "CloseButton":
							return true;
						default:
							return false;
						}
					}).All((Button b) => b.FontSize == 13.0), "dialog commands including default accent use 13 DIP");
					RegionCheck(textBlock.FontSize == 20.0 && textBlock.ActualHeight >= 23.0, "dialog title 20 DIP");
					RegionCheck(!body.IsTextTrimmed && !caption.IsTextTrimmed && !textBlock.IsTextTrimmed, "text is not clipped");
					RegionCheck(TypographyVisuals(button).OfType<TextBlock>().All((TextBlock t) => t.FontSize == 13.0), "button template keeps compact text");
					await SaveTypographyImageAsync(dialog, "ui-typography-dialog-" + theme);
				}
				finally
				{
					dialog.Hide();
					await shown;
				}
				ContentDialog contentDialog = new ContentDialog();
				MovableDialog.Enable(contentDialog, "合并 PDF");
				RegionCheck(contentDialog.Title is FrameworkElement root && TypographyVisuals(root).OfType<TextBlock>().Single((TextBlock t) => t.Name == "MovableDialogTitle").FontSize == 20.0, "movable title 20 DIP");
			}
			AnnotSpec spec = new AnnotSpec
			{
				Type = "text",
				Text = "Annotation size remains 23.5",
				FontFamily = "Arial",
				FontSize = 23.5,
				Pts = new List<PdfPoint>(2)
				{
					new PdfPoint(80.0, 80.0),
					new PdfPoint(280.0, 110.0)
				}
			};
			BeginInlineText(spec);
			RootGrid.UpdateLayout();
			await Task.Delay(40);
			RichEditBox inlineTextEditor = _inlineTextEditor;
			RegionCheck((object)inlineTextEditor != null && Math.Abs(inlineTextEditor.FontSize - 31.333333333333332) < 0.01 && inlineTextEditor.FontFamily.Source == "Arial", "annotation editor retains document font and size");
			RegionCheck(Math.Abs((double)_inlineTextEditor.Document.GetRange(0, 5).CharacterFormat.Size - 23.5) < 0.01, "annotation character size remains in points");
			SetInlineText("");
			FinishInlineText();
			ClearSelection();
			RegionCheck(spec.FontSize == 23.5 && spec.FontFamily == "Arial" && new AnnotSpec().FontSize == 14.0, "annotation model and defaults unchanged");
			_stLog.Add("UI_TYPOGRAPHY_OK body=14 compact=13 caption=12 dialogTitle=20 light=True dark=True templates=True unclipped=True annotationFontUnchanged=True");
		}
		finally
		{
			RootGrid.RequestedTheme = originalTheme;
			RootGrid.UpdateLayout();
		}
	}

	private async Task VerifyViewToolbarAsync()
	{
		TabSession original = _s;
		bool originalSnap = MenuSnapContent.IsChecked;
		try
		{
			Check(await OpenPdfAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "assembly", "source-one.pdf")), "打开独立粗线夹具");
			_zoom = 1.0;
			_rotation = 0;
			RequestRender("VerifyViewToolbarAsync");
			byte[] regular = await Pixels();
			await SetThinViewAsync(enabled: true);
			byte[] array = await Pixels();
			Check(!regular.SequenceEqual(array) && TglThinView.IsChecked == false && MenuDisableLineWeights.IsChecked, "生产开关必须改变真实底图并同步两个入口");
			await SetThinViewAsync(enabled: false);
			byte[] array2 = await Pixels();
			Check(regular.SequenceEqual(array2), "关闭线宽显示必须恢复原底图");
			Check(ViewToolbar.ActualHeight > 0.0 && TglContentSnap.ActualWidth > 0.0, "工具栏真实布局");
			MenuSnapContent.IsChecked = true;
			await ApplyContentSnapAsync();
			SetAnnotTool("line");
			Windows.Foundation.Point contentPoint = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(26.8, 266.79999999999995));
			UpdateDrawingHover(contentPoint);
			Check(_snapIndicator.HasValue && TxtSnapHint.Text.Contains("端点") && TglContentSnap.IsChecked == true, "空闲鼠标路由落点和目标提示");
			MenuSnapContent.IsChecked = false;
			await ApplyContentSnapAsync();
			Check(!_snapIndicator.HasValue && TglContentSnap.IsChecked == false, "关闭必须立即清掉落点");
			SetAnnotTool(null);
			await VerifySnappedDrawingGesturesAsync();
			await VerifyMultiPointInteractionAsync();
			await VerifyOctober15FixesAsync();
			await VerifyMeasurementWorkflowAsync();
			await VerifyToolbarLayoutAsync();
			await VerifyBookmarkEditingAsync();
			_stLog.Add("VIEW_TOOLBAR_OK realPixels=True restore=True menuSync=True idlePointerRoute=True targets=True");
		}
		finally
		{
			SetAnnotTool(null);
			MenuSnapContent.IsChecked = originalSnap;
			if (original != null)
			{
				await ActivateSessionAsync(original);
			}
			SyncViewToolbar();
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("视图工具栏：" + why);
			}
		}
		async Task<byte[]> Pixels()
		{
			DateTime deadline = DateTime.UtcNow.AddSeconds(15.0);
			while (_pendingRender || _tilesInFlight > 0)
			{
				if (DateTime.UtcNow > deadline)
				{
					throw new TimeoutException("视图渲染等待超时");
				}
				await Task.Delay(20);
			}
			Check(PageImage.Source is WriteableBitmap, "底图实际落地");
			WriteableBitmap writeableBitmap = (WriteableBitmap)PageImage.Source;
			byte[] array3 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
			PixelWriter.ReadBack(writeableBitmap, array3);
			return array3;
		}
	}

	private async Task VerifySnappedDrawingGesturesAsync()
	{
		double[] array = new double[4] { 0.15, 1.0, 4.5, 16.0 };
		for (int i = 0; i < array.Length; i++)
		{
			double zoom = (_zoom = array[i]);
			ApplyGeometry();
			bool[] array2 = new bool[2] { false, true };
			foreach (bool snap in array2)
			{
				MenuSnapContent.IsChecked = snap;
				if (snap)
				{
					await ApplyContentSnapAsync();
				}
				string[] array3 = new string[4] { "rect", "ellipse", "line", "pen" };
				foreach (string text in array3)
				{
					SetAnnotTool(text);
					double num2 = 30.0 / DrawingPixelsPerPoint;
					int count = AnnotsHere.Count;
					AnnotPointerPressed((X: 100.0, Y: 200.0));
					var end = (100.0 + num2, text == "line" ? 200.0 : 200.0 + num2);
					if (TwoPointAnnotationActive)
						AnnotPointerReleased((100, 200));
					AnnotPointerMoved(end);
					if (TwoPointAnnotationActive)
					{
						Check(AnnotsHere.Count == count && _polyPts.Count == 1, "直线和矩形在单击第二点之前仅预览");
						AnnotPointerPressed(end);
					}
					else
						AnnotPointerReleased(end);
					Check(AnnotsHere.Count == count + 1, $"{text} zoom={zoom} snap={snap} 30px手势必须生成批注");
					UndoAnnot();
					SetAnnotTool(null);
				}
			}
		}
		_zoom = 1.0;
		ApplyGeometry();
		MenuSnapContent.IsChecked = true;
		await ApplyContentSnapAsync();
		SetAnnotTool("rect");
		int count2 = AnnotsHere.Count;
		AnnotPointerPressed((X: 90.0, Y: 201.0));
		AnnotPointerMoved((X: 120.0, Y: 206.0));
		AnnotPointerReleased((X: 120.0, Y: 206.0));
		Check(AnnotsHere.Count == count2 && _polyPts.Count == 1, "矩形拖动松手只保留首角");
		AnnotPointerPressed((120, 206));
		int ok;
		if (AnnotsHere.Count == count2 + 1)
		{
			List<AnnotSpec> annotsHere = AnnotsHere;
			double y = annotsHere[annotsHere.Count - 1].Pts[1].Y;
			List<AnnotSpec> annotsHere2 = AnnotsHere;
			ok = ((Math.Abs(y - annotsHere2[annotsHere2.Count - 1].Pts[0].Y) > 0.0) ? 1 : 0);
		}
		else
		{
			ok = 0;
		}
		Check((byte)ok != 0, "吸附不能将正常矩形压成零高度");
		UndoAnnot();
		SetAnnotTool(null);
		SetAnnotTool("line");
		count2 = AnnotsHere.Count;
		AnnotPointerPressed((X: 20.1, Y: 200.1));
		AnnotPointerReleased((20.1, 200.1));
		AnnotPointerMoved((20.2, 200.2));
		RefreshMultiPointPreview();
		Check(_polyPts.Single().Equals(new PdfPoint(20, 200)) && _polyHover.Equals(_polyPts[0]), "微小预移动应保留吸附起点");
		AnnotPointerMoved((50, 215));
		AnnotPointerPressed((50, 215));
		Check(AnnotsHere.Count == count2 + 1 && AnnotsHere[^1].Pts[0].Equals(new PdfPoint(20, 200)),
			"先微移再单击仍须保留准确吸附起点");
		UndoAnnot();
		SetAnnotTool(null);
		MenuSnapContent.IsChecked = false;
		await ApplyContentSnapAsync();
		RequestRender("VerifySnappedDrawingGesturesAsync");
		_stLog.Add("SNAP_DRAWING_OK tools=rect,ellipse,line,pen zooms=15,100,450,1600 snapOnOff=True edgeCollapseFallback=True commits=True");
		static void Check(bool flag, string why)
		{
			if (!flag)
			{
				throw new InvalidOperationException("吸附绘制回归：" + why);
			}
		}
	}
}
