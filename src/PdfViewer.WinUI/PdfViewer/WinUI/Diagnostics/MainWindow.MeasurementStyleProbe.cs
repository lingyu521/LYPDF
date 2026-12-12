using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using Path = System.IO.Path;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunMeasurementStyleProbeAsync(string directory)
	{
		string result = Path.Combine(directory, "measurement-styles.json");
		string pdf = Path.Combine(directory, "measurement-styles.pdf");
		try
		{
			bool hatchSmoke = Environment.GetEnvironmentVariable("LYPDF_STANDARD_HATCH_MEASUREMENT_SMOKE") == "1";
			PdfBlankDocument.WriteNew(pdf, 600, 700, 2);
			RegionCheck(await OpenPdfAsync(pdf), "open the measurement appearance fixture");
			SetContinuousReading(false);
			SelectPanelTab(3);
			_viewerPreferences.MeasurementLengthUnit = "mm";
			_viewerPreferences.MeasurementLengthPrecision = 0;
			_viewerPreferences.MeasurementAreaUnit = "m";
			_viewerPreferences.MeasurementAreaPrecision = 0;
			var solid = Draw(MeasurementKind.Area, [new(60, 65), new(240, 65), new(240, 190), new(60, 190)]);
			VerifyThicknessPresets(solid);
			PropFillHighlight.IsChecked = false;
			SelectTag(PropHatch, (int)FillStyles.None);
			SelectFillColorItem(PropFillColor, 0xffffff00);
			PropFillOpacity.Value = 65;
			await RegionWaitAsync(() => Visuals(solid).OfType<Polygon>().Any(mark =>
				mark.Fill is SolidColorBrush { Color.R: 255, Color.G: 255, Color.B: 0 }) && HasCaption(solid),
				"the area fill color and measurement label update on the canvas");

			RegionCheck(PropMeasurementGroup.Visibility == Visibility.Visible && PropMeasurementName.IsEnabled &&
				PropMeasurementUnit.Items.Cast<AnnotationMeasurementUnitChoice>().All(choice => choice.Name.EndsWith('²')) &&
				!MeasurementToolbar.Children.OfType<Button>().Any(button => Equals(button.Content, UiText.L("测量属性"))),
				"the measured-area group is visible and the separate toolbar button is gone");
			PropMeasurementName.Text = "Room A";
			PropMeasurementCategory.Text = "Floor area";
			CommitMeasurementPanelText();
			PropMeasurementUnit.SelectedItem = PropMeasurementUnit.Items.Cast<AnnotationMeasurementUnitChoice>()
				.Single(choice => choice.Unit == "ft");
			PropMeasurementPrecision.Value = 2;
			PropMeasurementTextSize.Value = 13;
			PropMeasurementOffsetX.Value = 8;
			PropMeasurementOffsetY.Value = -3;
			RegionCheck(solid.Measurement is { Name: "Room A", Category: "Floor area", Unit: "ft", Precision: 2 } &&
				solid.FontSize == 13 && solid.Measurement.LabelOffset.Equals(new PdfPoint(8, -3)) &&
				PropMeasurementValue.Text.Contains("ft²", StringComparison.Ordinal),
				$"inline measurement fields update the annotation and result: {MeasurementProperties.From(solid)} / {PropMeasurementValue.Text}");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && solid.Measurement!.LabelOffset.Y == 0, "undo the inline edit");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && solid.Measurement!.LabelOffset.Y == -3, "redo the inline edit");
			await CaptureDialogAsync(PropMeasurementGroup, Path.Combine(directory, "measurement-properties.png"));

			var hatch = Draw(MeasurementKind.Area, [new(330, 60), new(560, 60), new(560, 215),
				new(475, 215), new(475, 145), new(330, 145)]);
			PropFillHighlight.IsChecked = false;
			SelectFillColorItem(PropFillColor, 0xff00ffff);
			SelectAciItem(PropHatchColor, 0xff0000ff);
			SelectTag(PropHatch, (int)(hatchSmoke ? FillStyles.StandardDots30 : FillStyles.Hatch));
			PropFillOpacity.Value = 70;
			await RegionWaitAsync(() => Visuals(hatch).OfType<Image>().Any() && HasCaption(hatch),
				"the clipped hatch and measurement label coexist");
			if (hatchSmoke)
			{
				SelectAnnot(null);
				await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the hatched area for saving");
				RegionCheck(await SaveCurrentPdfAsync(), "save the standard dots and measurement label");
				await CloseCurrentFileAsync();
				RegionCheck(await OpenPdfAsync(pdf), "reopen the hatched measurement");
				RegionCheck(AnnotsHere.Any(mark => mark.Id == hatch.Id && mark.Measurement is { HasStyledPathAppearance: true } &&
					mark.FillStyle == FillStyles.StandardDots30), "the standard dots and editable area survive");
				File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, Style = hatch.FillStyle.ToString(), File = pdf }));
				Environment.Exit(0);
				return;
			}
			RegionCheck(OpenAnnotationPropertiesAt(ToDip(new PdfPoint(405, 100))), "the page double-click route reaches measurement properties");
			var dialogName = await WaitForNameFieldAsync();
			RegionCheck(_selSpec == hatch, "the double-click selects the area under the pointer");
			dialogName.Text = "Cancel this change";
			await RegionWaitAsync(() => hatch.Measurement!.Name == "Cancel this change", "the dialog still previews edited fields");
			await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementProperties"), "CloseButton");
			await RegionWaitAsync(() => FindMeasurementDialog("measurementProperties") == null && hatch.Measurement!.Name == "",
				"cancel rolls back the dialog preview");
			RegionCheck(OpenAnnotationPropertiesAt(ToDip(new PdfPoint(405, 100))), "reopen the dialog through the double-click route");
			(await WaitForNameFieldAsync()).Text = "Hatched area";
			await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementProperties"), "PrimaryButton");
			await RegionWaitAsync(() => FindMeasurementDialog("measurementProperties") == null &&
				PropMeasurementName.Text == "Hatched area", "confirm writes the dialog change back to the panel");

			var dashed = Draw(MeasurementKind.Polylength, [new(75, 325), new(260, 325), new(260, 375), new(520, 375)]);
			SelectArrowItem(PropArrow, ArrowStyles.Filled30);
			SelectArrowItem(PropArrowTail, ArrowStyles.HollowCircle);
			SelectTag(PropLineStyle, (int)LineStyles.Dash);
			SelectAciItem(PropLineColor, 0xff0000ff);
			PropThickness.Value = NearestThicknessPreset(0.5);
			await RegionWaitAsync(() => Visuals(dashed).OfType<Polyline>().Any(line => line.StrokeDashArray?.Count == 2) &&
				Visuals(dashed).OfType<Polygon>().Count() == 2 && HasCaption(dashed), "dash, both endings and the length label render together");

			var wavy = Draw(MeasurementKind.Polylength, [new(75, 450), new(320, 450), new(410, 505), new(520, 505)]);
			SelectArrowItem(PropArrow, ArrowStyles.Full);
			SelectArrowItem(PropArrowTail, ArrowStyles.Hollow);
			SelectTag(PropLineStyle, (int)LineStyles.Wavy);
			SelectAciItem(PropLineColor, 0xffff0000);
			await RegionWaitAsync(() => Visuals(wavy).OfType<Polyline>().Any(line => line.Points.Count > wavy.Pts.Count) &&
				Visuals(wavy).OfType<Polygon>().Count() == 2 && HasCaption(wavy), "the wave path and both endings render together");

			GoToFitPage(1);
			var multiply = Draw(MeasurementKind.Area, [new(80, 100), new(310, 100), new(310, 320), new(80, 320)]);
			PropFillHighlight.IsChecked = true;
			SelectFillColorItem(PropFillColor, 0xff00ff00);
			SelectTag(PropHatch, (int)FillStyles.None);
			PropFillOpacity.Value = 55;
			await RegionWaitAsync(() => Visuals(multiply).OfType<Image>().Any() && HasCaption(multiply),
				"the area fill highlight uses the page-composited preview");
			SelectAnnot(null);
			RegionCheck(PropMeasurementGroup.Visibility == Visibility.Collapsed, "the measurement group disappears when deselected");
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare styled measurements to save");
			RegionCheck(await SaveCurrentPdfAsync(), "save the measurement appearances");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(pdf);
				var marks = AnnotPdfReader.Read(saved).Values.SelectMany(page => page).ToDictionary(mark => mark.Id);
				RegionCheck(marks.Count == 5 && marks.Values.All(mark => mark.Measurement is { HasStyledPathAppearance: true }),
					"all five measurements remain editable");
				RegionCheck(marks[solid.Id].Measurement is { Name: "Room A", Category: "Floor area", Unit: "ft", Precision: 2 } &&
					marks[solid.Id].FontSize == 13 && marks[solid.Id].Measurement!.LabelOffset.Equals(new PdfPoint(8, -3)) &&
					Math.Abs(marks[solid.Id].Thickness / 72.0 * 25.4 - 0.4) < 0.00001 &&
					marks[hatch.Id].FillStyle == FillStyles.Hatch && marks[dashed.Id].Arrow == ArrowStyles.Filled30 &&
					marks[dashed.Id].ArrowTail == ArrowStyles.HollowCircle && marks[wavy.Id].LineStyle == LineStyles.Wavy,
					"reopening retains the chosen style and inline properties");
			}
			await VerifyLegacyMeasurementStylesAsync(directory, hatch, dashed);
			await VerifyAnnotationLineWidthsAsync(directory);
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, Saved = 5, Legacy = 2,
				InlineProperties = true, DialogCancel = true, DialogConfirm = true, FillHighlight = true,
				ActualLineWidths = true, LineWidthUnit = PropThicknessUnit.Text, ThinLineWidthPresets = new[] { 0.15, 0.2, 0.3, 0.4 } }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		AnnotSpec Draw(MeasurementKind kind, PdfPoint[] points)
		{
			BeginMeasurementDrawing(kind, new MeasurementScale(25.4));
			_polyPts.AddRange(points);
			RegionCheck(FinishMeasurementDraft(), "commit a measurement using the actual drawing command");
			return AnnotsHere.Last();
		}

		System.Collections.Generic.IEnumerable<FrameworkElement> Visuals(AnnotSpec spec) => AnnotLayer.Children
			.OfType<FrameworkElement>().Where(element => Equals(element.Tag, BandTag + spec.Id));
		bool HasCaption(AnnotSpec spec) => Visuals(spec).OfType<XamlPath>().Any(path => path.Fill != null);
		static void SelectTag(ComboBox box, int tag) => box.SelectedItem = box.Items.OfType<ComboBoxItem>()
			.Single(option => Equals(option.Tag, tag));

		async Task<TextBox> WaitForNameFieldAsync()
		{
			TextBox? field = null;
			await RegionWaitAsync(() =>
			{
				if (FindMeasurementDialog("measurementProperties") is not { } dialog)
					return false;
				field = MeasurementSettingsFields(dialog).Children.OfType<TextBox>()
					.Single(box => Equals(box.Header, UiText.L("名称")));
				return field.IsLoaded && field.ActualWidth > 0;
			}, "load the measurement name field before editing");
			return field!;
		}
	}

	private void VerifyThicknessPresets(AnnotSpec spec)
	{
		spec.Thickness = 0.27 / 25.4 * 72.0;
		SelectAnnot(spec);
		RefreshPropPanel();
		RootGrid.UpdateLayout();
		RegionCheck(PropThicknessUnit.Text == "mm" && PropThicknessUnit.ActualWidth > 0 &&
			PropThicknessUnit.TransformToVisual(PropThicknessBox).TransformPoint(default).X >= PropThicknessBox.ActualWidth,
			"show the unit to the right of the editable line width");
		RegionCheck(PropThicknessBox.Text == FormatMm(0.27), "the readout preserves a width between slider stops");
		double original = spec.Thickness;
		CommitThicknessBox();
		PropThicknessBox.Text = "invalid";
		CommitThicknessBox();
		RegionCheck(spec.Thickness == original && PropThicknessBox.Text == FormatMm(0.27),
			"leaving or cancelling an input never rounds the stored width");

		double[] expectedWidths = [0.15, 0.2, 0.3, 0.4, 0.5];
		for (int index = 0; index < expectedWidths.Length; index++)
		{
			PropThickness.Value = index;
			double expected = expectedWidths[index];
			RegionCheck(Math.Abs(spec.Thickness / 72.0 * 25.4 - expected) < 0.00001 &&
				PropThicknessBox.Text == FormatMm(expected) &&
				Equals(PropThickness.ThumbToolTipValueConverter.Convert((double)index, typeof(string), null, ""), $"{FormatMm(expected)} mm"),
				$"slider and tooltip use the {expected} mm preset");
		}
		PropThickness.Value = 3;
	}

	private async Task VerifyAnnotationLineWidthsAsync(string directory)
	{
		string pdf = Path.Combine(directory, "annotation-line-widths.pdf");
		PdfBlankDocument.WriteNew(pdf, 600, 700, 1);
		RegionCheck(await OpenPdfAsync(pdf), "open the annotation line width fixture");
		SetContinuousReading(false);
		GoToFitPage(0);
		var rectangle = BuildSpec("rect", new PdfPoint(35, 40), new PdfPoint(220, 200))!;
		CommitSpec(rectangle);
		VerifyThicknessPresets(rectangle);

		var stamp = BuildStampSpec(new PdfPoint(260, 50), new PdfPoint(490, 155), "QA")!;
		CommitSpec(stamp);
		SelectAnnot(stamp);
		RegionCheck(PropThicknessBox.Text == FormatMm(2.0 / 72.0 * 25.4), "the stamp shows the width of its frame");
		PropThickness.Value = 1;
		RegionCheck(Math.Abs(stamp.StampFrameWidth / 72.0 * 25.4 - 0.2) < 0.00001,
			"the stamp slider changes the frame width");
		UndoAnnot();
		await RegionWaitAsync(() => !_historyRunning && stamp.StampFrameWidth == 2.0, "undo the stamp frame width change");
		RedoAnnot();
		await RegionWaitAsync(() => !_historyRunning && Math.Abs(stamp.StampFrameWidth / 72.0 * 25.4 - 0.2) < 0.00001,
			"redo the stamp frame width change");
		SelectAnnot(null);
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the annotation line width fixture to save");
		RegionCheck(await SaveCurrentPdfAsync(), "save the annotation line widths");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(pdf);
			var marks = AnnotPdfReader.Read(saved).Values.SelectMany(page => page).ToDictionary(mark => mark.Id);
			RegionCheck(Math.Abs(marks[rectangle.Id].Thickness / 72.0 * 25.4 - 0.4) < 0.00001,
				"reopening retains the rectangle line width");
			RegionCheck(Math.Abs(marks[stamp.Id].StampFrameWidth / 72.0 * 25.4 - 0.2) < 0.00001,
				"reopening retains the stamp frame width");
		}
	}

	private async Task VerifyLegacyMeasurementStylesAsync(string directory, params AnnotSpec[] examples)
	{
		string original = Path.Combine(directory, "legacy-style-original.pdf");
		string updated = Path.Combine(directory, "legacy-style-updated.pdf");
		var labels = examples.ToDictionary(mark => mark.Id, mark => MeasurementGeometry.Label(mark.Pts, mark.Measurement!));
		byte[] blank = PdfBlankDocument.CreateBytes(600, 700, 2);
		using (await PdfiumGate.EnterAsync())
		{
			using var fixture = new PdfDocument(blank);
			for (int i = 0; i < examples.Length; i++)
			{
				var mark = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(examples[i], AnnotPdfReader.JsonOptions), AnnotPdfReader.JsonOptions)!;
				mark.Measurement!.HasStyledPathAppearance = false;
				mark.Measurement.Version = MeasurementSpec.RoundedDisplayVersion;
				PrepareMeasurementLabel(mark);
				labels[mark.Id] = MeasurementGeometry.Label(mark.Pts, mark.Measurement);
				nint page = fixture.AcquirePage(i);
				AnnotPdfWriter.WriteAnnotation(page, mark, 600, 700, doc: fixture.DocPtr);
				nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, 0);
				try
				{
					var points = mark.Pts.Select(point => new PdfPoint(point.X, 700 - point.Y)).ToArray();
					string plain = AnnotationStrokeGeometry.PdfPath(points, closed: i == 0);
					RegionCheck(PdfiumNative.FPDFAnnot_SetAP(annotation, 0, $"q 0 0 0 RG 1 w {plain}S Q") != 0,
						"create the old appearance with styles stored only in the model");
					// Legacy measurements predate the appearance digest. A digest for
					// the replaced stream would imitate an edit by another reader.
					RegionCheck(PdfiumNative.FPDFAnnot_SetStringValue(annotation, "PV_APDigest", "") != 0,
						"create a legacy measurement without an appearance digest");
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
			}
			using var stream = File.Create(original);
			RegionCheck(PdfiumSave.SaveTo(fixture.DocPtr, stream).ok, "write the legacy measurement fixture");
		}
		File.Copy(original, updated);
		RegionCheck(await OpenPdfAsync(updated), "open the legacy style fixture");
		RegionCheck(File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(updated)), "opening does not rewrite the PDF");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare explicit save of measurements on both pages");
		RegionCheck(await SaveCurrentPdfAsync(), "save the updated legacy measurement appearances");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(updated);
			var marks = AnnotPdfReader.Read(saved).Values.SelectMany(page => page).ToArray();
			RegionCheck(marks.Length == 2 && marks.All(mark => mark.Measurement is
				{ Version: MeasurementSpec.RoundedDisplayVersion, HasStyledPathAppearance: true } &&
				labels[mark.Id] == MeasurementGeometry.Label(mark.Pts, mark.Measurement)),
				"older styled measurements get refreshed appearances without changing version or labels");
		}
	}
}
