using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Drawings;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Flyout CreateDrawingFieldFlyout(DrawingFieldEditor field, string anchor, DrawingTemplatePaper? paper,
		DrawingTemplateStore.Layout[] regionSources, Action<PdfRect?, string> apply)
	{
		double?[] coordinateValues = new double?[4];
		string[] coordinateText = new string[4];
		PdfRect? seededRegion = null;
		bool copiedRegion = false;
		string[] labels = ["X", "Y", UiText.L("宽度"), UiText.L("高度")];
		string[] tags = ["X", "Y", "Width", "Height"];
		var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
		for (int index = 0; index < 2; index++)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		}
		var inputs = new TextBox[4];
		for (int index = 0; index < inputs.Length; index++)
		{
			var input = new TextBox
			{
				Header = labels[index],
				MaxLength = 32,
				Tag = "drawingFieldCoordinate" + tags[index]
			};
			inputs[index] = input;
			Grid.SetColumn(input, index % 2);
			Grid.SetRow(input, index / 2);
			grid.Children.Add(input);
		}
		var pattern = new TextBox
		{
			PlaceholderText = UiText.L("留空表示不校验"),
			MaxLength = 256,
			Tag = "drawingPattern:" + field.Key
		};
		AutomationProperties.SetName(pattern, UiText.L("自定义正则表达式"));
		var presets = new ComboBox
		{
			ItemsSource = new[] { UiText.L("不校验"), UiText.L("图号示例：A-001"), UiText.L("版本示例：P01"), UiText.L("自定义正则表达式") },
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		string[] presetPatterns = ["", @"^[A-Za-z]+-\d{3}$", @"^[A-Za-z]\d{2}$"];
		AutomationProperties.SetName(presets, UiText.L("字段校验（可选）"));
		presets.SelectionChanged += (_, _) =>
		{
			int index = presets.SelectedIndex;
			if (index >= 0 && index < presetPatterns.Length && pattern.Text != presetPatterns[index])
				pattern.Text = presetPatterns[index];
		};
		pattern.TextChanged += (_, _) => SelectPatternPreset();

		var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Tag = "drawingFieldEditError" };
		AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
		var confirm = new Button { Content = UiText.L("确定"), Tag = "drawingFieldEditApply" };
		var cancel = new Button { Content = UiText.L("取消"), Tag = "drawingFieldEditCancel" };
		var actions = new StackPanel
		{
			Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
			Children = { cancel, confirm }
		};
		var coordinates = new StackPanel
		{
			Spacing = 8,
			Children =
			{
				new TextBlock { Text = UiText.L("读取区域坐标（mm）"), FontSize = UiTypography.Compact },
				new TextBlock
				{
					Text = UiText.LF($"基准为页面{DrawingAnchorLabel(anchor)}，X 向右，Y 向下。"),
					TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption
				},
				grid
			}
		};
		var panel = new StackPanel
		{
			Width = 320, Spacing = 8, Tag = "drawingFieldEditFlyout",
			Children =
			{
				coordinates,
				new TextBlock { Text = UiText.L("字段校验（可选）"), FontSize = UiTypography.Compact },
				presets, pattern, error, actions
			}
		};
		var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Left };
		if (regionSources.Length > 0 && paper != null)
			coordinates.Children.Add(CreateDrawingFieldRegionCopy(flyout, field, regionSources, FillFromSource));
		flyout.Opening += (_, _) =>
		{
			copiedRegion = false;
			FillCoordinates(field.RegionFromCornerMm);
			pattern.Text = field.Pattern;
			SelectPatternPreset();
			panel.RequestedTheme = DialogTheme.ResolveTheme(RootGrid);
			panel.Background = ContractBrush("PanelBg");
			error.Foreground = ContractBrush("DangerFg");
			error.Visibility = Visibility.Collapsed;
		};
		flyout.Opened += (_, _) =>
		{
			inputs[0].Focus(FocusState.Keyboard);
			inputs[0].SelectAll();
		};
		cancel.Click += (_, _) => flyout.Hide();
		confirm.Click += (_, _) =>
		{
			string[] values = inputs.Select(input => input.Text.Trim()).ToArray();
			var edited = seededRegion;
			bool coordinatesChanged = !values.SequenceEqual(coordinateText);
			if (coordinatesChanged)
			{
				if (values.All(string.IsNullOrEmpty))
					edited = null;
				else
				{
					var numbers = new double[4];
					for (int index = 0; index < values.Length; index++)
					{
						if (values[index] == coordinateText[index] && coordinateValues[index] is double initial)
							numbers[index] = initial;
						else if (!TryReadCoordinate(values[index], out numbers[index]))
						{
							Fail(UiText.L("请填写四项有效的毫米坐标。"), inputs[index]);
							return;
						}
					}
					var rect = new PdfRect(numbers[0], numbers[1], numbers[2], numbers[3]);
					if (rect.Width <= 0 || rect.Height <= 0)
					{
						Fail(UiText.L("读取区域的宽和高必须大于零。"), inputs[rect.Width <= 0 ? 2 : 3]);
						return;
					}
					edited = FromDrawingAnchorMillimeters(rect, anchor, paper);
				}
			}
			if ((coordinatesChanged || copiedRegion) && edited is { } stored && !CoordinatesFit(stored))
			{
				Fail(UiText.L("读取区域超出图幅或允许的尺寸。请检查坐标与宽高。"), inputs[0]);
				return;
			}
			try
			{
				if (pattern.Text.Length != 0)
					_ = new Regex(pattern.Text, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
			}
			catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
			{
				Fail(UiText.L("字段校验规则无效，请修正或清空。"), pattern);
				return;
			}
			flyout.Hide();
			apply(edited, pattern.Text);
		};
		return flyout;

		bool CoordinatesFit(PdfRect stored) => DrawingTemplateRules.IsValidFieldRegion(stored) &&
			InsideDrawingPaper(ToAnchorMillimeters(stored, anchor, paper), anchor, paper);

		void FillCoordinates(PdfRect? stored)
		{
			seededRegion = stored;
			var physical = stored is { } rect ? ToAnchorMillimeters(rect, anchor, paper) : (PdfRect?)null;
			coordinateValues = [physical?.X, physical?.Y, physical?.Width, physical?.Height];
			for (int index = 0; index < inputs.Length; index++)
				inputs[index].Text = coordinateText[index] = coordinateValues[index]?.ToString("0.######", CultureInfo.CurrentCulture) ?? "";
		}

		void FillFromSource(DrawingSharedRegion source)
		{
			copiedRegion = true;
			var stored = FromDrawingAnchorMillimeters(source.Millimeters, source.Anchor, paper);
			FillCoordinates(stored);
			error.Visibility = Visibility.Collapsed;
			if (!CoordinatesFit(stored))
				Fail(UiText.L("复制的区域超出当前图幅或允许的尺寸，请调整坐标。"), inputs[0]);
			else
			{
				inputs[0].Focus(FocusState.Keyboard);
				inputs[0].SelectAll();
			}
		}

		void SelectPatternPreset()
		{
			int index = Array.IndexOf(presetPatterns, pattern.Text);
			presets.SelectedIndex = index >= 0 ? index : presetPatterns.Length;
		}

		void Fail(string message, TextBox input)
		{
			error.Text = message;
			error.Visibility = Visibility.Visible;
			input.Focus(FocusState.Keyboard);
			input.SelectAll();
		}
	}

	private static StackPanel CreateDrawingFieldRegionCopy(Flyout flyout, DrawingFieldEditor target, DrawingTemplateStore.Layout[] layouts,
		Action<DrawingSharedRegion> copyRegion)
	{
		var sourceLayout = new ComboBox
		{
			Header = UiText.L("来源图幅"), PlaceholderText = UiText.L("选择其他图幅"),
			HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "drawingFieldCopyLayout",
			ItemsSource = layouts.Select(layout => layout.Orientation == "any" ? layout.Name :
				layout.Name + " · " + UiText.L(layout.Orientation == "landscape" ? "横向" : "纵向")).ToArray()
		};
		var sourceField = new ComboBox
		{
			Header = UiText.L("来源字段"), PlaceholderText = UiText.L("选择字段"),
			HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false, Tag = "drawingFieldCopySource"
		};
		var copy = new Button
		{
			Content = UiText.L("复制坐标"), VerticalAlignment = VerticalAlignment.Bottom,
			IsEnabled = false, Tag = "drawingFieldCopyApply"
		};
		DrawingInfoTemplate? source = null;
		DrawingInfoField[] fields = [];
		sourceLayout.SelectionChanged += (_, _) =>
		{
			source = sourceLayout.SelectedIndex >= 0 ? layouts[sourceLayout.SelectedIndex].Template : null;
			fields = source?.Fields.Where(field => source.SharedLayout!.Regions.ContainsKey(field.Key)).ToArray() ?? [];
			sourceField.ItemsSource = fields.Select(field => field.Name).ToArray();
			sourceField.IsEnabled = fields.Length > 0;
			int matching = Array.FindIndex(fields, field => field.Key == target.Key);
			if (matching < 0)
			{
				var sameName = fields.Select((field, index) => (field, index)).Where(item =>
					item.field.Name.Equals(target.Name.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
				if (sameName.Length == 1)
					matching = sameName[0].index;
			}
			sourceField.SelectedIndex = matching;
			copy.IsEnabled = matching >= 0;
		};
		sourceField.SelectionChanged += (_, _) => copy.IsEnabled = sourceField.SelectedIndex >= 0;
		copy.Click += (_, _) =>
		{
			if (source?.SharedLayout is { } layout && sourceField.SelectedIndex >= 0)
				copyRegion(layout.Regions[fields[sourceField.SelectedIndex].Key]);
		};
		flyout.Opening += (_, _) =>
		{
			sourceLayout.SelectedIndex = -1;
			if (layouts.Length == 1)
				sourceLayout.SelectedIndex = 0;
		};
		var row = new Grid { ColumnSpacing = 8 };
		row.ColumnDefinitions.Add(new ColumnDefinition());
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		row.Children.Add(sourceField);
		Grid.SetColumn(copy, 1);
		row.Children.Add(copy);
		return new StackPanel { Spacing = 6, Children = { sourceLayout, row } };
	}

	private static bool TryReadCoordinate(string text, out double value)
	{
		text = text.Replace('−', '-').Replace('－', '-');
		return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
			double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);
	}

	private static string DrawingAnchorLabel(string anchor) => anchor switch
	{
		"topLeft" => UiText.L("左上"), "topRight" => UiText.L("右上"), "bottomLeft" => UiText.L("左下"), _ => UiText.L("右下")
	};

	private static PdfRect ToAnchorMillimeters(PdfRect stored, string anchor, DrawingTemplatePaper? paper)
	{
		double width = paper?.VisibleWidthMm ?? 0, height = paper?.VisibleHeightMm ?? 0, unit = paper?.UserUnit ?? 1;
		var origin = DrawingSharedRegion.AnchorPoint(anchor, width, height);
		return new PdfRect(stored.X * unit + (width - origin.X), stored.Y * unit + (height - origin.Y),
			stored.Width * unit, stored.Height * unit);
	}

	private static PdfRect FromDrawingAnchorMillimeters(PdfRect physical, string anchor, DrawingTemplatePaper? paper)
	{
		double width = paper?.VisibleWidthMm ?? 0, height = paper?.VisibleHeightMm ?? 0, unit = paper?.UserUnit ?? 1;
		var origin = DrawingSharedRegion.AnchorPoint(anchor, width, height);
		return new PdfRect((physical.X + (origin.X - width)) / unit, (physical.Y + (origin.Y - height)) / unit,
			physical.Width / unit, physical.Height / unit);
	}

	private static bool InsideDrawingPaper(PdfRect physical, string anchor, DrawingTemplatePaper? paper)
	{
		if (paper == null)
			return physical.X + physical.Width <= 0.2 && physical.Y + physical.Height <= 0.2;
		var origin = DrawingSharedRegion.AnchorPoint(anchor, paper.VisibleWidthMm, paper.VisibleHeightMm);
		var absolute = new PdfRect(physical.X + origin.X, physical.Y + origin.Y, physical.Width, physical.Height);
		return DrawingTemplateRules.Inside(absolute, new PdfRect(0, 0, paper.VisibleWidthMm, paper.VisibleHeightMm));
	}
}
