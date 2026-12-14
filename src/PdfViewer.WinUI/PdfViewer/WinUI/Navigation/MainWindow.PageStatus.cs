using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private readonly ConditionalWeakTable<PdfDocument, Dictionary<int, int?>> _plotDpiByDocument = new();
	private (PdfDocument Document, int Page)? _statusPlotPage;
	private (PdfDocument Document, int Page)? _pendingPlotPage;
	private bool _readingPlotDpi;

	private void UpdatePageStatus(PdfDocument document)
	{
		(double width, double height) = document.GetMediaBox(_page);
		double unit = document.GetCachedUserUnit(_page);
		width *= unit;
		height *= unit;
		double widthMm = width / 72 * 25.4;
		double heightMm = height / 72 * 25.4;
		StSize.Text = UiText.LF($"页面 {width:0}×{height:0} pt ｜ {widthMm:0.0}×{heightMm:0.0} mm");
		StPaperType.Text = UiText.L(PageSizePresets.RecognizePoints(width, height));
		StRotation.Text = UiText.LF($"文档旋转：{document.GetPageRotation(_page) * 90}°｜视图旋转：{_rotation}°");
		UpdateVectorDpiStatus(document, _page);
		UpdateStatusAidLayout();
		RefreshPageStatusTooltip();
	}

	private void UpdateVectorDpiStatus(PdfDocument document, int page)
	{
		var key = (Document: document, Page: page);
		if (_statusPlotPage == key)
			return;
		_statusPlotPage = key;
		_pendingPlotPage = null;
		if (_plotDpiByDocument.GetOrCreateValue(document).TryGetValue(page, out int? dpi))
		{
			StVectorDpi.Text = VectorDpiText(dpi);
			return;
		}
		StVectorDpi.Text = UiText.Format("矢量 DPI {0}", "…");
		_pendingPlotPage = key;
		if (!_readingPlotDpi)
			_ = ReadPendingPlotDpiAsync();
	}

	private async Task ReadPendingPlotDpiAsync()
	{
		_readingPlotDpi = true;
		try
		{
			while (!_shutdownRequested && _pendingPlotPage is { } request)
			{
				_pendingPlotPage = null;
				Dictionary<int, int?> results = _plotDpiByDocument.GetOrCreateValue(request.Document);
				if (!results.TryGetValue(request.Page, out int? dpi))
				{
					try { dpi = await Task.Run(() => request.Document.GetSourceVectorDpi(request.Page)); }
					catch (Exception error) { Logger.Info("[STATUS] Vector DPI inspection failed: " + error.Message); }
					if (!request.Document.IsDisposed)
						results[request.Page] = dpi;
				}
				if (!_shutdownRequested && !request.Document.IsDisposed && request.Document == _doc &&
					request.Page == _page && _statusPlotPage == request)
				{
					StVectorDpi.Text = VectorDpiText(dpi);
					RefreshPageStatusTooltip();
				}
			}
		}
		finally
		{
			_readingPlotDpi = false;
		}
	}

	private static string VectorDpiText(int? dpi) =>
		UiText.LF($"矢量 DPI {dpi?.ToString(CultureInfo.InvariantCulture) ?? UiText.L("未知")}");

	private void ClearPageStatus()
	{
		_statusPlotPage = null;
		_pendingPlotPage = null;
		StSize.Text = "";
		StPaperType.Text = "";
		StVectorDpi.Text = "";
		StRotation.Text = "";
		UpdateStatusAidLayout();
		RefreshPageStatusTooltip();
	}

	private void RefreshPageStatusTooltip()
	{
		string? pageSize = _doc == null ? null : $"{StSize.Text} ({StPaperType.Text})";
		ToolTipService.SetToolTip(StPaperType, pageSize);
		ToolTipService.SetToolTip(StVectorDpi, pageSize == null ? null : UiText.L("根据页面的导出坐标网格推算矢量 DPI。"));
		ToolTipService.SetToolTip(StatusAidButtons, pageSize == null ? null : $"{pageSize}  |  {StVectorDpi.Text}  |  {StRotation.Text}");
	}
}
