using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using Line = Microsoft.UI.Xaml.Shapes.Line;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunLinearDimensionProbeAsync(string directory)
	{
		const int width = 600;
		const int height = 260;
		string target = Path.Combine(directory, "linear-dimensions.pdf");
		string proof = Path.Combine(directory, "linear-dimensions.json");
		string originalUnit = _viewerPreferences.MeasurementLengthUnit;
		int originalPrecision = _viewerPreferences.MeasurementLengthPrecision;
		(MeasurementKind Kind, PdfPoint First, PdfPoint Second)[] cases =
		[
			(MeasurementKind.Length, new(64, 188), new(155, 84)),
			(MeasurementKind.Horizontal, new(228, 102), new(385, 126)),
			(MeasurementKind.Vertical, new(525, 74), new(515, 196))
		];
		try
		{
			using (await PdfiumGate.EnterAsync())
			{
				nint document = PdfiumNative.FPDF_CreateNewDocument();
				RegionCheck(document != 0, "create a drawing fixture");
				try
				{
					for (int turn = 0; turn < 4; turn++)
					{
						bool sideways = turn % 2 != 0;
						nint page = PdfiumNative.FPDFPage_New(document, turn, sideways ? height : width, sideways ? width : height);
						RegionCheck(page != 0, "create a page for each document rotation");
						PdfiumNative.FPDFPage_SetRotation(page, turn);
						PdfiumNative.FPDF_ClosePage(page);
					}
					using var file = File.Create(target);
					RegionCheck(PdfiumSave.SaveTo(document, file).ok, "save the blank pages with rotations");
				}
				finally
				{
					PdfiumNative.FPDF_CloseDocument(document);
				}
			}
			RegionCheck(await OpenPdfAsync(target), "open the rotated drawing fixture");
			SetContinuousReading(false);
			SetRotation(0);
			_viewerPreferences.MeasurementLengthUnit = "mm";
			_viewerPreferences.MeasurementLengthPrecision = 0;
			var measurements = new List<object>();
			for (int turn = 0; turn < 4; turn++)
			{
				GoToFitPage(turn);
				RootGrid.UpdateLayout();
				RegionCheck(_page == turn && _doc!.GetPageRotation(turn) == turn, "enter the proper native page");
				foreach (var (kind, first, second) in cases)
				{
					BeginMeasurementDrawing(kind, new MeasurementScale(50.0));
					MenuSnapContent.IsChecked = false;
					SyncViewToolbar();
					var start = ToPagePt(new Windows.Foundation.Point(ViewportZoomMath.PtToDip(first.X) * _zoom,
						ViewportZoomMath.PtToDip(first.Y) * _zoom));
					var end = ToPagePt(new Windows.Foundation.Point(ViewportZoomMath.PtToDip(second.X) * _zoom,
						ViewportZoomMath.PtToDip(second.Y) * _zoom));
					RegionCheck(AnnotPointerPressed(start), "select the first endpoint through the drawing input");
					_polyHasHover = true;
					_polyHover = new PdfPoint(end.X, end.Y);
					var preview = new Canvas();
					PreviewMeasurement(preview);
					RegionCheck(preview.Children.OfType<Line>().Count() == 5 &&
						preview.Children.OfType<TextBlock>().Count() == 1, "preview shows the dimension and its label before the second click");
					RegionCheck(AnnotPointerPressed(end) && _measurementDrawing == null, "the second click commits the dimension");
					AnnotSpec mark = AnnotsHere.Last();
					var selection = AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Shape>()
						.Where(shape => Equals(shape.Tag, "hl-band:seladorn")).ToArray();
					RegionCheck(selection.Length == 2 && selection.All(shape => shape is Microsoft.UI.Xaml.Shapes.Ellipse),
						"length, horizontal and vertical dimensions show only the two endpoint controls");
					RegionCheck(mark.Measurement is { Version: MeasurementSpec.ConfiguredPrecisionVersion, Precision: 0, Unit: "mm" } &&
						mark.Measurement.Kind == kind && mark.Measurement.ProjectionRotation == turn * 90,
						"the committed measurement keeps its type and creation orientation");

					Line[] lines = AnnotLayer.Children.OfType<Line>().Where(line => Equals(line.Tag, BandTag + mark.Id)).ToArray();
					RegionCheck(lines.Length == 5, "the committed canvas has a dimension line, two witness lines and two ticks");
					var view = AnnotLayer.TransformToVisual(ContentHost);
					var dimensionStart = view.TransformPoint(new Windows.Foundation.Point(lines[0].X1, lines[0].Y1));
					var dimensionEnd = view.TransformPoint(new Windows.Foundation.Point(lines[0].X2, lines[0].Y2));
					double lineDx = dimensionEnd.X - dimensionStart.X;
					double lineDy = dimensionEnd.Y - dimensionStart.Y;
					double captionAngle = (MeasurementLabelRotation(mark) + turn * 90) * Math.PI / 180.0;
					double textDx = Math.Cos(captionAngle);
					double textDy = Math.Sin(captionAngle);
					RegionCheck(Math.Abs(lineDx * textDy - lineDy * textDx) < 0.02,
						"dimension text is parallel to the rendered XAML line");
					RegionCheck(kind == MeasurementKind.Vertical ? textDy < -0.999 : textDx > 0.0,
						"text is readable left to right or bottom to top");
					var origin = MeasurementGeometry.LabelOrigin(mark, MeasurementLabelRotation(mark));
					var center = origin.Offset(mark.Measurement.LabelWidth / 2, mark.Measurement.LabelHeight / 2);
					RegionCheck(HitTestOne(mark, center.X, center.Y), "the repositioned label can be selected");
					measurements.Add(new { Page = turn + 1, Kind = kind.ToString(), mark.Id,
						Label = MeasurementGeometry.Label(mark.Pts, mark.Measurement) });
				}
			}
			SelectAnnot(null);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the drawing for saving");
			RegionCheck(await SaveCurrentPdfAsync(), "save the rotated dimensions");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(target);
				var native = AnnotPdfReader.Read(saved);
				RegionCheck(native.Count == 4 && native.All(page => page.Value.Count == 3 && page.Value.All(mark =>
					mark.Measurement is { Version: MeasurementSpec.ConfiguredPrecisionVersion, Precision: 0, Unit: "mm" } &&
					mark.Measurement.ProjectionRotation == page.Key * 90)), "read back all twelve editable dimensions");
			}

			await VerifyLegacyDimensionsAsync(directory, width, height, cases);
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Rotations = 4, Measurements = measurements, LegacySaved = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
		finally
		{
			_viewerPreferences.MeasurementLengthUnit = originalUnit;
			_viewerPreferences.MeasurementLengthPrecision = originalPrecision;
		}
	}

	private async Task VerifyLegacyDimensionsAsync(string directory, int width, int height,
		(MeasurementKind Kind, PdfPoint First, PdfPoint Second)[] cases)
	{
		string original = Path.Combine(directory, "legacy-dimensions-original.pdf");
		string working = Path.Combine(directory, "legacy-dimensions-updated.pdf");
		var blank = PdfBlankDocument.CreateBytes(width, height, 2);
		using (await PdfiumGate.EnterAsync())
		{
			using var fixture = new PdfDocument(blank);
			for (int index = 0; index < cases.Length; index++)
			{
				var (kind, first, second) = cases[index];
				var mark = new AnnotSpec
				{
					Type = "polyline", Pts = [first, second], Color = 0xffc00000, Thickness = 0.8, FontSize = 10,
					Measurement = new MeasurementSpec { Version = 2, Kind = kind, Scale = new MeasurementScale(50.0) }
				};
				PrepareMeasurementLabel(mark);
				nint page = fixture.AcquirePage(index == 0 ? 0 : 1);
				AnnotPdfWriter.WriteAnnotation(page, mark, width, height, doc: fixture.DocPtr);
				nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, PdfiumNative.FPDFPage_GetAnnotCount(page) - 1);
				try
				{
					string legacy = FormattableString.Invariant($"q 1 0 0 RG 0.8 w {first.X} {height - first.Y} m {second.X} {height - second.Y} l S Q");
					RegionCheck(PdfiumNative.FPDFAnnot_SetAP(annotation, 0, legacy) != 0, "retain an old linear appearance for the migration test");
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
			}
			using var stream = File.Create(original);
			RegionCheck(PdfiumSave.SaveTo(fixture.DocPtr, stream).ok, "write the existing-annotation fixture");
		}
		File.Copy(original, working);
		RegionCheck(await OpenPdfAsync(working), "open a previously saved PDF containing linear measurements");
		RegionCheck(_s.AnnotsByPage.Values.SelectMany(marks => marks).Count(mark => mark.Measurement?.Version == 2) == 3 &&
			File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(working)), "opening alone does not write to the original PDF");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare the old PDF for an explicit save");
		RegionCheck(await SaveCurrentPdfAsync(), "refresh the standard appearance of old measurements on both pages");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(working);
			var newMarks = AnnotPdfReader.Read(saved).Values.SelectMany(marks => marks).ToArray();
			RegionCheck(newMarks.Length == 3 && newMarks.All(mark => mark.Measurement?.Version == MeasurementSpec.AlignedDimensionVersion),
				"the old measurements upgrade without redrawing the user-picked endpoints");
		}
	}
}
