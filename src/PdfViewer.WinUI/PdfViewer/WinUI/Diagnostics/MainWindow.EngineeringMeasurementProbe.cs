using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Services.App;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunEngineeringMeasurementProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "engineering-measurement.json");
		string target = Path.Combine(directory, "engineering-measurements.pdf");
		string previousLength = _viewerPreferences.MeasurementLengthUnit;
		string previousArea = _viewerPreferences.MeasurementAreaUnit;
		try
		{
			PdfBlankDocument.WriteNew(target, 600, 720, 4);
			RegionCheck(await OpenPdfAsync(target), "open a separate measurement target");
			SetContinuousReading(value: false);
			var defaults = new ViewerPreferences();
			RegionCheck((defaults.MeasurementLengthUnit, defaults.MeasurementAreaUnit) == ("mm", "m"), "new preferences default to mm and m²");
			_viewerPreferences.MeasurementLengthUnit = defaults.MeasurementLengthUnit;
			_viewerPreferences.MeasurementAreaUnit = defaults.MeasurementAreaUnit;
			_viewerPreferences.MeasurementScalePerPage = defaults.MeasurementScalePerPage;
			_viewerPreferences.MeasurementGlobalRatio = defaults.MeasurementGlobalRatio;
			_viewerPreferences.MeasurementLengthPrecision = defaults.MeasurementLengthPrecision;
			_viewerPreferences.MeasurementAreaPrecision = defaults.MeasurementAreaPrecision;
			string legacySettings = Path.Combine(directory, "legacy-measurement-settings.json");
			File.WriteAllText(legacySettings, "{\"MeasurementLengthUnit\":\"m\"}");
			var migrated = ViewerPreferences.Load(legacySettings);
			RegionCheck((migrated.MeasurementLengthUnit, migrated.MeasurementAreaUnit) == ("mm", "m"),
				"the previous shared default upgrades to mm and m²");
			Task<bool> calibration = ShowMeasurementScaleAsync(new PdfPoint(100, 100), new PdfPoint(200, 100));
			await RegionWaitAsync(() => FindDialog("measurementScale")?.Content is StackPanel, "open calibration with the default length unit");
			var calibrationFields = ((StackPanel)FindDialog("measurementScale")!.Content).Children;
			RegionCheck(calibrationFields.OfType<NumberBox>().Single().Value == 1000 &&
				calibrationFields.OfType<ComboBox>().Single().SelectedItem is AnnotationMeasurementUnitChoice { Unit: "mm" },
				"changing the default length unit keeps the same physical calibration preset");
			await ClickDocumentProbeDialogAsync(() => FindDialog("measurementScale"), "CloseButton");
			RegionCheck(!await calibration, "cancel calibration without changing scale");
			InvokeRegionButton(BtnMeasurementSettings);
			await RegionWaitAsync(() => CurrentDialog()?.Content is ScrollViewer, "open the real measurement settings button");
			var displayedLength = SelectUnit("MeasurementLengthUnit").Items.OfType<AnnotationMeasurementUnitChoice>()
				.Select(choice => choice.Name).ToArray();
			var displayedArea = SelectUnit("MeasurementAreaUnit").Items.OfType<AnnotationMeasurementUnitChoice>()
				.Select(choice => choice.Name).ToArray();
			RegionCheck(displayedLength.SequenceEqual(new[] { "m", "mm", "in", "ft" }) &&
				displayedArea.SequenceEqual(new[] { "m²", "mm²", "in²", "ft²" }), "the length and area controls have separate unit choices");
			RegionCheck(SelectUnit("MeasurementLengthPrecision").Items.Cast<string>().SequenceEqual(new[] { "0", "0.0", "0.00", "0.000" }) &&
				SelectUnit("MeasurementAreaPrecision").Items.Cast<string>().SequenceEqual(new[] { "0", "0.0", "0.00", "0.000" }),
				"each measurement type offers four decimal precisions");
			await CaptureDialogAsync(CurrentDialog()!, Path.Combine(directory, "measurement-unit-dialog.png"));
			await ClickDocumentProbeDialogAsync(CurrentDialog, "CloseButton");
			await RegionWaitAsync(() => CurrentDialog() == null, "close the toolbar chooser");

			string settings = Path.Combine(directory, "measurement-settings.json");
			Task pick = ShowMeasurementSettingsAsync(settings);
			await RegionWaitAsync(() => CurrentDialog()?.Content is ScrollViewer, "open the same chooser for settings persistence");
			SelectUnit("MeasurementLengthUnit").SelectedIndex = 3;
			SelectUnit("MeasurementLengthPrecision").SelectedIndex = 2;
			await ClickDocumentProbeDialogAsync(CurrentDialog, "PrimaryButton");
			await pick;
			var selected = ViewerPreferences.Load(settings);
			RegionCheck((selected.MeasurementLengthUnit, selected.MeasurementLengthPrecision,
				selected.MeasurementAreaUnit, selected.MeasurementAreaPrecision) == ("ft", 2, "m", 0),
				"changing length settings preserves the independently selected area settings");
			pick = ShowMeasurementSettingsAsync(settings);
			await RegionWaitAsync(() => CurrentDialog()?.Content is ScrollViewer, "open the chooser to change area");
			SelectUnit("MeasurementAreaUnit").SelectedIndex = 2;
			SelectUnit("MeasurementAreaPrecision").SelectedIndex = 3;
			await ClickDocumentProbeDialogAsync(CurrentDialog, "PrimaryButton");
			await pick;
			selected = ViewerPreferences.Load(settings);
			RegionCheck((selected.MeasurementLengthUnit, selected.MeasurementLengthPrecision,
				selected.MeasurementAreaUnit, selected.MeasurementAreaPrecision) == ("ft", 2, "in", 3),
				"changing area precision and unit persists independently");
			_viewerPreferences.MeasurementLengthPrecision = 0;
			_viewerPreferences.MeasurementAreaPrecision = 0;

			(MeasurementKind Kind, PdfPoint[] Points, string Prefix, bool Area)[] examples =
			[
				(MeasurementKind.Polylength, [new(70, 175), new(150, 115), new(320, 185)], "L=", false),
				(MeasurementKind.Perimeter, [new(70, 290), new(270, 290), new(260, 420), new(70, 405)], "C=", false),
				(MeasurementKind.Area, [new(340, 315), new(540, 315), new(540, 440), new(470, 440), new(470, 400), new(340, 400)], "S=", true),
				(MeasurementKind.Angle, [new(115, 530), new(115, 650), new(245, 650)], "", false)
			];
			string[] areaUnits = ["ft", "m", "mm", "in"];
			string[] roundedDefaults = ["L=7210mm", "C=16154mm", "S=13m²", "90°"];
			var created = new Dictionary<string, string>();
			foreach ((string unit, int index) in MeasurementLengthUnits.Select((unit, index) => (unit, index)))
			{
				_viewerPreferences.MeasurementLengthUnit = unit;
				_viewerPreferences.MeasurementAreaUnit = areaUnits[index];
				GoToFitPage(index);
				RegionCheck(_page == index, "select the intended measurement page");
				int exampleIndex = 0;
				foreach (var (kind, points, prefix, area) in examples)
				{
					BeginMeasurementDrawing(kind, new MeasurementScale(25.4));
					_polyPts.AddRange(points);
					RegionCheck(FinishMeasurementDraft(), "commit the measurement through the regular drawing command");
					var mark = AnnotsHere.Last();
					string label = MeasurementGeometry.Label(mark.Pts, mark.Measurement!);
					string expectedUnit = area ? areaUnits[index] : unit;
					RegionCheck(mark.Measurement!.Unit == expectedUnit && mark.Measurement.Precision == 0 && !label.Contains('.') &&
						(kind == MeasurementKind.Angle ? label == "90°" : label.StartsWith(prefix, StringComparison.Ordinal) &&
							label.EndsWith(expectedUnit + (area ? "²" : ""), StringComparison.Ordinal)),
						"apply the independent unit and integer label format");
					if (index == 1)
						RegionCheck(label == roundedDefaults[exampleIndex], "round the number in the default unit pair");
					exampleIndex++;
					RegionCheck(mark.Measurement.LabelOutline?.Count > 0, "generate visible vector text");
					if (kind == MeasurementKind.Angle)
					{
						var arc = MeasurementGeometry.DimensionSegments(mark).ToArray();
						var middle = arc[arc.Length / 2].Start;
						RegionCheck(arc.Length >= 20 && HitTestOne(mark, middle.X, middle.Y), "the angle arc and arrows are drawn and hit-testable");
					}
					if (area)
					{
						var picker = MeasurementUnits(expectedUnit, MeasurementKind.Area);
						RegionCheck(picker.Items.OfType<AnnotationMeasurementUnitChoice>().All(choice => choice.Name.EndsWith('²')),
							"the area-properties picker displays square units");
					}
					created.Add(mark.Id, label);
				}
			}
			SelectAnnot(null);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the document to save");
			RegionCheck(await SaveCurrentPdfAsync(), "save all measurement styles as vector annotations");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(target);
				var readback = AnnotPdfReader.Read(saved).Values.SelectMany(page => page).ToArray();
				RegionCheck(readback.Length == 16 && readback.All(item =>
					created[item.Id] == MeasurementGeometry.Label(item.Pts, item.Measurement!)), "save and reopening retain all 16 labels and units");
			}
			await VerifyMeasurementScaleScopesAsync(directory, settings);
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, LengthUnits = displayedLength,
				AreaUnits = displayedArea, IndependentSettings = true, RoundedDefaults = roundedDefaults,
				SavedMeasurements = created.Values.ToArray(), NativeVectorReadback = true, ScaleScopes = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
		finally
		{
			_viewerPreferences.MeasurementLengthUnit = previousLength;
			_viewerPreferences.MeasurementAreaUnit = previousArea;
		}

		ContentDialog? CurrentDialog() => FindMeasurementDialog("measurementSettings");
		ContentDialog? FindDialog(string tag) => FindMeasurementDialog(tag);

		ComboBox SelectUnit(string id) => MeasurementSettingsControl<ComboBox>(CurrentDialog()!, id);
	}

	private ContentDialog? FindMeasurementDialog(string tag) => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
		.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
		.FirstOrDefault(dialog => Equals(dialog.Tag, tag));

	private static T MeasurementSettingsControl<T>(ContentDialog dialog, string id) where T : FrameworkElement
	{
		var fields = MeasurementSettingsFields(dialog).Children;
		return fields.OfType<T>().Concat(fields.OfType<Grid>().SelectMany(grid => grid.Children.OfType<T>()))
			.Single(control => AutomationProperties.GetAutomationId(control) == id);
	}

	private static StackPanel MeasurementSettingsFields(ContentDialog dialog)
	{
		var content = ((ScrollViewer)dialog.Content).Content;
		return content is Border { Child: StackPanel fields } ? fields : (StackPanel)content;
	}
}
