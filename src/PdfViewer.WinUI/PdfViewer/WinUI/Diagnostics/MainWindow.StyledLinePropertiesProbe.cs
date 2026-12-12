#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyStyledLinePropertiesAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "styled-properties-input.pdf");
		string output = Path.Combine(directory, "styled-properties-edited.pdf");
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(input));
		File.Copy(input, output, overwrite: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable,
			"load the styled annotation inventory");
		int subtype = Environment.GetEnvironmentVariable("LYPDF_STYLED_LINE_PROPERTIES_PROBE") == "polyline"
			? PdfiumNative.FPDF_ANNOT_POLYLINE : PdfiumNative.FPDF_ANNOT_LINE;
		var original = _doc!.LoadedExternalAnnotations!.ToArray();
		var styled = original.Where(item => item.IsStyledLine && item.Subtype == subtype).ToArray();
		RegionCheck(styled.Length == 9 && styled.All(item => item.CanEditStyledLineAppearance),
			"all nine complex styles expose appearance editing");

		const double targetWidth = 1.75;
		const uint targetRgb = 0x00FF00;
		var finished = new List<ExternalPdfAnnotation>();
		foreach (var item in styled)
		{
			GoToFitPage(item.Page);
			await RegionWaitAsync(() => _page == item.Page && AnnotationOrderAvailable, "activate markup page");
			var document = _doc!;
			var live = document.LoadedExternalAnnotations!.Single(mark => mark.Index == item.Index && mark.Page == item.Page);
			if (finished.Count == 0)
			{
				var row = AnnoListPanel.Items.OfType<AnnoRow>().FirstOrDefault(candidate =>
					candidate.External?.Index == live.Index && candidate.Page == live.Page);
				RegionCheck(row != null && SelectStyledLineFromAnnotationList([row!]), "open properties from the annotation list");
			}
			else
			{
				SetCursorMode(finished.Count % 2 == 0 ? CursorMode.Select : CursorMode.Hand);
				SetExternalPointerMarkup(document, live);
				ShowExternalStyledLineProperties();
			}
			await RegionWaitAsync(() => _annotationSideTab == 3 && PropStyledLineGroup.Visibility == Visibility.Visible &&
				PropStyledLineName.Text == live.StyledLineName && !PropStyledLineWidth.IsReadOnly &&
				PropStyledLineColor.IsEnabled && PanelDisplays(live.LineWidth, live.StrokeColor),
				$"display actual name, width and color for {live.StyledLineName}");

			PropStyledLineWidth.Text = "101";
			await CommitStyledLineWidthAsync(CurrentStyledLinePropertyTarget());
			RegionCheck(ReferenceEquals(_doc, document) && PanelDisplays(live.LineWidth, live.StrokeColor),
				"reject out-of-range width without changing the PDF");
			var green = PropStyledLineColor.Items.OfType<ComboBoxItem>()
				.First(choice => choice.Tag is uint color && (color & 0xFFFFFF) == targetRgb);
			PropStyledLineWidth.Text = "1.75 pt";
			Task widthCommit = CommitStyledLineWidthAsync(CurrentStyledLinePropertyTarget());
			if (finished.Count == 0)
			{
				PropStyledLineColor.SelectedItem = green;
				await widthCommit;
			}
			else
			{
				await widthCommit;
				await CheckSelectionAsync(targetWidth, live.StrokeColor, "apply width");
				PropStyledLineColor.SelectedItem = green;
			}
			await CheckSelectionAsync(targetWidth, targetRgb, "apply palette color");
			await _undo.UndoAsync();
			await CheckSelectionAsync(targetWidth, live.StrokeColor, "undo color");
			await _undo.UndoAsync();
			await CheckSelectionAsync(live.LineWidth, live.StrokeColor, "undo width");
			await _undo.RedoAsync();
			await CheckSelectionAsync(targetWidth, live.StrokeColor, "redo width");
			await _undo.RedoAsync();
			await CheckSelectionAsync(targetWidth, targetRgb, "redo color");
			if (finished.Count == 0)
			{
				var next = styled[1];
				var nextRow = AnnoListPanel.Items.OfType<AnnoRow>().Single(row =>
					row.External?.Page == next.Page && row.External.Index == next.Index);
				PropStyledLineWidth.Text = "1.625 pt";
				Task edit = CommitStyledLineWidthAsync(CurrentStyledLinePropertyTarget());
				RegionCheck(SelectStyledLineFromAnnotationList([nextRow]), "select the next row while the width update is in flight");
				await edit;
				await RegionWaitAsync(() => ExternalPointerMarkup?.Index == next.Index &&
					PropStyledLineName.Text == next.StyledLineName &&
					_doc?.LoadedExternalAnnotations?.Any(mark => mark.Index == live.Index && mark.Page == live.Page &&
						FieldsMatch(mark, 1.625, targetRgb)) == true && AnnotationOrderAvailable,
					"keep the latest list selection when the first edit completes");
				await _undo.UndoAsync();
				await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Any(mark =>
					mark.Index == live.Index && mark.Page == live.Page && FieldsMatch(mark, targetWidth, targetRgb)) == true &&
					AnnotationOrderAvailable, "restore the first line width");
				SetExternalPointerMarkup(_doc!, _doc!.LoadedExternalAnnotations!.Single(mark =>
					mark.Index == live.Index && mark.Page == live.Page));
				await CheckSelectionAsync(targetWidth, targetRgb, "check the original selection after undo");
			}
			finished.Add(ExternalPointerMarkup!);

			Task CheckSelectionAsync(double? width, uint? color, string phase) => RegionWaitAsync(() =>
				ExternalPointerMarkup is { } selected && selected.Page == live.Page && selected.Index == live.Index &&
				selected.IsStyledLine && selected.StyledLineName == live.StyledLineName &&
				selected.CanEditStyledLineAppearance && FieldsMatch(selected, width, color) &&
				PanelDisplays(width, color) && AnnotationOrderAvailable, $"{phase} {live.StyledLineName}");
		}

		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))), "keep the input byte-identical until save");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && AnnotationOrderAvailable, "ready to save appearance changes");
		RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "save changes from the property panel");
		await CloseSessionAsync(_s, activateAfter: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length, "reopen the property output");
		foreach (var item in finished)
		{
			var reopened = _doc!.LoadedExternalAnnotations!.Single(mark => mark.Page == item.Page && mark.Index == item.Index);
			RegionCheck(reopened.StyledLineName == item.StyledLineName && reopened.CanEditStyledLineAppearance &&
				FieldsMatch(reopened, targetWidth, targetRgb), $"reopen editable {item.StyledLineName}");
		}
		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(input))), "leave the source file unchanged");
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = output, OriginalSHA256 = Convert.ToHexString(originalHash),
			NativeInventory = original.Length, Width = targetWidth, Rgb = "#00FF00",
			Cases = finished.Select(item => new { item.Page, item.Index, item.StyledLineName }),
			PropertyPanel = true, InvalidWidth = true, RapidWidthThenColor = true, RapidListSelection = true,
			UndoRedo = true, SaveAndReopen = true
		}, new JsonSerializerOptions { WriteIndented = true }));
	}

	private bool PanelDisplays(double? width, uint? stroke) =>
		double.TryParse(PropStyledLineWidth.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double shown) &&
		width.HasValue && Math.Abs(width.Value - shown) < 0.0001 &&
		PropStyledLineColor.SelectedItem is ComboBoxItem { Tag: uint color } && (color & 0xFFFFFF) == (stroke & 0xFFFFFF);

	private static bool FieldsMatch(ExternalPdfAnnotation annotation, double? width, uint? color) =>
		annotation.LineWidth is double actual && width.HasValue && Math.Abs(actual - width.Value) < 0.0001 &&
		(annotation.StrokeColor & 0xFFFFFF) == (color & 0xFFFFFF);
}
#endif
