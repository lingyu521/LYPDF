using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Drawings;

namespace PdfViewer.WinUI;

internal static class DrawingNewPaperLayoutFlyout
{
	internal static Flyout Create(DrawingTemplateStore store, Func<DrawingTemplateStore.Scheme?> selectedScheme,
		Func<DrawingTemplatePaper?> currentPaper, Action<DrawingTemplateStore.SupplementResult, bool> finished,
		Func<Exception, string> describeError)
	{
		var schemeLabel = new TextBlock { TextWrapping = TextWrapping.Wrap };
		var width = new NumberBox { Header = UiText.L("宽度（mm）"), Tag = "drawingNewPaperWidth" };
		var height = new NumberBox { Header = UiText.L("高度（mm）"), Tag = "drawingNewPaperHeight" };
		var dimensions = new Grid { ColumnSpacing = 8 };
		dimensions.ColumnDefinitions.Add(new ColumnDefinition());
		dimensions.ColumnDefinitions.Add(new ColumnDefinition());
		dimensions.Children.Add(width);
		Grid.SetColumn(height, 1);
		dimensions.Children.Add(height);
		var useCurrent = new Button { Content = UiText.L("采用当前 PDF 尺寸"), Tag = "drawingNewPaperUseCurrent" };
		var name = new TextBox { Header = UiText.L("图幅名称（可选）"), MaxLength = 120, Tag = "drawingNewPaperName" };
		var source = new ComboBox
		{
			Header = UiText.L("复制坐标自"), Tag = "drawingNewPaperSource", HorizontalAlignment = HorizontalAlignment.Stretch
		};
		var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption };
		var apply = new Button
		{
			Content = UiText.L("新建图幅"), Tag = "drawingNewPaperApply",
			Style = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		var flyout = new Flyout
		{
			Content = new StackPanel { Width = 345, Spacing = 8, Children = { schemeLabel, dimensions, useCurrent, name, source, status, apply } }
		};
		DrawingTemplateStore.Scheme? scheme = null;
		DrawingTemplateStore.Layout[] sources = [];
		DrawingTemplatePaper? reference = null;
		double referenceWidth = 0, referenceHeight = 0;

		flyout.Opening += (_, _) =>
		{
			scheme = selectedScheme();
			schemeLabel.Text = scheme?.Name ?? "";
			reference = currentPaper();
			useCurrent.Visibility = reference == null ? Visibility.Collapsed : Visibility.Visible;
			width.Value = height.Value = double.NaN;
			name.Text = "";
			status.Text = "";
			sources = scheme?.Layouts.Where(layout => layout is { Paper: not null, Template: not null }).ToArray() ?? [];
			source.ItemsSource = new[] { UiText.L("不复制（独立定义）") }.Concat(sources.Select(layout =>
				layout.Name + (layout.Orientation == "any" ? "" :
					" · " + UiText.L(layout.Orientation == "landscape" ? "横向" : "纵向")))).ToArray();
			source.SelectedIndex = 0;
			apply.IsEnabled = scheme != null;
		};
		useCurrent.Click += (_, _) =>
		{
			if (reference == null)
				return;
			bool swapsAxes = reference.Rotation is 90 or 270;
			referenceWidth = swapsAxes ? reference.HeightMm : reference.WidthMm;
			referenceHeight = swapsAxes ? reference.WidthMm : reference.HeightMm;
			width.Value = referenceWidth;
			height.Value = referenceHeight;
			status.Text = "";
		};
		apply.Click += (_, _) =>
		{
			if (scheme == null)
				return;
			double widthMm = width.Value, heightMm = height.Value;
			if (!(widthMm > 0 && widthMm <= 10000 && heightMm > 0 && heightMm <= 10000))
			{
				status.Text = UiText.L("请输入大于 0 且不超过 10000 mm 的宽度和高度。");
				return;
			}
			string? sourceId = source.SelectedIndex > 0 ? sources[source.SelectedIndex - 1].Id : null;
			var target = reference != null && widthMm == referenceWidth && heightMm == referenceHeight ? reference :
				new DrawingTemplatePaper(DrawingFolderPaperCatalog.Recognize(widthMm, heightMm).Paper?.Id ?? "Custom",
					widthMm, heightMm, widthMm, heightMm, 0, 1);
			try
			{
				var result = store.AddPaperLayout(scheme, target, sourceId, name.Text);
				if (!result.Created)
				{
					status.Text = UiText.L("此尺寸和方向的图幅已存在。");
					return;
				}
				flyout.Hide();
				finished(result, sourceId != null);
			}
			catch (Exception error)
			{
				status.Text = describeError(error);
			}
		};
		return flyout;
	}
}
