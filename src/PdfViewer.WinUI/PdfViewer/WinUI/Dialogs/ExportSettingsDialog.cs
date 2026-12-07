using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class ExportSettingsDialog : ContentDialog
{
	private readonly double _pageWpt;

	private readonly double _pageHpt;

	public int SelectedDpi { get; private set; } = 150;

	public OverlayCompositor.DisplayMode SelectedMode { get; private set; }

	internal string EstimateText => TxtEstimate.Text;

	internal int DpiOptionCount => CmbDpi.Items.Count;

	public ExportSettingsDialog(double pageWpt, double pageHpt, int defaultDpi, OverlayCompositor.DisplayMode defaultMode, bool vector = false)
	{
		InitializeComponent();
		MovableDialog.Enable(this, vector ? UiText.L("导出对比成果（矢量 PDF）") : UiText.L("导出对比成果（位图 PDF）"));
		_pageWpt = pageWpt;
		_pageHpt = pageHpt;
		int[] array = new int[4] { 150, 300, 600, 1200 };
		int num = 0;
		for (int i = 1; i < array.Length; i++)
		{
			if (Math.Abs(array[i] - defaultDpi) < Math.Abs(array[num] - defaultDpi))
			{
				num = i;
			}
		}
		CmbDpi.SelectedIndex = num;
		CmbMode.SelectedIndex = defaultMode == OverlayCompositor.DisplayMode.Screen ? 1 : 0;
		UpdateEstimate();
		if (vector)
		{
			VectorExportNotice.Visibility = Visibility.Visible;
			VectorExportNotice.IsOpen = true;
			PrimaryButtonText = UiText.L("导出");
			DpiLabel.Visibility = (CmbDpi.Visibility = Visibility.Collapsed);
			TxtEstimate.Visibility = Visibility.Collapsed;
			TxtFormat.Text = UiText.L("保留矢量路径和可搜索文字，支持正片叠底与滤色。原有图片仍为图片；像素差异阈值不写入矢量 PDF。");
		}
	}

	internal int CurrentDpi()
	{
		string text = (CmbDpi.SelectedItem as ComboBoxItem)?.Tag?.ToString();
		if (text == null || !int.TryParse(text, out var result))
		{
			return 150;
		}
		return result;
	}

	internal OverlayCompositor.DisplayMode CurrentMode() =>
		(CmbMode.SelectedItem as ComboBoxItem)?.Tag as string == "2"
			? OverlayCompositor.DisplayMode.Screen : OverlayCompositor.DisplayMode.Blend;

	private void Cmb_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		UpdateEstimate();
		SelectedDpi = CurrentDpi();
		SelectedMode = CurrentMode();
	}

	internal void UpdateEstimate()
	{
		if (!(TxtEstimate == null))
		{
			if (Math.Max(_pageWpt, _pageHpt) <= 0.0)
			{
				TxtEstimate.Text = "";
				return;
			}
			int num = CurrentDpi();
			OverlayRasterExport.Plan plan = OverlayRasterExport.Plan.Create(_pageWpt, _pageHpt, num);
			TxtEstimate.Text = UiText.LF($"页面 {_pageWpt:0}×{_pageHpt:0} pt\u3000→\u3000预计输出 ") + UiText.LF($"{plan.Width} × {plan.Height} px · {num} DPI\n分块导出，不降低分辨率；高 DPI 大图纸耗时较长，可取消。");
		}
	}

	internal void CommitSelection()
	{
		SelectedDpi = CurrentDpi();
		SelectedMode = CurrentMode();
	}

	internal void SelectDpiOption(int index)
	{
		if (index >= 0 && index < CmbDpi.Items.Count)
		{
			CmbDpi.SelectedIndex = index;
			CommitSelection();
		}
	}
}
