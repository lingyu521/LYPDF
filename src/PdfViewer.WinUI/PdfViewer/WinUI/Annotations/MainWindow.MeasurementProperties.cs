using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private readonly record struct MeasurementPropertyTarget(TabSession Session, int Page, AnnotSpec Spec);

	private readonly record struct MeasurementProperties(string Name, string Category, string Unit, int Precision,
		string Font, double Size, PdfPoint LabelOffset, int Version)
	{
		public static MeasurementProperties From(AnnotSpec spec)
		{
			var measure = spec.Measurement!;
			return new(measure.Name, measure.Category, measure.Unit, measure.Precision,
				spec.FontFamily, spec.FontSize, measure.LabelOffset, measure.Version);
		}
	}

	private MeasurementPropertyTarget? _measurementPropertyTarget;

	private void RefreshMeasurementPropertyGroup(AnnotSpec? selected)
	{
		MeasurementPropertyTarget? target = selected?.Measurement != null ? new(_s, _page, selected) : null;
		bool changedSelection = target != _measurementPropertyTarget;
		if (changedSelection)
			CommitMeasurementPanelText(refresh: false);
		_measurementPropertyTarget = target;
		PropMeasurementGroup.Visibility = target.HasValue ? Visibility.Visible : Visibility.Collapsed;
		if (selected?.Measurement is not { } measure)
			return;
		bool editable = !selected.Locked && _doc is { HasSignatures: false };
		PropMeasurementName.IsReadOnly = PropMeasurementCategory.IsReadOnly = !editable;
		PropMeasurementUnit.IsEnabled = PropMeasurementPrecision.IsEnabled = PropMeasurementFont.IsEnabled =
			PropMeasurementTextSize.IsEnabled = PropMeasurementOffsetX.IsEnabled = PropMeasurementOffsetY.IsEnabled = editable;
		if (changedSelection || PropMeasurementName.FocusState == FocusState.Unfocused)
			PropMeasurementName.Text = measure.Name;
		if (changedSelection || PropMeasurementCategory.FocusState == FocusState.Unfocused)
			PropMeasurementCategory.Text = measure.Category;
		PropMeasurementValue.Text = MeasurementPropertySummary(selected);
		PropMeasurementUnit.Visibility = measure.Kind == MeasurementKind.Angle ? Visibility.Collapsed : Visibility.Visible;
		var choices = MeasurementUnitChoices(measure.Unit, measure.Kind);
		if (PropMeasurementUnit.ItemsSource is not AnnotationMeasurementUnitChoice[] previous || !previous.SequenceEqual(choices))
			PropMeasurementUnit.ItemsSource = choices;
		PropMeasurementUnit.SelectedItem = ((AnnotationMeasurementUnitChoice[])PropMeasurementUnit.ItemsSource)
			.FirstOrDefault(choice => choice.Unit == measure.Unit);
		PropMeasurementPrecision.Value = measure.Precision;
		PropMeasurementFont.ItemsSource ??= FormattedTextOutlineProvider.InstalledFonts();
		PropMeasurementFont.SelectedItem = FormattedTextOutlineProvider.InstalledName(selected.FontFamily);
		PropMeasurementTextSize.Value = selected.FontSize;
		PropMeasurementOffsetX.Value = measure.LabelOffset.X;
		PropMeasurementOffsetY.Value = measure.LabelOffset.Y;
	}

	private void PropMeasurementText_KeyDown(object sender, KeyRoutedEventArgs args)
	{
		if (args.Key == VirtualKey.Enter)
		{
			CommitMeasurementPanelText();
			args.Handled = true;
		}
	}

	private void PropMeasurementText_LosingFocus(UIElement sender, LosingFocusEventArgs args)
	{
		if (!_propUpdating)
			CommitMeasurementPanelText();
	}

	private void CommitMeasurementPanelText(bool refresh = true)
	{
		if (_measurementPropertyTarget is not { Spec: { Locked: false, Measurement: not null } } target)
			return;
		var before = MeasurementProperties.From(target.Spec);
		var after = before with { Name = PropMeasurementName.Text, Category = PropMeasurementCategory.Text };
		if (CommitMeasurementProperties(target, before, after, refresh) && !refresh && target.Session == _s)
			DispatcherQueue.TryEnqueue(() =>
			{
				if (!_shutdownRequested && target.Session == _s)
					RefreshAnnoPanelList();
			});
	}

	private void PropMeasurementChoice_Changed(object sender, SelectionChangedEventArgs args)
	{
		if (_propUpdating || _measurementPropertyTarget is not { Spec: { Locked: false } } target || target.Spec != _selSpec)
			return;
		var before = MeasurementProperties.From(target.Spec);
		var after = sender switch
		{
			ComboBox box when box == PropMeasurementUnit && target.Spec.Measurement!.Kind != MeasurementKind.Angle &&
				box.SelectedItem is AnnotationMeasurementUnitChoice choice => before with { Unit = choice.Unit },
			ComboBox box when box == PropMeasurementFont && box.SelectedItem is string font => before with { Font = font },
			_ => before
		};
		CommitMeasurementProperties(target, before, after);
	}

	private void PropMeasurementNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
	{
		if (_propUpdating || !double.IsFinite(args.NewValue) ||
			_measurementPropertyTarget is not { Spec: { Locked: false } } target || target.Spec != _selSpec)
			return;
		var before = MeasurementProperties.From(target.Spec);
		double value = args.NewValue;
		var after = sender.Name switch
		{
			nameof(PropMeasurementPrecision) => before with { Precision = (int)Math.Clamp(value, 0, 6) },
			nameof(PropMeasurementTextSize) => before with { Size = Math.Clamp(value, 4, 100) },
			nameof(PropMeasurementOffsetX) => before with { LabelOffset = new(value, before.LabelOffset.Y) },
			nameof(PropMeasurementOffsetY) => before with { LabelOffset = new(before.LabelOffset.X, value) },
			_ => before
		};
		CommitMeasurementProperties(target, before, after);
	}

	private static string MeasurementPropertySummary(AnnotSpec spec)
	{
		var measure = spec.Measurement!;
		string value = MeasurementGeometry.Valid(spec.Pts, measure.Kind) ? MeasurementGeometry.Label(spec.Pts, measure)
			: UiText.L("无效几何");
		return $"{UiText.L(MeasurementGeometry.Name(measure.Kind))} · {value} · {measure.Scale.Source}";
	}

	private static MeasurementProperties WithMeasurementPrecisionVersion(MeasurementProperties before, MeasurementProperties values) =>
		values with { Version = values.Unit != before.Unit || values.Precision != before.Precision
			? Math.Max(before.Version, MeasurementSpec.ConfiguredPrecisionVersion) : before.Version };

	private static void SetMeasurementProperties(AnnotSpec spec, MeasurementProperties values)
	{
		var measure = spec.Measurement!;
		measure.Name = values.Name;
		measure.Category = values.Category;
		measure.Unit = values.Unit;
		measure.Precision = values.Precision;
		measure.LabelOffset = values.LabelOffset;
		measure.Version = values.Version;
		spec.FontFamily = values.Font;
		spec.FontSize = values.Size;
	}

	private bool CommitMeasurementProperties(MeasurementPropertyTarget target, MeasurementProperties before,
		MeasurementProperties values, bool refresh = true)
	{
		var (session, page, spec) = target;
		var after = WithMeasurementPrecisionVersion(before, values);
		if (_shutdownRequested || before == after || spec.Locked || session.Doc is not { HasSignatures: false, IsDisposed: false } ||
			!session.AnnotsByPage.TryGetValue(page, out var marks) || !marks.Contains(spec))
			return false;
		SetMeasurementProperties(spec, after);
		session.Undo.Push(new LambdaCommand(UiText.L("修改测量属性"), _ => Restore(after), _ => Restore(before)));
		if (refresh)
			Refresh();
		return true;

		void Restore(MeasurementProperties state)
		{
			if (session.AnnotsByPage.TryGetValue(page, out var annotations) &&
				annotations.FirstOrDefault(item => item.Id == spec.Id) is { Measurement: not null } current)
			{
				SetMeasurementProperties(current, state);
				Refresh();
			}
		}

		void Refresh()
		{
			if (session == _s)
			{
				AfterAnnotChange();
				RefreshPropPanel();
			}
		}
	}

	private async void MeasurementEdit_Click(object sender, RoutedEventArgs e) => await EditMeasurementAsync(_selSpec);

	private async Task EditMeasurementAsync(AnnotSpec? spec)
	{
		if (SignedDocumentEditingBlocked())
			return;
		if (spec?.Measurement is not { } measurement || spec.Locked)
		{
			TxtStatus.Text = UiText.L("请先选择一个未锁定的测量对象。");
			return;
		}
		CommitMeasurementPanelText(refresh: false);
		var session = _s;
		var doc = _doc;
		int page = _page;
		var before = MeasurementProperties.From(spec);
		var unit = MeasurementUnits(before.Unit, measurement.Kind);
		unit.Visibility = measurement.Kind == MeasurementKind.Angle ? Visibility.Collapsed : Visibility.Visible;
		var precision = new NumberBox { Header = UiText.L("小数位"), Minimum = 0, Maximum = 6, Value = before.Precision, SmallChange = 1 };
		var size = new NumberBox { Header = UiText.L("文字大小（页点）"), Minimum = 4, Maximum = 100, Value = before.Size };
		var font = new ComboBox { Header = UiText.L("字体"), ItemsSource = FormattedTextOutlineProvider.InstalledFonts(),
			SelectedItem = FormattedTextOutlineProvider.InstalledName(before.Font) };
		var name = new TextBox { Header = UiText.L("名称"), Text = before.Name };
		var category = new TextBox { Header = UiText.L("分类"), Text = before.Category };
		var dx = new NumberBox { Header = UiText.L("标签水平偏移（页点）"), Value = before.LabelOffset.X };
		var dy = new NumberBox { Header = UiText.L("标签垂直偏移（页点）"), Value = before.LabelOffset.Y };
		var summary = new TextBlock { Text = MeasurementPropertySummary(spec), TextWrapping = TextWrapping.Wrap };
		var form = new StackPanel { Spacing = 8, MinWidth = 360 };
		foreach (var control in new UIElement[] { summary, name, category, unit, precision, font, size, dx, dy })
			form.Children.Add(control);
		unit.SelectionChanged += (_, _) => Preview();
		font.SelectionChanged += (_, _) => Preview();
		foreach (var number in new[] { precision, size, dx, dy })
			number.ValueChanged += (_, _) => Preview();
		name.TextChanged += (_, _) => Preview();
		category.TextChanged += (_, _) => Preview();
		var dialog = new ContentDialog
		{
			Tag = "measurementProperties",
			Content = new ScrollViewer { Content = form, MaxHeight = 540 },
			PrimaryButtonText = UiText.L("确定"), CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		MovableDialog.Enable(dialog, UiText.L("测量属性（实时预览）"));
		var result = await DialogHost.ShowAsync(dialog, RootGrid);
		var after = ReadFields() ?? before;
		SetMeasurementProperties(spec, before);
		if (Current() && (result != ContentDialogResult.Primary ||
			!CommitMeasurementProperties(new(session, page, spec), before, after)))
			RebuildAnnotLayer();

		bool Current() => !_shutdownRequested && session == _s && doc == _doc && page == _page;

		void Preview()
		{
			if (!Current() || ReadFields() is not { } values)
				return;
			SetMeasurementProperties(spec, WithMeasurementPrecisionVersion(before, values));
			summary.Text = MeasurementPropertySummary(spec);
			RebuildAnnotLayer(includeDraft: false, refreshPanels: false);
		}

		MeasurementProperties? ReadFields()
		{
			if (!double.IsFinite(precision.Value) || !double.IsFinite(size.Value) ||
				!double.IsFinite(dx.Value) || !double.IsFinite(dy.Value))
				return null;
			return before with
			{
				Name = name.Text, Category = category.Text,
				Unit = measurement.Kind != MeasurementKind.Angle && unit.SelectedItem is AnnotationMeasurementUnitChoice choice
					? choice.Unit : before.Unit,
				Precision = (int)Math.Clamp(precision.Value, 0, 6),
				Font = font.SelectedItem?.ToString() ?? before.Font, Size = Math.Clamp(size.Value, 4, 100),
				LabelOffset = new(dx.Value, dy.Value)
			};
		}
	}
}
