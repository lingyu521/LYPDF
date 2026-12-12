#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyTextLinesAsync(string directory, string log, string mode)
	{
		string output = Path.Combine(directory, "text-lines.pdf");
		await OpenRevuShapeProbeDocumentAsync(output);
		var checks = new List<string>();
		void Check(bool condition, string what) { RegionCheck(condition, what); checks.Add(what); }
		if (mode == "external")
		{
			await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable, "load original styles");
			var allText = _doc!.LoadedExternalAnnotations!.Where(s => s.StyledLineName is "Gas" or "Hot Water").ToArray();
			int testedType = allText.Any(s => s.Subtype == PdfiumNative.FPDF_ANNOT_POLYLINE) ? PdfiumNative.FPDF_ANNOT_POLYLINE : PdfiumNative.FPDF_ANNOT_LINE;
			var originals = allText.Where(s => s.Subtype == testedType).ToArray();
			Check(originals.Length == 2 && originals.All(s => s.TextPatternScale > 0 && s.CanEditStyledLineAppearance), "read native GAS and HW components and scale");
			foreach (var original in originals)
			{
				var current = _doc!.LoadedExternalAnnotations!.Single(s => s.Page == original.Page && s.StyledLineName == original.StyledLineName && s.Subtype == testedType);
				GoToFitPage(current.Page);
				SetExternalPointerMarkup(_doc, current);
				ShowExternalStyledLineProperties();
				RefreshPropPanel();
				string word = current.StyledLineName == "Gas" ? "GAS" : "HW";
				Check(PropTextLineLabel.Text == word && PropTextLineGroup.Visibility == Visibility.Visible, "inspect " + word);
				await CommitLabel(word + "-2");
				await RegionWaitAsync(() => _selSpec?.TextLine?.Label == word + "-2", "select customized " + word);
				var adopted = _selSpec!;
				Check(adopted.Type == (current.LineEndpoints.HasValue ? "line" : "polyline") && adopted.Pts.Count >= 2, "retain editable geometry " + word);
				await _undo.UndoAsync();
				await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Any(s => s.Index == current.Index && s.StyledLineName == current.StyledLineName) == true, "undo to the native style");
				await _undo.RedoAsync();
				await RegionWaitAsync(() => AnnotsHere.Any(a => a.Id == adopted.Id), "redo customized style");
				SelectAnnot(AnnotsHere.First(a => a.Id == adopted.Id));
				await SetSpacing(9);
				PropTextLineConnector.SelectedIndex = 1;
				Check(_selSpec.TextLine!.Dashed, "set dashed connectors " + word);
				PropThicknessBox.Text = "0.7";
				CommitThicknessBox();
				Check(Math.Abs(_selSpec.Thickness * 25.4 / 72 - 0.7) < .001, "change connector width " + word);
				string id = _selSpec.Id;
				RegionCheck(await SaveCurrentPdfAsync(), "save customized " + word);
				await CloseSessionAsync(_s, true);
				await OpenRevuShapeProbeDocumentAsync(output);
				await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations != null && _s.AnnotsByPage.Values.SelectMany(p => p).Any(a => a.Id == id), "reopen customized " + word);
				var reopened = _s.AnnotsByPage.Values.SelectMany(p => p).Single(a => a.Id == id);
				Check(reopened.TextLine is { Dashed: true } r && r.Label == word + "-2" && Math.Abs(r.SpacingPt * 25.4 / 72-9) < .001, "reopen with editable parameters " + word);
			}
		}
		else if (mode == "sarasa")
		{
			int row = 0;
			foreach (var label in new[] { "GAS", "HW", "给水" })
			{
				var y = 75 + 85 * row++;
				var mark = BuildSpec("textline", new(65, y), new(490, y))!;
				mark.Author = "LYPDF QA";
				CommitSpec(mark);
				SetCursorMode(CursorMode.Select);
				SelectAnnot(mark);
				await CommitLabel(label);
				Check(mark.TextLine?.Glyph.Family == "Sarasa Fixed SC" && mark.TextLine.Label == label, "draw bundled " + label);
			}
			Check(await SaveCurrentPdfAsync(), "save bundled font cases");
			await CloseSessionAsync(_s, true);
			await OpenRevuShapeProbeDocumentAsync(output);
			Check(AnnotsHere.Count(mark => mark.TextLine?.Glyph.Family == "Sarasa Fixed SC") == 3, "reopen bundled font cases");
		}
		else if (mode == "draw")
		{
			AnnotTool_Click(TglAnnotTextLine, new RoutedEventArgs());
			Check(_annotTool == "textline", "activate toolbar command");
			var first = BuildSpec(_annotTool, new(45, 70), new(535, 70))!;
			first.Author = "LYPDF QA";
			CommitSpec(first);
			SetCursorMode(CursorMode.Select);
			SelectAnnot(first);
			Check(first.TextLine is { Label: "TXT", Dashed: false } && PropTextLineLabel.Text == "TXT", "draw default TXT line");
			var next = BuildSpec("textline", new(45, 125), new(535, 125))!;
			next.Author = "LYPDF QA";
			CommitSpec(next);
			SelectAnnot(next);
			await CommitLabel("给水");
			await SetSpacing(15);
			PropTextLineConnector.SelectedIndex = 1;
			PropThicknessBox.Text = "0.65";
			CommitThicknessBox();
			Check(next.TextLine is { Dashed: true, Label: "给水" } && Math.Abs(next.Thickness * 25.4 / 72 - .65) < .001, "change Chinese label, spacing, dashes and line width");
			PropTextLineSpacing.Text = "0";
			await CommitTextLineFieldAsync(PropTextLineSpacing, SelectedTextLine()!.Value.Owner);
			Check(Math.Abs(next.TextLine!.SpacingPt * 25.4 / 72 - 15) < .001, "reject invalid spacing without changing the drawing");
			var poly = new AnnotSpec { Type = "polyline", Author = "LYPDF QA", Color = 0xff146c87, Thickness = 1,
				Pts = [new(540, 190), new(300, 190), new(150, 280), new(45, 280)] };
			CommitSpec(poly);
			SelectAnnot(poly);
			PropLineStyle.SelectedItem = PropLineStyle.Items.OfType<ComboBoxItem>().Single(i => i.Tag is int v && v == (int)LineStyles.TextLine);
			await CommitLabel("CHW");
			Check(poly.TextLine?.Label == "CHW", "apply text style to an existing polyline");
			await _undo.UndoAsync();
			Check(poly.TextLine?.Label == "TXT", "undo text edit");
			await _undo.RedoAsync();
			Check(poly.TextLine?.Label == "CHW", "redo text edit");
			RegionCheck(await SaveCurrentPdfAsync(), "save the new annotations");
			await CloseSessionAsync(_s, true);
			await OpenRevuShapeProbeDocumentAsync(output);
			Check(AnnotsHere.Where(s => s.TextLine != null).Select(s => s.TextLine!.Label).Order().SequenceEqual(new[] { "TXT", "CHW", "给水" }.Order()), "reopen all three editable annotations");
		}
		else
		{
			var marks = _s.AnnotsByPage.Values.SelectMany(p => p).Where(a => a.TextLine != null).ToList();
			Check(marks.Count > 0, "recognize text lines after an external save");
			foreach (var mark in marks)
			{
				int page = _s.AnnotsByPage.First(pair => pair.Value.Contains(mark)).Key;
				GoToFitPage(page);
				SelectAnnot(mark);
				Check(PropTextLineLabel.Text == mark.TextLine!.Label, "edit returned " + mark.TextLine.Label);
			}
			File.WriteAllText(Path.Combine(directory, "returned-geometry.json"), JsonSerializer.Serialize(
				marks.Select(a => new { a.Id, a.TextLine!.Label, Points = a.Pts.Select(p => new[] { p.X, p.Y }) })));
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, Checks = checks }, new JsonSerializerOptions { WriteIndented = true }));
		async Task CommitLabel(string label)
		{
			PropTextLineLabel.Text = label;
			await CommitTextLineFieldAsync(PropTextLineLabel, SelectedTextLine()!.Value.Owner);
		}
		async Task SetSpacing(double value)
		{
			PropTextLineSpacing.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
			await CommitTextLineFieldAsync(PropTextLineSpacing, SelectedTextLine()!.Value.Owner);
		}
	}
}
#endif
