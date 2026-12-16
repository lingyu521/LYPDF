using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunRevisionCloudProbeAsync(string directory)
	{
		string log = Path.Combine(directory, "revision-cloud-checks.json");
		string saved = Path.Combine(directory, "revision-cloud-compatibility.pdf");
		var checks = new List<string>();
		try
		{
			File.Copy(Path.Combine(directory, "revision-cloud-template.pdf"), saved, overwrite: true);
			RegionCheck(await OpenPdfAsync(saved), "open the labeled cloud fixture");
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			GoToFitPage(0);
			await WaitForZoomProbeAsync(() => ContentHost.ActualWidth > 120 && ContentHost.ActualHeight > 120, "the cloud fixture is laid out", 8);
			RegionCheck(AnnotToolButtons.Contains(TglAnnotRevisionCloud) && Icons.Exists("RevisionCloud") &&
				MainMenu.Items.Single(item => item.Title == UiText.L("批注")).Items.OfType<MenuFlyoutItem>()
					.Any(item => item.Text == UiText.L("修订云线")), "cloud toolbar SVG and annotations menu command");
			checks.Add("toolbar SVG and annotations menu");

			foreach ((ToggleButton button, string type) in new[]
			{
				(TglAnnotRect, "rect"), (TglAnnotEllipse, "ellipse"), (TglAnnotPolygon, "polygon")
			})
			{
				AnnotTool_Click(button, new RoutedEventArgs());
				RegionCheck(AnnotPointerPressed((72, 70)), "begin drawing " + type);
				if (type == "polygon")
				{
					AnnotPointerPressed((200, 70));
					AnnotPointerPressed((180, 122));
					AnnotMultiPointFinish();
				}
				else
				{
					if (type == "rect") AnnotPointerReleased((72, 70));
					AnnotPointerMoved((200, 122));
					if (type == "rect") AnnotPointerPressed((200, 122));
					AnnotPointerReleased((200, 122));
				}
				var shape = AnnotsHere.Last();
				RegionCheck(shape.Type == type, "created " + type);
				VerifyFillPattern(shape);
				await _s.Undo.UndoAsync();
			}
			checks.Add("rectangle and polygon share fine hatching, ellipse and saved fill presets retain their own defaults");

			double[] strengths = [0, 0.5, 1, 2];
			string[] shapes = ["rect", "ellipse", "polygon"];
			uint[] colors = [0xFF174EB3, 0xFF8A3278, 0xFF096957];
			var expected = new Dictionary<string, (string Type, double Intensity)>(StringComparer.Ordinal);
			for (int row = 0; row < shapes.Length; row++)
			{
				for (int column = 0; column < strengths.Length; column++)
				{
					double x = 66 + column * 192;
					double y = 133 + row * 124;
					string type = shapes[row];
					var a = new AnnotSpec
					{
						Type = type, Thickness = 1.35, Color = colors[row],
						Note = $"{type} — cloud intensity {strengths[column]:0.0}",
						Pts = type == "polygon"
							? [new(x, y + 8), new(x + 82, y), new(x + 131, y + 12),
								new(x + 130, y + 52), new(x + 72, y + 34), new(x + 28, y + 52), new(x, y + 43)]
							: [new(x, y), new(x + 132, y + 50)]
					};
					if (row == 0 && column == 2)
					{
						a.FillColor = 0xFFBED7FF;
						a.FillOpacity = 0.58;
						a.FillStyle = FillStyles.Solid;
					}
					if (row == 1 && column == 2)
					{
						a.HatchColor = 0xFFB662A4;
						a.FillOpacity = 0.66;
						a.FillStyle = FillStyles.Hatch;
					}
					CommitSpec(a);
					if (row == 0 && column == 0)
					{
						SelectPanelTab(0);
						Point click = At(x + 65, y + 25);
						RegionCheck(TryBeginGeomDrag(click) && _selSpec == a && _annotationSideTab == 0,
							"pointer press prepares the click while keeping the previous panel during a potential drag");
						EndGeomDrag(click);
						RegionCheck(_annotationSideTab == 3 && PanelPropHost.Visibility == Visibility.Visible,
							"pointer single click switches to properties");
						SelectPanelTab(0);
						SetCursorMode(CursorMode.Hand);
						RegionCheck(BeginHandReadingGesture(click, ContentHost.TransformToVisual(Scroller).TransformPoint(click)), "hand click begins");
						EndReadingPan(middlePressed: false, leftPressed: false);
						RegionCheck(_annotationSideTab == 3 && _selSpec == a, "hand single click switches to properties");
						SetCursorMode(CursorMode.Select);
						checks.Add("pointer and hand single click activate Properties");
					}
					else
						SelectAnnot(a);
					PropLineStyle.SelectedIndex = (int)LineStyles.RevisionCloud;
					await WaitForZoomProbeAsync(() => a.LineStyle == LineStyles.RevisionCloud &&
						PropCloudIntensityGroup.Visibility == Visibility.Visible, "select cloud style in the panel", 6);
					PropCloudIntensity.Value = strengths[column];
					RegionCheck(Math.Abs(RevisionCloudGeometry.Intensity(a.CloudIntensity) - strengths[column]) < 1E-06,
						"cloud strength accepted");
					RegionCheck((RevisionCloudGeometry.Create(a) != null) == (strengths[column] > 0),
						"cloud shape geometry follows the selected intensity");
					RegionCheck(!a.HasFillContent && PropFillGroup.Visibility == Visibility.Collapsed &&
						PropOpacityGroup.Visibility == Visibility.Collapsed, "clouds retain a hollow outline with any previous fill");
					expected.Add(a.Id, (type, strengths[column]));
				}
			}
			checks.Add("rectangle, ellipse and concave polygon at four intensities");
			var line = new AnnotSpec
			{
				Type = "line", Color = 0xFF63758A, Thickness = 1.25,
				Pts = [new(496, 540), new(754, 540)]
			};
			CommitSpec(line);
			SelectAnnot(line);
			RegionCheck(PropLineStyle.Items[(int)LineStyles.RevisionCloud] is ComboBoxItem { IsEnabled: false } &&
				PropCloudIntensityGroup.Visibility == Visibility.Collapsed, "ordinary line excludes cloudy border option");
			checks.Add("cloud style restricted to supported shapes");

			AnnotTool_Click(TglAnnotRevisionCloud, new RoutedEventArgs());
			RegionCheck(_annotTool == "cloud" && TglAnnotRevisionCloud.IsChecked == true &&
				AnnotPointerPressed((82, 514)), "start a polygon with the Revision Cloud toolbar tool");
			AnnotPointerPressed((328, 514));
			AnnotPointerPressed((310, 561));
			AnnotPointerPressed((165, 550));
			AnnotPointerPressed((108, 570));
			AnnotMultiPointFinish();
			var polygonCloud = AnnotsHere.Last();
			RegionCheck(polygonCloud.Type == "polygon" && polygonCloud.Pts.Count == 5 &&
				RevisionCloudGeometry.IsCloud(polygonCloud) && !polygonCloud.HasFillContent,
				"the default tool creates a hollow polygon cloud");
			expected.Add(polygonCloud.Id, ("polygon", RevisionCloudGeometry.Intensity(polygonCloud.CloudIntensity)));

			AnnotTool_Click(TglAnnotRevisionCloud, new RoutedEventArgs());
			AnnotPointerPressed((430, 555));
			RegionCheck(AnnotPointerPressed((440, 565), controlDown: true) && CloudRectangleActive && _polyPts.Count == 0,
				"Ctrl switches to a rectangle and discards the unfinished polygon");
			AnnotPointerMoved((705, 603));
			AnnotPointerReleased((705, 603));
			var direct = AnnotsHere.Last();
			RegionCheck(direct.Type == "rect" && direct.Pts.Count == 2 && RevisionCloudGeometry.IsCloud(direct) &&
				!direct.HasFillContent && _annotTool == null, "the Ctrl drag creates a hollow rectangular cloud");
			checks.Add("default polygon cloud and Ctrl rectangle cloud");
			direct.Color = 0xFFBC3D39;
			direct.Thickness = 1.6;
			direct.FillColor = 0;
			direct.FillStyle = FillStyles.None;
			direct.IsFillHighlight = false;
			direct.ExternalPattern = null;
			SetAnnotTool(null);
			SelectAnnot(direct);
			double original = RevisionCloudGeometry.Intensity(direct.CloudIntensity);
			double finalIntensity = original == 1.5 ? 1.4 : 1.5;
			PropCloudIntensity.Value = finalIntensity;
			RegionCheck(RevisionCloudGeometry.Intensity(direct.CloudIntensity) == finalIntensity, "edit the new cloud strength");
			await _s.Undo.UndoAsync();
			RegionCheck(RevisionCloudGeometry.Intensity(direct.CloudIntensity) == original, "undo cloud strength");
			await _s.Undo.RedoAsync();
			RegionCheck(RevisionCloudGeometry.Intensity(direct.CloudIntensity) == finalIntensity, "redo cloud strength");
			expected.Add(direct.Id, ("rect", finalIntensity));
			checks.Add("drag with the cloud tool, strength edit, undo and redo");

			RegionCheck(await SaveCurrentPdfAsync(), "save the clouds with the normal document command");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(saved), "reopen the native cloud PDF");
			var reopened = AnnotsHere.Where(RevisionCloudGeometry.IsCloud).ToList();
			RegionCheck(reopened.Count == expected.Count && reopened.All(a => expected.TryGetValue(a.Id, out var settings) &&
				a.Type == settings.Type && Math.Abs(RevisionCloudGeometry.Intensity(a.CloudIntensity) - settings.Intensity) < 1E-05),
				"all cloud annotations reopen with the same type and intensity");
			var savedCloud = reopened.Single(a => a.Id == direct.Id);
			SelectAnnot(savedCloud);
			PropCloudIntensity.Value = 1.8;
			RegionCheck(RevisionCloudGeometry.Intensity(savedCloud.CloudIntensity) == 1.8, "the reopened annotation is still editable");
			await _s.Undo.UndoAsync();
			RegionCheck(Math.Abs(RevisionCloudGeometry.Intensity(savedCloud.CloudIntensity) - finalIntensity) < 1E-05,
				"reopen edit undo preserves the saved cloud");
			await CloseSessionAsync(_s, activateAfter: true, force: true);
			checks.Add("save, reopen and edit the same native cloud annotations");

			string reset = Path.Combine(directory, "revision-cloud-style-reset.pdf");
			File.Copy(saved, reset, overwrite: true);
			RegionCheck(await OpenPdfAsync(reset), "open the incremental save fixture");
			var edited = AnnotsHere.Single(a => a.Id == direct.Id);
			SelectAnnot(edited);
			PropCloudIntensity.Value = 1.75;
			RegionCheck(RevisionCloudGeometry.Intensity(edited.CloudIntensity) == 1.75 &&
				await SaveCurrentPdfAsync(), "save an existing cloud's new intensity");
			edited = AnnotsHere.Single(a => a.Id == direct.Id);
			RegionCheck(RevisionCloudGeometry.Intensity(edited.CloudIntensity) == 1.75,
				"the updated intensity survives reloading the saved session");
			SelectAnnot(edited);
			PropLineStyle.SelectedIndex = (int)LineStyles.Solid;
			await WaitForZoomProbeAsync(() => edited.LineStyle == LineStyles.Solid, "reset the edited cloud to solid", 6);
			RegionCheck(await SaveCurrentPdfAsync(), "incrementally replace the cloud with a solid rectangle");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(reset), "reopen after changing away from a cloud");
			RegionCheck(AnnotsHere.Single(a => a.Id == direct.Id).LineStyle == LineStyles.Solid &&
				AnnotsHere.Count(RevisionCloudGeometry.IsCloud) == expected.Count - 1,
				"cloud metadata is removed and the other clouds remain editable");
			await CloseSessionAsync(_s, activateAfter: true);
			checks.Add("consecutive saves update and remove cloudy border metadata");
			var legacy = Path.Combine(directory, "revision-cloud-legacy.pdf");
			if (File.Exists(legacy))
			{
				var resaved = Path.Combine(directory, "revision-cloud-legacy-resaved.pdf");
				File.Copy(legacy, resaved, overwrite: true);
				RegionCheck(await OpenPdfAsync(resaved), "open the earlier filled revision cloud fixture");
				var old = AnnotsHere.First(a => RevisionCloudGeometry.IsCloud(a) && PdfContentOps.A(a.FillColor) > 0);
				RegionCheck(!old.HasFillContent && !old.HasOutlineOnlyCloudAppearance,
					"the old stored fill is suppressed in the canvas before saving");
				RegionCheck(await SaveCurrentPdfAsync(), "update the earlier filled appearance with an explicit save");
				using (await PdfiumGate.EnterAsync())
				{
					using var updated = new PdfDocument(resaved);
					var mark = AnnotPdfReader.Read(updated).Values.SelectMany(page => page).Single(a => a.Id == old.Id);
					RegionCheck(mark.HasOutlineOnlyCloudAppearance && !mark.HasFillContent, "read the upgraded outline back");
					var native = PdfiumNative.FPDF_CreateNewDocument();
					var page = PdfiumNative.FPDFPage_New(native, 0, 840, 620);
					try
					{
						RegionCheck(FlattenAnnotation(page, native, mark, 840, 620, 0) &&
							PdfiumNative.FPDFPage_GenerateContent(page) != 0, "flatten a previously filled cloud using its hollow appearance");
						using var target = File.Create(Path.Combine(directory, "revision-cloud-legacy-flattened.pdf"));
						RegionCheck(PdfiumSave.SaveTo(native, target).ok, "write the flattened cloud evidence");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
						PdfiumNative.FPDF_CloseDocument(native);
					}
				}
				await CloseSessionAsync(_s, activateAfter: true);
				checks.Add("old filled clouds are upgraded on save and flatten to outline-only content");
			}
			await VerifyAnnotationControlSnappingAsync(directory);
			checks.Add("edit control points with native PDF, other annotations and grid snapping, including cancel and undo");
			await VerifyProductIconAsync(directory);
			checks.Add("distinct multi-size shell icons and native small and large window icons");
			await VerifyProductIconSchemesAsync(directory);
			checks.Add("four icon schemes with live preview, persistence and association ownership checks");
			await VerifyAreaSelectionWheelAsync(directory);
			checks.Add("area color and erase wheel zoom preserves page-space selection points");
			File.WriteAllText(log, JsonSerializer.Serialize(new { passed = true, clouds = expected.Count, checks }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { passed = false, error = error.ToString(), checks }));
			Environment.Exit(1);
		}

		Point At(double x, double y) => SelectionLayer.TransformToVisual(ContentHost)
			.TransformPoint(new Point(ViewportZoomMath.PtToDip(x), ViewportZoomMath.PtToDip(y)));

		void VerifyFillPattern(AnnotSpec shape)
		{
			FillStyles expected = AnnoDefaultStore.Get(shape.Type) is { UseSavedFillPattern: true } preset &&
				Enum.TryParse(preset.FillStyle, out FillStyles pattern) ? pattern :
				shape.Type is "rect" or "polygon" ? FillStyles.Hatch : FillStyles.None;
			SetAnnotTool(null);
			SelectAnnot(shape);
			RegionCheck(shape.FillStyle == expected && PropHatch.SelectedItem is ComboBoxItem { Tag: int value } &&
				value == (int)expected, "new shape and its properties show the expected fill pattern");
		}
	}
}
