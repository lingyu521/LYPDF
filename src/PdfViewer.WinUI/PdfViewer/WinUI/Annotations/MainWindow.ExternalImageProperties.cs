using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private ExternalPdfAnnotation? _imagePropertyTarget;
	private bool _updatingImageFields;
	private bool _heightEditedLast;

	private static string ExternalMarkupType(ExternalPdfAnnotation item) =>
		item.IsImageMarkup ? UiText.L("图片") : ExternalAnnotationKind(item.Subtype);

	private static string MarkupType(AnnotSpec item) =>
		item.Measurement is { } measurement ? UiText.L(MeasurementGeometry.Name(measurement.Kind)) :
		item.Type == "polygon" && item.LineStyle == LineStyles.RevisionCloud ? ToolName("cloud") :
		AnnotationName(item);

	private void RefreshMarkupTypeAndImage(AnnotSpec? active, List<AnnotSpec> selected)
	{
		var external = active == null ? ExternalPointerMarkup : null;
		string kind = active != null ? MarkupType(active) : external != null ? ExternalMarkupType(external) : "";
		if (active != null && selected.Count > 1)
		{
			if (!string.IsNullOrEmpty(active.GroupId) && selected.All(item => item.GroupId == active.GroupId))
				kind = UiText.L("批注组");
			else if (selected.Any(item => MarkupType(item) != kind))
				kind = UiText.L("多种批注");
		}
		PropMarkupType.Text = kind;
		PropMarkupTypeRow.Visibility = kind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
		PropDefaultHeading.Visibility = kind.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

		var image = external is { IsImageMarkup: true } ? external : null;
		PropNativeImageGroup.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
		if (ReferenceEquals(_imagePropertyTarget, image)) return;
		_imagePropertyTarget = image;
		if (image == null) return;
		_heightEditedLast = false;
		_updatingImageFields = true;
		try
		{
			bool writable = image.CanTranslateAsWhole && !image.IsLocked;
			PropNativeImageX.IsReadOnly = PropNativeImageY.IsReadOnly = !writable;
			PropNativeImageW.IsReadOnly = PropNativeImageH.IsReadOnly = !writable;
			PropNativeImageRatio.IsEnabled = PropNativeImageApply.IsEnabled = writable;
			PropNativeImageX.Text = ImageMillimetres(image.Area.X);
			PropNativeImageY.Text = ImageMillimetres(image.Area.Y);
			PropNativeImageW.Text = ImageMillimetres(image.Area.Width);
			PropNativeImageH.Text = ImageMillimetres(image.Area.Height);
		}
		finally { _updatingImageFields = false; }
	}

	private string ImageMillimetres(double value) =>
		(value * PageMillimetresPerUnit).ToString("0.###", CultureInfo.CurrentCulture);

	private static bool ReadImageNumber(TextBox field, out double value) =>
		(double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
		 double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
		double.IsFinite(value);

	private void NativeImageSize_Changed(object sender, TextChangedEventArgs e)
	{
		if (_updatingImageFields || _imagePropertyTarget is not { } target || sender is not TextBox field ||
			field.FocusState == FocusState.Unfocused || !ReadImageNumber(field, out double value) || value <= 0) return;
		_heightEditedLast = field == PropNativeImageH;
		if (PropNativeImageRatio.IsChecked != true) return;
		_updatingImageFields = true;
		try
		{
			double ratio = target.Area.Width / target.Area.Height;
			var paired = _heightEditedLast ? PropNativeImageW : PropNativeImageH;
			paired.Text = (_heightEditedLast ? value * ratio : value / ratio).ToString("0.###", CultureInfo.CurrentCulture);
		}
		finally { _updatingImageFields = false; }
	}

	private void NativeImageField_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key != VirtualKey.Enter) return;
		e.Handled = true;
		RunWindowCommand(ApplyNativeImageBoundsAsync);
	}

	private void ApplyNativeImage_Click(object sender, RoutedEventArgs e) =>
		RunWindowCommand(ApplyNativeImageBoundsAsync);

	private async Task ApplyNativeImageBoundsAsync()
	{
		if (_doc is not { CanChangeExternalAnnotationLocks: true } document ||
			_imagePropertyTarget is not { CanTranslateAsWhole: true, IsLocked: false } target ||
			ExternalPointerMarkup != target || !AnnotationOrderAvailable) return;
		// Do not round an untouched coordinate when editing a different field.
		double Read(TextBox field, double old) => field.Text == ImageMillimetres(old) ? old :
			ReadImageNumber(field, out var number) ? number / PageMillimetresPerUnit : double.NaN;
		var box = target.Area;
		double x = Read(PropNativeImageX, box.X), y = Read(PropNativeImageY, box.Y);
		double w = Read(PropNativeImageW, box.Width), h = Read(PropNativeImageH, box.Height);
		if (PropNativeImageRatio.IsChecked == true && (w != box.Width || h != box.Height))
		{
			if (_heightEditedLast || w == box.Width) w = h * box.Width / box.Height;
			else h = w * box.Height / box.Width;
		}
		if (!(Math.Abs(x) <= 1E8 && Math.Abs(y) <= 1E8 && w is > 0 and <= 1E8 && h is > 0 and <= 1E8))
		{
			TxtStatus.Text = UiText.L("请输入有效的图片位置和尺寸。");
			return;
		}
		if (x == box.X && y == box.Y && w == box.Width && h == box.Height) return;
		var session = _s;
		if (await ApplyExternalAnnotationChangeAsync(document, [target], false, UiText.L("调整图片位置和尺寸"),
			copy => copy.SetExternalImageBounds(target, new(x, y, w, h)), restorePointerSelection: true) && session == _s)
			TxtStatus.Text = UiText.L("已更新图片位置和尺寸，可撤销。");
	}
}
