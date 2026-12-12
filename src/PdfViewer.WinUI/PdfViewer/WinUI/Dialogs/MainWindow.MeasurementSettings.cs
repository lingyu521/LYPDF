using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record MeasurementSettings(bool PerPage, double GlobalRatio, string LengthUnit, int LengthPrecision,
		int LengthRoundingMm, string AreaUnit, int AreaPrecision);

	private async void MeasurementSettings_Click(object sender, RoutedEventArgs e) =>
		await ShowMeasurementSettingsAsync();

	private async Task OpenMeasurementScaleSettingAsync()
	{
		if (_doc == null)
		{
			TxtStatus.Text = UiText.L("请先打开 PDF。");
			return;
		}
		if (_viewerPreferences.MeasurementScalePerPage)
			await ShowMeasurementScaleAsync();
		else
			await ShowMeasurementSettingsAsync();
	}

	private async Task ShowMeasurementSettingsAsync(string? preferencesPath = null)
	{
		var current = CaptureMeasurementSettings();
		TabSession sourceSession = _s;
		PdfDocument? sourceDocument = _doc;
		var perPage = new CheckBox { Content = UiText.L("按页设置测量比例"), IsChecked = current.PerPage };
		AutomationProperties.SetAutomationId(perPage, "MeasurementScalePerPage");
		var ratio = new NumberBox
		{
			Header = UiText.L("全局统一比例（1 : n）"),
			Value = current.GlobalRatio,
			ValidationMode = NumberBoxValidationMode.Disabled,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		AutomationProperties.SetAutomationId(ratio, "MeasurementGlobalRatio");
		var hint = new TextBlock { FontSize = UiTypography.Caption, TextWrapping = TextWrapping.Wrap };
		perPage.Checked += (_, _) => UpdateScope();
		perPage.Unchecked += (_, _) => UpdateScope();
		UpdateScope();

		var length = MeasurementUnits(current.LengthUnit);
		length.Header = UiText.L("长度单位");
		length.HorizontalAlignment = HorizontalAlignment.Stretch;
		AutomationProperties.SetAutomationId(length, "MeasurementLengthUnit");
		var area = MeasurementUnits(current.AreaUnit, MeasurementKind.Area);
		area.Header = UiText.L("面积单位");
		area.HorizontalAlignment = HorizontalAlignment.Stretch;
		AutomationProperties.SetAutomationId(area, "MeasurementAreaUnit");

		var lengthPrecision = PrecisionPicker("长度精度", "MeasurementLengthPrecision", current.LengthPrecision);
		var areaPrecision = PrecisionPicker("面积精度", "MeasurementAreaPrecision", current.AreaPrecision);
		var units = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
		units.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		units.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		units.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		units.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		Grid.SetColumn(lengthPrecision, 1);
		Grid.SetColumn(areaPrecision, 1);
		Grid.SetRow(area, 1);
		Grid.SetRow(areaPrecision, 1);
		units.Children.Add(length);
		units.Children.Add(lengthPrecision);
		units.Children.Add(area);
		units.Children.Add(areaPrecision);

		int[] roundingSteps = [1, 5, 10];
		var lengthRounding = new ComboBox
		{
			Header = UiText.L("长度取整"),
			ItemsSource = roundingSteps.Select(step => $"{step} mm").ToArray(),
			SelectedIndex = Array.IndexOf(roundingSteps, current.LengthRoundingMm),
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		AutomationProperties.SetAutomationId(lengthRounding, "MeasurementLengthRoundingMm");
		var roundingHint = new TextBlock
		{
			Text = UiText.L("先按毫米取整，再按所选单位和小数位显示。"),
			FontSize = UiTypography.Caption,
			TextWrapping = TextWrapping.Wrap
		};
		var applyExisting = new CheckBox
		{
			Content = UiText.L("应用到当前 PDF 未锁定的长度测量批注"),
			Visibility = sourceDocument is { HasSignatures: false } && sourceSession.AnnotsByPage.Values
				.Any(page => page.Any(mark => !mark.Locked && mark.Measurement is { } measure && MeasurementGeometry.IsLength(measure.Kind)))
				? Visibility.Visible : Visibility.Collapsed
		};
		AutomationProperties.SetAutomationId(applyExisting, "ApplyLengthRoundingToDocument");

		var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
		var fields = new StackPanel { Spacing = 12, MinWidth = 320 };
		fields.Children.Add(perPage);
		fields.Children.Add(ratio);
		fields.Children.Add(hint);
		fields.Children.Add(units);
		fields.Children.Add(lengthRounding);
		fields.Children.Add(roundingHint);
		fields.Children.Add(applyExisting);
		fields.Children.Add(error);
		var dialog = new ContentDialog
		{
			Tag = "measurementSettings",
			Content = new ScrollViewer { Content = fields, MaxHeight = 500, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
			PrimaryButtonText = UiText.L("确定"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		MovableDialog.Enable(dialog, UiText.L("测量设置"));
		dialog.PrimaryButtonClick += (_, args) =>
		{
			bool usePageScale = perPage.IsChecked == true;
			double configuredRatio = current.GlobalRatio;
			if (!usePageScale &&
				(!double.TryParse(ratio.Text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out configuredRatio) ||
					!ValidMeasurementRatio(configuredRatio)))
			{
				Reject(UiText.L("请输入有效的全局测量比例。"));
				return;
			}
			var next = new MeasurementSettings(usePageScale, configuredRatio,
				((AnnotationMeasurementUnitChoice)length.SelectedItem).Unit, lengthPrecision.SelectedIndex,
				roundingSteps[lengthRounding.SelectedIndex], ((AnnotationMeasurementUnitChoice)area.SelectedItem).Unit, areaPrecision.SelectedIndex);
			if (!TrySaveMeasurementSettings(next, preferencesPath, out string failure))
				Reject(failure);

			void Reject(string message)
			{
				args.Cancel = true;
				error.Text = message;
				error.Visibility = Visibility.Visible;
			}
		};
		if (await DialogHost.ShowAsync(dialog, RootGrid) == ContentDialogResult.Primary)
		{
			if (applyExisting.IsChecked == true && sourceSession == _s && sourceDocument == _doc &&
				sourceDocument is { HasSignatures: false, IsDisposed: false } && !_shutdownRequested)
				ApplyLengthRoundingToDocument(sourceSession, _viewerPreferences.MeasurementLengthRoundingMm);
			RefreshMeasurementSettings();
		}

		void UpdateScope()
		{
			bool usePageScale = perPage.IsChecked == true;
			ratio.IsEnabled = !usePageScale;
			hint.Text = UiText.L(usePageScale
				? "请在各页右下角点击「设置当前页比例」，为该页指定比例。"
				: "所有 PDF 页面的新测量都使用这个比例。");
		}

		static ComboBox PrecisionPicker(string header, string id, int precision)
		{
			var picker = new ComboBox
			{
				Header = UiText.L(header),
				ItemsSource = new[] { "0", "0.0", "0.00", "0.000" },
				SelectedIndex = precision,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			AutomationProperties.SetAutomationId(picker, id);
			return picker;
		}
	}

	private MeasurementSettings CaptureMeasurementSettings() => new(_viewerPreferences.MeasurementScalePerPage,
		_viewerPreferences.MeasurementGlobalRatio, DefaultMeasurementLengthUnit, _viewerPreferences.MeasurementLengthPrecision,
		MeasurementSpec.NormalizeLengthRoundingMm(_viewerPreferences.MeasurementLengthRoundingMm),
		DefaultMeasurementAreaUnit, _viewerPreferences.MeasurementAreaPrecision);

	private static bool ValidMeasurementRatio(double ratio) => double.IsFinite(ratio) && ratio >= 1E-6;

	private bool TrySaveMeasurementSettings(MeasurementSettings settings, string? path, out string error)
	{
		error = "";
		var before = CaptureMeasurementSettings();
		if (settings == before)
			return true;
		Apply(settings);
		try
		{
			_viewerPreferences.Save(path);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			Apply(before);
			error = UiText.LF($"保存测量设置失败：{exception.Message}");
			Logger.Warn($"[Measurement settings] {exception.Message}");
			return false;
		}

		void Apply(MeasurementSettings options)
		{
			_viewerPreferences.MeasurementScalePerPage = options.PerPage;
			_viewerPreferences.MeasurementGlobalRatio = options.GlobalRatio;
			_viewerPreferences.MeasurementLengthUnit = options.LengthUnit;
			_viewerPreferences.MeasurementLengthPrecision = options.LengthPrecision;
			_viewerPreferences.MeasurementLengthRoundingMm = options.LengthRoundingMm;
			_viewerPreferences.MeasurementAreaUnit = options.AreaUnit;
			_viewerPreferences.MeasurementAreaPrecision = options.AreaPrecision;
		}
	}

	private void ApplyLengthRoundingToDocument(TabSession session, int step)
	{
		var previous = session.AnnotsByPage.SelectMany(page => page.Value.Select(mark => (Page: page.Key, Mark: mark)))
			.Where(item => !item.Mark.Locked && item.Mark.Measurement is { } measure && MeasurementGeometry.IsLength(measure.Kind) &&
				measure.LengthRoundingMm != step && MeasurementGeometry.Valid(item.Mark.Pts, measure.Kind))
			.ToDictionary(item => (item.Page, item.Mark.Id), item => item.Mark.Measurement!.LengthRoundingMm);
		if (previous.Count == 0)
			return;

		Apply(restore: false);
		session.Undo.Push(new LambdaCommand(UiText.L("修改长度测量批注取整"), _ => Apply(restore: false), _ => Apply(restore: true)));

		void Apply(bool restore)
		{
			foreach (var (page, annotations) in session.AnnotsByPage)
			{
				foreach (var mark in annotations)
				{
					if (mark.Measurement is { } measure && previous.TryGetValue((page, mark.Id), out int? priorStep))
					{
						measure.LengthRoundingMm = restore ? priorStep : step;
						PrepareMeasurementLabel(mark);
					}
				}
			}
			if (session == _s)
			{
				AfterAnnotChange();
				RefreshPropPanel();
			}
		}
	}

	private void RefreshMeasurementSettings()
	{
		if (_measurementDrawing is { } kind)
		{
			if (kind != MeasurementKind.Angle)
			{
				if (CurrentMeasurementScale is { } scale)
					_measurementDrawingScale = scale;
				else
				{
					CancelMultiPointAnnotation();
					TxtStatus.Text = UiText.L("请在各页右下角点击「设置当前页比例」，为该页指定比例。");
				}
			}
			RebuildAnnotLayer(refreshPanels: false);
		}
		SyncMeasurementToolbar();
	}
}
