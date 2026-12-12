using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.App;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyMeasurementScaleScopesAsync(string directory, string settings)
	{
		string path = Path.Combine(directory, "measurement-scopes.pdf");
		string other = Path.Combine(directory, "measurement-other-document.pdf");
		PdfBlankDocument.WriteNew(path, 600, 720, 2);
		PdfBlankDocument.WriteNew(other, 600, 720, 1);
		RegionCheck(await OpenPdfAsync(path), "open the document for scale scope testing");
		SetContinuousReading(false);
		var pageSession = _s;
		await SetScopeAsync(perPage: true);
		await SetPageRatioAsync(37);
		RegionCheck(MeasureLength() == "5.16 in", "page one converts its nearest millimetre to inches at the chosen decimal precision");
		GoToFitPage(1);
		RegionCheck(_page == 1 && CurrentMeasurementScale == null && BtnMeasureScale.IsChecked == false,
			$"page two still needs its own ratio (page={_page}, scale={CurrentMeasurementScale?.Source}, button={BtnMeasureScale.IsChecked})");
		await SetPageRatioAsync(75);
		RegionCheck(MeasureLength() == "10.43 in", "page two uses the independently configured ratio");

		StatusScale_Click(BtnMeasureScale, new RoutedEventArgs());
		await RegionWaitAsync(() => FindMeasurementDialog("measurementScale")?.Content is StackPanel,
			"click the active bottom-right scale button to edit");
		RegionCheck(Math.Abs(PageRatioBox().Value - 75) < 1E-9, "editing opens the current page scale instead of clearing it");
		await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementScale"), "CloseButton");
		await RegionWaitAsync(() => FindMeasurementDialog("measurementScale") == null, "close the page scale dialog");

		await SetScopeAsync(perPage: false);
		RegionCheck(!MenuMeasureScale.IsEnabled && StatusClearPageScale.Visibility == Visibility.Collapsed,
			"in global mode the status button shows global settings");
		RegionCheck(MeasureLength() == "6.93 in", "global scale takes precedence on page two");
		GoToFitPage(0);
		RegionCheck(MeasureLength() == "6.93 in", "global scale is shared by page one as well");
		string area = Measure(MeasurementKind.Area, [new(200, 170), new(272, 170), new(272, 242), new(200, 242)]);
		RegionCheck(area == "S=1.613m²", "metric area uses its independent three-decimal setting");

		RegionCheck(await OpenPdfAsync(other), "open a second document for global scale testing");
		RegionCheck(MeasureLength() == "6.93 in", "another document uses the same global scale");
		Task<bool> calibrate = ShowMeasurementScaleAsync(new PdfPoint(100, 100), new PdfPoint(260, 100), settings);
		await RegionWaitAsync(() => FindMeasurementDialog("measurementScale")?.Content is StackPanel, "open global two-point calibration");
		PageRatioBox().Value = 100;
		await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementScale"), "PrimaryButton");
		RegionCheck(await calibrate && CurrentPageMeasurementScale == null && MeasureLength() == "6.26 in",
			"global calibration updates the uniform scale without writing page metadata");
		double calibratedRatio = ViewerPreferences.Load(settings).MeasurementGlobalRatio;

		await ActivateSessionAsync(pageSession);
		await SetScopeAsync(perPage: true);
		RegionCheck(Math.Abs(ViewerPreferences.Load(settings).MeasurementGlobalRatio - calibratedRatio) < 1E-9,
			"returning to per-page mode retains the saved global scale");
		RegionCheck(Math.Abs(CurrentMeasurementScale!.RatioDenominator() - 37) < 1E-9, "page one's earlier ratio becomes active again");
		GoToFitPage(1);
		RegionCheck(Math.Abs(CurrentMeasurementScale!.RatioDenominator() - 75) < 1E-9, "page two's earlier ratio becomes active again");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the scoped measurements for saving");
		RegionCheck(await SaveCurrentPdfAsync(), "save the two page scales and their measured labels");
		await CloseSessionAsync(_s, activateAfter: true);
		RegionCheck(await OpenPdfAsync(path), "reopen the scoped measurement PDF");
		var firstPage = _s.AnnotsByPage[0];
		var secondPage = _s.AnnotsByPage[1];
		RegionCheck(Math.Abs(firstPage.Single(mark => mark.PageMeasurementScale != null).PageMeasurementScale!.RatioDenominator() - 37) < 1E-9 &&
			Math.Abs(secondPage.Single(mark => mark.PageMeasurementScale != null).PageMeasurementScale!.RatioDenominator() - 75) < 1E-9 &&
			firstPage.Where(mark => mark.Measurement != null).Select(mark => MeasurementGeometry.Label(mark.Pts, mark.Measurement!))
				.SequenceEqual(new[] { "5.16 in", "6.93 in", "S=1.613m²" }),
			"reopening retains each page scale and each measurement's own result");

		string MeasureLength() => Measure(MeasurementKind.Length, [new(100, 100), new(110, 100)]);

		string Measure(MeasurementKind kind, PdfPoint[] points)
		{
			MeasurementStart_Click(new MenuFlyoutItem { Tag = kind.ToString() }, new RoutedEventArgs());
			RegionCheck(_measurementDrawing == kind, "start a real measurement command using the active scope");
			_polyPts.AddRange(points);
			RegionCheck(FinishMeasurementDraft(), "finish the measurement");
			var annotation = AnnotsHere.Last(mark => mark.Measurement != null);
			return MeasurementGeometry.Label(annotation.Pts, annotation.Measurement!);
		}

		async Task SetScopeAsync(bool perPage)
		{
			Task showing = ShowMeasurementSettingsAsync(settings);
			await RegionWaitAsync(() => FindMeasurementDialog("measurementSettings")?.Content is ScrollViewer, "open the scope settings");
			var dialog = FindMeasurementDialog("measurementSettings")!;
			MeasurementSettingsControl<CheckBox>(dialog, "MeasurementScalePerPage").IsChecked = perPage;
			var ratio = MeasurementSettingsControl<NumberBox>(dialog, "MeasurementGlobalRatio");
			RegionCheck(ratio.IsEnabled == !perPage, "the global ratio is editable only in uniform mode");
			if (perPage)
			{
				var fields = MeasurementSettingsFields(dialog).Children;
				RegionCheck(fields.OfType<TextBlock>().Any(text =>
					text.Text == UiText.L("请在各页右下角点击「设置当前页比例」，为该页指定比例。")), "per-page mode guides users to the bottom-right button");
			}
			else
			{
				ratio.Text = "invalid";
				await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementSettings"), "PrimaryButton");
				await RegionWaitAsync(() => MeasurementSettingsFields(dialog).Children.OfType<TextBlock>().Any(text =>
					text.Visibility == Visibility.Visible && text.Text == UiText.L("请输入有效的全局测量比例。")),
					"invalid global scale displays an error");
				RegionCheck(FindMeasurementDialog("measurementSettings") == dialog && _viewerPreferences.MeasurementScalePerPage,
					"invalid global input keeps the dialog open and leaves the current scope intact");
				ratio.Value = 50;
			}
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthUnit").SelectedIndex = 2;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthPrecision").SelectedIndex = 2;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthRoundingMm").SelectedIndex = 0;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementAreaUnit").SelectedIndex = 0;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementAreaPrecision").SelectedIndex = 3;
			await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementSettings"), "PrimaryButton");
			await showing;
			RegionCheck(ViewerPreferences.Load(settings).MeasurementScalePerPage == perPage, "persist the selected scale scope");
		}

		NumberBox PageRatioBox() => ((StackPanel)FindMeasurementDialog("measurementScale")!.Content).Children.OfType<NumberBox>().Single();

		async Task SetPageRatioAsync(double ratio)
		{
			StatusScale_Click(BtnMeasureScale, new RoutedEventArgs());
			await RegionWaitAsync(() => FindMeasurementDialog("measurementScale")?.Content is StackPanel,
				"open the bottom-right page ratio dialog");
			PageRatioBox().Value = ratio;
			await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementScale"), "PrimaryButton");
			await RegionWaitAsync(() => CurrentMeasurementScale is { } scale && Math.Abs(scale.RatioDenominator() - ratio) < 1E-9,
				"set the current page's custom ratio");
		}
	}
}
