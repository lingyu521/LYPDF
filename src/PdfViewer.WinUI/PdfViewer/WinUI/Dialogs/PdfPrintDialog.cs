using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Localization;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using Windows.Foundation;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class PdfPrintDialog : ContentDialog
{
	private readonly PdfDocument _snapshot;

	private readonly Window _owner;

	private readonly int _current;

	private bool _ready;

	private bool _closed;

	private int _previewIndex;

	private int _generation;

	private readonly List<Task> _previews = new List<Task>();

	internal WindowsPdfPrinter? Printer { get; private set; }

	internal int[] Pages { get; private set; } = Array.Empty<int>();

	internal bool Fit => ScaleMode.SelectedIndex == 0;

	internal double ScalePercent
	{
		get
		{
			if (ScaleMode.SelectedIndex != 2)
			{
				return 100.0;
			}
			return Percent.Value;
		}
	}

	internal bool Rotate => AutoRotate.IsChecked == true;

	internal bool Centered => Center.IsChecked == true;

	internal bool PrintAnnotations => Annotations.IsChecked == true;

	internal bool Grayscale => Gray.IsChecked == true;

	internal int CopyCount => (int)Copies.Value;

	internal bool Collated => Collate.IsChecked == true;

	internal int PreviewCount { get; private set; }

	internal MovableDialog.DragState DragState { get; }

	internal PdfPrintDialog(PdfDocument snapshot, int current, Window owner)
	{
		InitializeComponent();
		_snapshot = snapshot;
		_current = current;
		_owner = owner;
		DragState = MovableDialog.Enable(this, UiText.L("打印 PDF"));
		PageRange.Text = (current + 1).ToString();
		try
		{
			string[] array = WindowsPdfPrinter.Names();
			PrinterList.ItemsSource = array;
			PrinterList.SelectedItem = array.FirstOrDefault((string p) => p == WindowsPdfPrinter.DefaultName()) ?? array.FirstOrDefault();
		}
		catch (Exception ex)
		{
			ErrorText.Text = ex.Message;
		}
		_ready = true;
		SelectPrinter();
		Closing += (ContentDialog _, ContentDialogClosingEventArgs e) =>
		{
			if (e.Result == ContentDialogResult.Primary && !Validate())
			{
				e.Cancel = true;
			}
		};
		Closed += (ContentDialog _, ContentDialogClosedEventArgs _) =>
		{
			_closed = true;
			_generation++;
		};
	}

	private void Printer_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (_ready)
		{
			SelectPrinter();
		}
	}

	private void SelectPrinter()
	{
		Printer?.Dispose();
		Printer = null;
		try
		{
			if (!(PrinterList.SelectedItem is string name))
			{
				throw new IOException(UiText.L("未发现可用打印机，请先在 Windows 中添加打印机。"));
			}
			Printer = new WindowsPdfPrinter(name);
			PaperInfo.Text = UiText.LF($"纸张 {Printer.Paper.Width * 25.4 / 72.0:0.#} × {Printer.Paper.Height * 25.4 / 72.0:0.#} mm · {Printer.DpiX:0} DPI");
		}
		catch (Exception ex)
		{
			ErrorText.Text = ex.Message;
			IsPrimaryButtonEnabled = false;
			return;
		}
		Refresh();
	}

	private void Properties_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			WindowsPdfPrinter? printer = Printer;
			if (printer != null && printer.Properties(WindowNative.GetWindowHandle(_owner)))
			{
				PaperInfo.Text = UiText.LF($"纸张 {Printer.Paper.Width * 25.4 / 72.0:0.#} × {Printer.Paper.Height * 25.4 / 72.0:0.#} mm · {Printer.DpiX:0} DPI");
				Refresh();
			}
		}
		catch (Exception ex)
		{
			ErrorText.Text = ex.Message;
		}
	}

	private bool Validate()
	{
		try
		{
			if (Printer == null)
			{
				throw new IOException(UiText.L("请选择可用的打印机。"));
			}
			if (!double.IsFinite(Copies.Value) || Copies.Value < 1.0 || Copies.Value > 99.0 || Copies.Value != Math.Truncate(Copies.Value))
			{
				throw new FormatException(UiText.L("份数须为 1–99 的整数。"));
			}
			if (!double.IsFinite(ScalePercent) || ScalePercent < 1.0 || ScalePercent > 1000.0)
			{
				throw new FormatException(UiText.L("比例须在 1–1000% 范围内。"));
			}
			PdfPrintDialog pdfPrintDialog = this;
			string range;
			if (RangeMode.SelectedIndex != 0)
			{
				range = ((RangeMode.SelectedIndex == 1) ? (_current + 1).ToString() : PageRange.Text);
			}
			else
			{
				range = "all";
			}
			pdfPrintDialog.Pages = PdfPrintLayout.Pages(range, _snapshot.PageCount, Parity.SelectedIndex, Reverse.IsChecked == true);
			ErrorText.Text = "";
			return true;
		}
		catch (Exception ex)
		{
			ErrorText.Text = ex.Message;
			return false;
		}
	}

	private void Option_Changed(object sender, SelectionChangedEventArgs e)
	{
		Refresh();
	}

	private void Text_Changed(object sender, TextChangedEventArgs e)
	{
		Refresh();
	}

	private void Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
	{
		Refresh();
	}

	private void Check_Changed(object sender, RoutedEventArgs e)
	{
		Refresh();
	}

	private void Previous_Click(object sender, RoutedEventArgs e)
	{
		_previewIndex = Math.Max(0, _previewIndex - 1);
		Refresh();
	}

	private void Next_Click(object sender, RoutedEventArgs e)
	{
		_previewIndex = Math.Min(Pages.Length - 1, _previewIndex + 1);
		Refresh();
	}

	internal Task DrainAsync()
	{
		return Task.WhenAll(_previews);
	}

	internal void Refresh()
	{
		if (!_ready || _closed)
		{
			return;
		}
		PageRange.IsEnabled = RangeMode.SelectedIndex == 2;
		Percent.IsEnabled = ScaleMode.SelectedIndex == 2;
		_generation++;
		IsPrimaryButtonEnabled = Validate();
		if (!IsPrimaryButtonEnabled)
		{
			PagePreview.Source = null;
			return;
		}
		_previewIndex = Math.Clamp(_previewIndex, 0, Pages.Length - 1);
		Task item = RenderPreviewAsync(_generation);
		_previews.RemoveAll((Task t) => t.IsCompleted);
		_previews.Add(item);
	}

	private async Task RenderPreviewAsync(int generation)
	{
		int index = Pages[_previewIndex];
		PrintPaper paper = Printer.Paper;
		bool annotations = PrintAnnotations;
		bool gray = Grayscale;
		(double, double) pageSize = _snapshot.GetPageSize(index);
		PrintPlacement placement = PdfPrintLayout.Place(pageSize.Item1, pageSize.Item2, paper, Fit, ScalePercent, Rotate, Centered);
		PreviewPage.Text = UiText.LF($"{_previewIndex + 1} / {Pages.Length} · 第 {index + 1} 页");
		PreviewInfo.Text = UiText.LF($"缩放 {placement.Scale * 100.0:0.#}% · 共 {Pages.Length * CopyCount} 张") + (placement.Clipped ? UiText.L(" · 超出可打印区域的部分将被裁切") : "") + UiText.L("\n虚线表示打印机的可打印区域。");
		double num = Math.Min(290.0 / paper.Width, 390.0 / paper.Height);
		PaperCanvas.Width = paper.Width * num;
		PaperCanvas.Height = paper.Height * num;
		PrintableCanvas.Width = paper.PrintableWidth * num;
		PrintableCanvas.Height = paper.PrintableHeight * num;
		Canvas.SetLeft(PrintableCanvas, paper.Left * num);
		Canvas.SetTop(PrintableCanvas, paper.Top * num);
		PrintableCanvas.Clip = new RectangleGeometry
		{
			Rect = new Rect(0.0, 0.0, PrintableCanvas.Width, PrintableCanvas.Height)
		};
		PrintableBorder.Width = PrintableCanvas.Width;
		PrintableBorder.Height = PrintableCanvas.Height;
		Canvas.SetLeft(PrintableBorder, paper.Left * num);
		Canvas.SetTop(PrintableBorder, paper.Top * num);
		PagePreview.Width = placement.Width * num;
		PagePreview.Height = placement.Height * num;
		Canvas.SetLeft(PagePreview, (placement.X - paper.Left) * num);
		Canvas.SetTop(PagePreview, (placement.Y - paper.Top) * num);
		try
		{
			await PdfiumGate.Instance.WaitAsync();
			RenderedBitmap renderedBitmap;
			try
			{
				if (_closed || generation != _generation || _snapshot.IsDisposed)
				{
					return;
				}
				renderedBitmap = await Task.Run(() => WindowsPdfPrinter.Preview(_snapshot, index, annotations, gray, placement.Rotation));
			}
			finally
			{
				PdfiumGate.Instance.Release();
			}
			if (!_closed && generation == _generation)
			{
				WriteableBitmap writeableBitmap = new WriteableBitmap(renderedBitmap.Width, renderedBitmap.Height);
				PixelWriter.Copy(writeableBitmap, renderedBitmap.Pixels);
				PagePreview.Source = writeableBitmap;
				PreviewCount++;
			}
		}
		catch (Exception ex)
		{
			if (!_closed && generation == _generation)
			{
				ErrorText.Text = UiText.L("打印预览失败：") + ex.Message;
				IsPrimaryButtonEnabled = false;
			}
		}
	}
}
