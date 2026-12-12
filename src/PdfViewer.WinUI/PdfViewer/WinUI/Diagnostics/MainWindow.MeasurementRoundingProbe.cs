using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Services.App;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunMeasurementRoundingProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "measurement-rounding.json");
		string settings = Path.Combine(directory, "measurement-rounding-settings.json");
		string input = Path.Combine(directory, "axis-drawing-copy.pdf");
		AnnotSpec[] changed = [];
		try
		{
			File.WriteAllText(settings, "{\"MeasurementLengthRoundingMm\":2}");
			RegionCheck(ViewerPreferences.Load(settings).MeasurementLengthRoundingMm == 1, "invalid saved increments return to 1 mm");
			File.WriteAllText(settings, "{}");
			RegionCheck(ViewerPreferences.Load(settings).MeasurementLengthRoundingMm == 1, "existing preferences default to 1 mm");
			RegionCheck(await OpenPdfAsync(input), "open a copy of the actual axis drawing");
			SetContinuousReading(false);
			await ConfigureAsync(1, apply: false);
			MeasurementScale scale = CurrentMeasurementScale!;
			RegionCheck(Math.Abs(scale.RatioDenominator() - 200) < 1E-9, "set the same 1:200 scale as the axis measurements");

			PdfPoint left = new(631.44890881, 555.02868138);
			PdfPoint centre = new(748.44008185, 516.00214115);
			PdfPoint right = new(865.38437956, 476.99123784);
			var first = Draw(MeasurementKind.Length, [left, centre]);
			var second = Draw(MeasurementKind.Length, [centre, right]);
			var third = Draw(MeasurementKind.Length, [new(631, 590), new(631 + 8712.6 / scale.MillimetresPerPoint, 590)]);
			var locked = Draw(MeasurementKind.Length, [new(631, 610), new(631 + 8712.6 / scale.MillimetresPerPoint, 610)]);
			locked.Locked = true;
			var area = Draw(MeasurementKind.Area, [new(840, 580), new(875, 580), new(875, 610)]);
			changed = [first, second, third];
			string expectedArea = Label(area);
			var before = new[] { first, second, third, locked, area }.ToDictionary(mark => mark.Id, mark => (
				Points: mark.Pts.ToArray(), Scale: mark.Measurement!.Scale, Raw: MeasurementGeometry.Value(mark.Pts, mark.Measurement),
				Table: MeasurementGeometry.FormatValue(mark.Pts, mark.Measurement), Unit: mark.Measurement.Unit));
			CheckLabels("8702 mm", "8698 mm", "8713 mm");

			await ConfigureAsync(5, apply: false);
			CheckLabels("8702 mm", "8698 mm", "8713 mm");
			var newLength = Draw(MeasurementKind.Length, [new(631, 630), new(631 + 8712.6 / scale.MillimetresPerPoint, 630)]);
			RegionCheck(newLength.Measurement!.LengthRoundingMm == 5 && Label(newLength) == "8715 mm", "new lengths use the saved default");
			await ConfigureAsync(5, apply: true, screenshot: true);
			CheckLabels("8700 mm", "8700 mm", "8715 mm");
			RegionCheck(changed.All(mark => mark.Measurement!.LengthRoundingMm == 5), "apply the already selected default to existing labels");

			await ConfigureAsync(10, apply: true, cancel: true);
			CheckLabels("8700 mm", "8700 mm", "8715 mm");
			RegionCheck(ViewerPreferences.Load(settings).MeasurementLengthRoundingMm == 5, "cancel leaves settings and annotations intact");
			await ConfigureAsync(10, apply: true);
			CheckLabels("8700 mm", "8700 mm", "8710 mm");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Label(third) == "8715 mm", "undo restores the previous display step");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Label(third) == "8710 mm", "redo restores the chosen display step");
			RegionCheck(Label(locked) == "8713 mm" && Label(area) == expectedArea && area.Measurement!.LengthRoundingMm == null,
				"locked dimensions and area are left out of the update");
			SelectAnnot(null);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare axis measurements for save");
			RegionCheck(await SaveCurrentPdfAsync(), "save the re-rounded PDF as editable measurement annotations");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(input), "reopen the PDF with its updated label appearances");
			var reopened = AnnotsHere.Where(mark => before.ContainsKey(mark.Id)).ToDictionary(mark => mark.Id);
			RegionCheck(reopened.Count == before.Count && before.All(entry =>
			{
				var mark = reopened[entry.Key];
				var old = entry.Value;
				return mark.Pts.SequenceEqual(old.Points) && mark.Measurement!.Scale == old.Scale && mark.Measurement.Unit == old.Unit &&
					MeasurementGeometry.Value(mark.Pts, mark.Measurement) == old.Raw &&
					MeasurementGeometry.FormatValue(mark.Pts, mark.Measurement) == old.Table;
			}), "original points, scale, measured values and annotation-list data survive save and reopen");
			RegionCheck(changed.All(mark => reopened[mark.Id].Measurement!.LengthRoundingMm == 10 && Label(reopened[mark.Id]) == Label(mark)),
				"reopening retains the chosen increment and label");
			File.WriteAllText(proof, JsonSerializer.Serialize(new
			{
				Passed = true, Default = 1, Steps = new[] { 1, 5, 10 }, OriginalValuesRetained = true,
				Marks = changed.Select(mark => new { mark.Id, Label = Label(mark), Raw = before[mark.Id].Raw }).ToArray()
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		AnnotSpec Draw(MeasurementKind kind, PdfPoint[] points)
		{
			BeginMeasurementDrawing(kind, CurrentMeasurementScale!);
			_polyPts.AddRange(points);
			RegionCheck(FinishMeasurementDraft(), "finish a real measurement annotation");
			return AnnotsHere.Last();
		}

		static string Label(AnnotSpec mark) => MeasurementGeometry.Label(mark.Pts, mark.Measurement!);
		void CheckLabels(params string[] expected) => RegionCheck(changed.Select(Label).SequenceEqual(expected),
			"the axis labels use the expected millimetre increments");

		async Task ConfigureAsync(int step, bool apply, bool screenshot = false, bool cancel = false)
		{
			Task showing = ShowMeasurementSettingsAsync(settings);
			await RegionWaitAsync(() => FindMeasurementDialog("measurementSettings")?.Content is ScrollViewer, "open the measurement settings");
			var dialog = FindMeasurementDialog("measurementSettings")!;
			var rounding = MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthRoundingMm");
			RegionCheck(rounding.Items.OfType<string>().SequenceEqual(new[] { "1 mm", "5 mm", "10 mm" }), "offer exactly the three requested increments");
			rounding.SelectedItem = $"{step} mm";
			MeasurementSettingsControl<CheckBox>(dialog, "MeasurementScalePerPage").IsChecked = false;
			MeasurementSettingsControl<NumberBox>(dialog, "MeasurementGlobalRatio").Value = 200;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthUnit").SelectedIndex = 1;
			MeasurementSettingsControl<ComboBox>(dialog, "MeasurementLengthPrecision").SelectedIndex = 0;
			var existing = MeasurementSettingsControl<CheckBox>(dialog, "ApplyLengthRoundingToDocument");
			RegionCheck(!apply || existing.Visibility == Visibility.Visible, "the apply-to-existing control is available when there are measurements");
			existing.IsChecked = apply;
			if (screenshot)
				await CaptureDialogAsync(dialog, Path.Combine(directory, "measurement-rounding-settings.png"));
			await ClickDocumentProbeDialogAsync(() => FindMeasurementDialog("measurementSettings"), cancel ? "CloseButton" : "PrimaryButton");
			await showing;
		}
	}
}
