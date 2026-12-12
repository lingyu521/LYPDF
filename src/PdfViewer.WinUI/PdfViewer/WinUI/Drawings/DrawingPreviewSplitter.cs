using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;
using Windows.System;

namespace PdfViewer.WinUI;

internal sealed class DrawingPreviewSplitter : Grid
{
	private static readonly InputCursor HorizontalResize = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
	private readonly Grid _area;
	private readonly ColumnDefinition _table;
	private readonly ColumnDefinition _preview;
	private double? _preferredWidth;

	internal DrawingPreviewSplitter(Grid area, ColumnDefinition table, ColumnDefinition preview, bool assembly = false)
	{
		_area = area;
		_table = table;
		_preview = preview;
		Width = 12;
		Tag = assembly ? "assemblyPreviewSplitter" : "renamePreviewSplitter";
		ProtectedCursor = HorizontalResize;
		string description = UiText.L(assembly ? "拖动调整页面预览宽度" : "拖动调整图纸预览宽度");
		var grip = new Thumb { IsTabStop = true };
		AutomationProperties.SetName(grip, description);
		ToolTipService.SetToolTip(grip, description);
		grip.Template = (ControlTemplate)XamlReader.Load("""
			<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb">
				<Grid Background="#00FFFFFF">
					<Border Width="1" HorizontalAlignment="Center" Background="{ThemeResource DividerColor}" />
				</Grid>
			</ControlTemplate>
			""");
		Children.Add(grip);
		grip.DragDelta += (_, e) => ResizeBy(e.HorizontalChange);
		grip.KeyDown += (_, e) =>
		{
			if (e.Key is VirtualKey.Left or VirtualKey.Right)
			{
				ResizeBy(e.Key == VirtualKey.Left ? -16 : 16);
				e.Handled = true;
			}
		};
		_area.SizeChanged += (_, _) => ApplyWidth();
	}

	private double MaximumWidth => Math.Max(_preview.MinWidth, _area.ActualWidth - _table.MinWidth - Width);

	internal void ResizeBy(double horizontalChange)
	{
		if (!double.IsFinite(horizontalChange) || horizontalChange == 0 || _area.ActualWidth <= 0)
			return;
		double currentWidth = _preview.Width.GridUnitType == GridUnitType.Pixel
			? _preview.Width.Value : _preview.ActualWidth;
		_preferredWidth = Math.Clamp(currentWidth - horizontalChange, _preview.MinWidth, MaximumWidth);
		ApplyWidth();
	}

	private void ApplyWidth()
	{
		if (_preferredWidth is not { } requested || _area.ActualWidth <= 0)
			return;
		double width = Math.Clamp(requested, _preview.MinWidth, MaximumWidth);
		_preview.MaxWidth = double.PositiveInfinity;
		if (_preview.Width.GridUnitType != GridUnitType.Pixel || Math.Abs(_preview.Width.Value - width) > 0.001)
			_preview.Width = new GridLength(width);
	}
}
