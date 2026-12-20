using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class ColorProcessDialog : ContentDialog
{
	public sealed record PreviewFrames(RenderedBitmap Original, RenderedBitmap Processed, string Summary, double Zoom = 1.0);

	private readonly int _currentPage;

	private readonly int _pageCount;

	private bool _ready;

	private bool _syncPages;

	private bool _closed;

	private int _sourcePage = -1;

	private uint? _customSource;

	private CancellationTokenSource? _previewCancel;

	private PreviewFrames? _frames;

	internal int[]? LayerScope { get; set; }

	public Func<int, ColorProcessingOptions, CancellationToken, Task<PreviewFrames>>? PreviewProvider { get; set; }

	public Func<int, CancellationToken, Task<List<ColorUsage>>>? SourceColorsProvider { get; set; }

	public ColorProcessingOptions? Options { get; private set; }

	public List<int> Pages { get; private set; } = new List<int>();

	public bool Canceled { get; private set; } = true;

	internal double ToleranceSliderValue => SldTol.Value;

	internal double BwSliderValue => SldBw.Value;

	internal string ToleranceText => TxtTol.Text;

	internal string BwText => TxtBw.Text;

	internal int SourceItemCount => CmbSource.Items.Count;

	internal Visibility BwPanelVisibility => PnlBw.Visibility;

	internal Visibility ColorSettingsVisibility => GrpColorSettings.Visibility;

	internal Visibility SourceRowVisibility => RowSourceColor.Visibility;

	internal Visibility ToleranceRowVisibility => RowTolerance.Visibility;

	internal ColorEditor TestTargetEditor => TargetEditor;

	internal bool HasPreview => PreviewImage.Source is WriteableBitmap;

	internal string PreviewStatus => TxtPreview.Text;

	internal byte[]? DisplayedPreviewPixels => (PreviewImage.Source as WriteableBitmap)?.PixelBuffer.ToArray();

	internal void SetLayerScope(int[] indices, string? names = null)
	{
		LayerScope = indices.ToArray();
		CmbRange.SelectedIndex = 1;
		SelectMode(3);
		LayerHint.Visibility = Visibility.Collapsed;
		if (!string.IsNullOrEmpty(names))
		{
			LayerNames.Text = names;
			LayerNames.Visibility = Visibility.Visible;
			ToolTipService.SetToolTip(LayerNames, names);
		}
		LayerHint.Text = UiText.CurrentLanguage == "en-US"
			? "On other pages, match by layer ID first, then by a unique name. Ambiguous names are skipped."
			: "跨页优先匹配原图层，其次匹配该页唯一同名图层。无法区分的重名图层会跳过。";
	}

	public ColorProcessDialog(int currentPage, int pageCount, List<ColorUsage>? pageColors)
	{
		InitializeComponent();
		_currentPage = Math.Clamp(currentPage, 0, Math.Max(0, pageCount - 1));
		_pageCount = Math.Max(1, pageCount);
		TargetEditor.SetValue(ColorEditor.LastColor);
		BuildSourceList(pageColors);
		RadioButton[] array = new RadioButton[4] { RdoGray, RdoBw, RdoModify, RdoUnified };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Checked += (object _, RoutedEventArgs _) =>
			{
				SyncModePanels();
				SchedulePreview();
			};
		}
		CheckBox[] array2 = new CheckBox[6] { ChkText, ChkPaths, ChkImages, ChkWhite, ChkAlpha, ChkNoColor };
		foreach (CheckBox obj in array2)
		{
			obj.Checked += (object _, RoutedEventArgs _) =>
			{
				SchedulePreview();
			};
			obj.Unchecked += (object _, RoutedEventArgs _) =>
			{
				SchedulePreview();
			};
		}
		CmbTargetKind.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			SchedulePreview();
		};
		CmbRange.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			LayerHint.Visibility = LayerScope != null && CmbRange.SelectedIndex != 1 ? Visibility.Visible : Visibility.Collapsed;
			TxtRange.IsEnabled = (CmbRange.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "custom";
			SchedulePreview();
		};
		TxtRange.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			SchedulePreview();
		};
		CmbSource.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			_customSource = null;
			BtnPickSource.Content = UiText.L("自定义源色…");
			SchedulePreview();
		};
		CmbPreviewPage.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			if (!_syncPages)
			{
				SchedulePreview();
			}
		};
		TargetEditor.ValueChanged += (object? _, EventArgs _) =>
		{
			SchedulePreview();
		};
		SldTol.ValueChanged += (object _, RangeBaseValueChangedEventArgs _) =>
		{
			TxtTol.Text = SldTol.Value.ToString("0");
			SchedulePreview();
		};
		SldBw.ValueChanged += (object _, RangeBaseValueChangedEventArgs _) =>
		{
			TxtBw.Text = SldBw.Value.ToString("0");
			SchedulePreview();
		};
		Closing += OnClosing;
		Closed += (ContentDialog _, ContentDialogClosedEventArgs _) =>
		{
			_closed = true;
			_previewCancel?.Cancel();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			SchedulePreview();
		};
		_ready = true;
		SyncModePanels();
		UpdatePreviewPages(new List<int> { _currentPage });
	}

	internal void SelectMode(int index)
	{
		(index switch
		{
			1 => (ToggleButton)RdoBw, 
			2 => RdoModify, 
			3 => RdoUnified, 
			_ => RdoGray, 
		}).IsChecked = true;
	}

	internal void BuildSourceList(List<ColorUsage>? colors)
	{
		CmbSource.Items.Clear();
		foreach (ColorUsage item in from c in colors ?? new List<ColorUsage>()
			where c.Count > 0
			orderby c.Count descending
			select c)
		{
			CmbSource.Items.Add(new ComboBoxItem
			{
				Content = UiText.LF($"{item.Hex}  · {item.Count} 处"),
				Tag = PdfContentOps.Pack(item.R, item.G, item.B)
			});
		}
		if (CmbSource.Items.Count == 0)
		{
			CmbSource.Items.Add(new ComboBoxItem
			{
				Content = UiText.L("自定义源色或等待枚举"),
				Tag = 4278190080u
			});
		}
		CmbSource.SelectedIndex = 0;
	}

	internal uint? CurrentSourceColor()
	{
		return _customSource ?? ((CmbSource.SelectedItem as ComboBoxItem)?.Tag as uint?);
	}

	private void BtnPickSource_Click(object sender, RoutedEventArgs e)
	{
		ColorEditor editor = new ColorEditor();
		editor.SetValue((uint)(((int?)CurrentSourceColor()) ?? (-16777216)));
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 8.0
		};
		stackPanel.Children.Add(editor);
		Button button = new Button
		{
			Content = UiText.L("使用此源色")
		};
		stackPanel.Children.Add(button);
		Flyout flyout = new Flyout
		{
			Content = stackPanel,
			FlyoutPresenterStyle = ColorEditor.FlyoutStyle()
		};
		button.Click += (object _, RoutedEventArgs _) =>
		{
			if (editor.TryCommit())
			{
				_customSource = editor.Value;
				editor.Remember();
				Button btnPickSource = BtnPickSource;
				int? selectedIndex = editor.AciGrid.SelectedIndex;
				string content;
				if (selectedIndex.HasValue)
				{
					int valueOrDefault = selectedIndex.GetValueOrDefault();
					content = $"ACI {valueOrDefault} · #{editor.Value & 0xFFFFFF:X6}";
				}
				else
				{
					content = UiText.LF($"自定义 #{editor.Value & 0xFFFFFF:X6}");
				}
				btnPickSource.Content = content;
				flyout.Hide();
				SchedulePreview();
			}
		};
		flyout.ShowAt(BtnPickSource);
	}

	internal void SyncModePanels()
	{
		bool valueOrDefault = RdoModify.IsChecked == true;
		bool valueOrDefault2 = RdoUnified.IsChecked == true;
		GrpColorSettings.Visibility = ((!(valueOrDefault | valueOrDefault2)) ? Visibility.Collapsed : Visibility.Visible);
		TxtColorSettingsHeader.Text = (valueOrDefault2 ? UiText.L("统一颜色设置") : UiText.L("替换颜色设置"));
		StackPanel rowSourceColor = RowSourceColor;
		Visibility visibility = (RowTolerance.Visibility = ((!valueOrDefault) ? Visibility.Collapsed : Visibility.Visible));
		rowSourceColor.Visibility = visibility;
		ChkNoColor.Visibility = ((!valueOrDefault) ? Visibility.Collapsed : Visibility.Visible);
		ChkWhite.Visibility = ((!valueOrDefault2) ? Visibility.Collapsed : Visibility.Visible);
		PnlBw.Visibility = ((RdoBw.IsChecked != true) ? Visibility.Collapsed : Visibility.Visible);
	}

	internal bool TryBuildOptions(out ColorProcessingOptions options, out List<int> pages, out string error)
	{
		options = new ColorProcessingOptions();
		pages = new List<int>();
		error = "";
		options.LayerIndices = LayerScope?.ToArray();
		if (LayerScope != null && CmbRange.SelectedIndex != 1) options.LayerSourcePage = _currentPage;
		try
		{
			options.Mode = ((RdoBw.IsChecked == true) ? ColorProcessMode.BlackAndWhite : ((RdoModify.IsChecked == true) ? ColorProcessMode.ModifyColors : ((RdoUnified.IsChecked == true) ? ColorProcessMode.UnifiedColor : ColorProcessMode.Grayscale)));
			options.ProcessText = ChkText.IsChecked == true;
			options.ProcessPaths = ChkPaths.IsChecked == true;
			options.ProcessImages = ChkImages.IsChecked == true;
			if (!options.ProcessText && !options.ProcessPaths && !options.ProcessImages)
			{
				throw new FormatException(UiText.L("请选择至少一种处理内容。"));
			}
			options.Target = ((CmbTargetKind.SelectedIndex == 0) ? ColorTargetKind.Fill : ((CmbTargetKind.SelectedIndex == 1) ? ColorTargetKind.Stroke : ColorTargetKind.Both));
			options.BlackWhiteThreshold = (int)Math.Round(SldBw.Value);
			options.PreserveAlpha = ChkAlpha.IsChecked == true;
			options.PreserveWhite = options.Mode == ColorProcessMode.UnifiedColor && ChkWhite.IsChecked == true;
			bool flag = options.Mode == ColorProcessMode.ModifyColors && ChkNoColor.IsChecked == true;
			ColorProcessMode mode = options.Mode;
			if ((uint)(mode - 2) <= 1u)
			{
				if (!flag && !TargetEditor.TryCommit())
				{
					throw new FormatException(UiText.L("目标色无效：ACI 为 1–255，RGB 为 0–255，HEX 为六位颜色。"));
				}
				uint argb = (uint)(((int?)CurrentSourceColor()) ?? (-16777216));
				uint value = TargetEditor.Value;
				options.Rules.Add(new ColorReplaceRule
				{
					SourceR = PdfContentOps.R(argb),
					SourceG = PdfContentOps.G(argb),
					SourceB = PdfContentOps.B(argb),
					TargetR = PdfContentOps.R(value),
					TargetG = PdfContentOps.G(value),
					TargetB = PdfContentOps.B(value),
					NoColor = flag,
					Tolerance = SldTol.Value,
					Target = options.Target
				});
			}
			ref List<int> reference = ref pages;
			object obj;
			if (CmbRange.SelectedIndex != 0)
			{
				obj = ((CmbRange.SelectedIndex == 1) ? new List<int> { _currentPage } : RegionBookmarkText.ParsePages(TxtRange.Text, _pageCount).ToList());
			}
			else
			{
				obj = Enumerable.Range(0, _pageCount).ToList();
			}
			reference = (List<int>)obj;
			return true;
		}
		catch (FormatException ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
	{
		if (args.Result != ContentDialogResult.Primary)
		{
			return;
		}
		if (!TryBuildOptions(out ColorProcessingOptions options, out List<int> pages, out string error))
		{
			args.Cancel = true;
			TxtError.Text = error;
			return;
		}
		Options = options;
		Pages = pages;
		Canceled = false;
		ColorProcessMode mode = options.Mode;
		if ((uint)(mode - 2) <= 1u)
		{
			TargetEditor.Remember();
		}
		_previewCancel?.Cancel();
	}

	private void UpdatePreviewPages(List<int> pages)
	{
		if ((from i in CmbPreviewPage.Items.OfType<ComboBoxItem>()
			select (int)i.Tag).ToList().SequenceEqual(pages))
		{
			return;
		}
		int item = ((CmbPreviewPage.SelectedItem is ComboBoxItem comboBoxItem) ? ((int)comboBoxItem.Tag) : _currentPage);
		_syncPages = true;
		try
		{
			CmbPreviewPage.Items.Clear();
			foreach (int page in pages)
			{
				CmbPreviewPage.Items.Add(new ComboBoxItem
				{
					Content = UiText.LF($"第 {page + 1} 页"),
					Tag = page
				});
			}
			CmbPreviewPage.SelectedIndex = Math.Max(0, pages.IndexOf(item));
		}
		finally
		{
			_syncPages = false;
		}
	}

	private async void SchedulePreview()
	{
		if (!_ready || _closed)
		{
			return;
		}
		_previewCancel?.Cancel();
		CancellationTokenSource cancel = (_previewCancel = new CancellationTokenSource());
		try
		{
			if (!TryBuildOptions(out ColorProcessingOptions options, out List<int> pages, out string error))
			{
				IsPrimaryButtonEnabled = false;
				TxtError.Text = error;
				PreviewImage.Source = null;
				_frames = null;
				return;
			}
			IsPrimaryButtonEnabled = true;
			TxtError.Text = "";
			UpdatePreviewPages(pages);
			TargetEditor.Visibility = ((options.Mode == ColorProcessMode.ModifyColors && ChkNoColor.IsChecked == true) ? Visibility.Collapsed : Visibility.Visible);
			TxtScope.Text = UiText.L("可编辑批注保持原样；已扁平化批注随页面改色。渐变及不支持的图案保留原色。") + (options.ProcessImages ? UiText.L(" 图片将重新编码；软蒙版图片的透明度可能改变，超大图像会阻止本次应用并报告。") : UiText.L(" 图片保持原样。")) + ((pages.Count < _pageCount) ? UiText.L(" 跨页共享的 Form 资源可能同时影响引用它的页面。") : "");
			if (PreviewProvider == null)
			{
				TxtPreview.Text = UiText.L("预览不可用");
				return;
			}
			TxtPreview.Text = UiText.L("正在更新预览…");
			await Task.Delay(160, cancel.Token);
			int page = (((CmbPreviewPage.SelectedItem as ComboBoxItem)?.Tag is int num) ? num : pages[0]);
			if (options.Mode == ColorProcessMode.ModifyColors && SourceColorsProvider != null && _sourcePage != page)
			{
				List<ColorUsage> colors = await SourceColorsProvider(page, cancel.Token);
				cancel.Token.ThrowIfCancellationRequested();
				_sourcePage = page;
				bool ready = _ready;
				_ready = false;
				try
				{
					BuildSourceList(colors);
				}
				finally
				{
					_ready = ready;
				}
				if (!TryBuildOptions(out options, out pages, out error))
				{
					throw new FormatException(error);
				}
			}
			PreviewFrames previewFrames = await PreviewProvider(page, options, cancel.Token);
			if (!_closed && _previewCancel == cancel)
			{
				cancel.Token.ThrowIfCancellationRequested();
				_frames = previewFrames;
				ShowFrame();
				TxtPreview.Text = previewFrames.Summary + UiText.L(" · 预览仅显示页面内容");
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			if (!_closed && _previewCancel == cancel)
			{
				TxtPreview.Text = UiText.L("预览失败：") + ex2.Message;
				IsPrimaryButtonEnabled = false;
			}
		}
		finally
		{
			if (_previewCancel != cancel || _closed)
			{
				cancel.Dispose();
			}
		}
	}

	private void ShowFrame()
	{
		if (_frames == null)
		{
			return;
		}
		RenderedBitmap processed = _frames.Processed;
		if (processed.Pixels != null && processed.Width > 0 && processed.Height > 0)
		{
			WriteableBitmap writeableBitmap = new WriteableBitmap(processed.Width, processed.Height);
			using (Stream stream = writeableBitmap.PixelBuffer.AsStream())
			{
				stream.Write(processed.Pixels, 0, processed.Pixels.Length);
			}
			writeableBitmap.Invalidate();
			PreviewImage.Source = writeableBitmap;
		}
	}

	internal void SetRangeForTest(int index, string text = "")
	{
		CmbRange.SelectedIndex = index;
		TxtRange.Text = text;
	}
}
