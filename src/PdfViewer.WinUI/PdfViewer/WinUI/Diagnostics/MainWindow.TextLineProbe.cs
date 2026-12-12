#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyTextLinesAsync(string directory, string log, string mode)
	{
		string output = Path.Combine(directory, "text-lines.pdf");
		await OpenRevuShapeProbeDocumentAsync(output);
		var checks = new List<string>();
		void Check(bool condition, string what) { RegionCheck(condition, what); checks.Add(what); }
		Check(VerifyAnnotationToolLabels(), "annotation toolbox, menu and panel labels");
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
		else if (mode == "points")
		{
			Check(_doc!.PageCount == 2 && AnnotsHere.Count == 0, "two blank pages");
			MenuSnapContent.IsChecked = false;
			_gridSnapEnabled = _orthoEnabled = false;
			SetAnnotTool("line");
			AnnotPointerPressed((60, 90));
			AnnotPointerMoved((400, 170));
			AnnotPointerReleased((400, 170));
			RefreshMultiPointPreview();
			Check(_polyPts.Single().Equals(new PdfPoint(60, 90)) && !_annotDragging && AnnotsHere.Count == 0,
				"releasing a drag cannot commit a line");
			AnnotPointerPressed((60, 90));
			AnnotMultiPointFinish();
			Check(_polyPts.Count == 1 && AnnotsHere.Count == 0 && TxtStatus.Text == LineDrawingPrompt(),
				"duplicate click and premature finish keep only the start");
			Check(TryUndoAnnotationDraft() && _polyPts.Count == 0 && _annotTool == "line", "undo only the picked start");
			AnnotPointerPressed((65, 100));
			AnnotPointerMoved((300, 200));
			FinishDrawingAndSelect();
			Check(_annotTool == null && !_multiPointPreviewPending && _multiPointPreview == null && AnnotsHere.Count == 0,
				"cancel removes the pending preview");
			SetAnnotTool("line");
			AnnotPointerPressed((65, 100));
			SetAnnotTool("polyline");
			Check(_polyPts.Count == 0 && _annotTool == "polyline", "changing tools discards the line start");
			SetAnnotTool("line");
			AnnotPointerPressed((65, 100));
			GoToFitPage(1);
			Check(_page == 1 && _polyPts.Count == 0 && AnnotsHere.Count == 0, "changing pages clears the line draft");
			GoToFitPage(0);
			foreach (double zoom in new[] { .15, 1, 4.5, 16 })
			{
				_zoom = zoom;
				ApplyGeometry();
				SetAnnotTool("line");
				AnnotPointerPressed((75, 180));
				AnnotPointerReleased((75, 180));
				AnnotPointerPressed((75 + 1 / DrawingPixelsPerPoint, 180));
				Check(_polyPts.Count == 1 && AnnotsHere.Count == 0, "ignore a one-pixel jitter at " + zoom);
				AnnotPointerPressed((75 + 2.5 / DrawingPixelsPerPoint, 180));
				Check(AnnotsHere is [{ Type: "line", Pts.Count: 2 }] && _annotTool == null, "accept a short span at " + zoom);
				await _undo.UndoAsync();
			}
			_zoom = 1;
			ApplyGeometry();
			_contentSnap = new ContentSnapIndex([new ContentSnapIndex.Segment(new(85, 125), new(415, 125))]);
			_contentSnapKey = (_doc, _page, _doc.ContentVersion);
			MenuSnapContent.IsChecked = true;
			await ChooseLineStyle(TglAnnotLine, LineStyles.Dash);
			AnnotPointerPressed((85.1, 125.1));
			AnnotPointerReleased((85.1, 125.1));
			AnnotPointerMoved((415.1, 125.1));
			RefreshMultiPointPreview();
			Check(_polyPts.Single().Equals(new PdfPoint(85, 125)) && _polyHover.Equals(new PdfPoint(415, 125)) &&
				_multiPointPreview!.Children.OfType<Microsoft.UI.Xaml.Shapes.Polyline>().Any(x => x.StrokeDashArray?.Count > 0),
				"both endpoints snap and the line style is visible while hovering");
			AnnotPointerPressed((415.1, 125.1));
			Check(AnnotsHere.Count == 1 && _selSpec == AnnotsHere[0] && _selSpec.LineStyle == LineStyles.Dash &&
				_selSpec.Pts.SequenceEqual(new PdfPoint[] { new(85, 125), new(415, 125) }), "commit exactly the snapped endpoints");
			Check(GetHandlePoints(_selSpec!).Length > 0 || HasAnnotationVertexHandles(_selSpec!), "straight line keeps editing controls");
			MenuSnapContent.IsChecked = false;
			Scroller.Focus(FocusState.Programmatic);
			Check(TryHandleAnnotationDrawingEnter() && _annotTool == "line" && _drawingLineStyle == LineStyles.Dash,
				"Enter repeats the two-point command with its style");
			AnnotPointerPressed((75, 260));
			var diagonal = AssistDrawingPoint(new(200, 385.5), shift: true);
			Check(Math.Abs(diagonal.X - 75 - (diagonal.Y - 260)) < .001, "Shift uses the picked start");
			_orthoEnabled = true;
			AnnotPointerMoved((420, 281));
			RefreshMultiPointPreview();
			Check(_polyHover.Equals(new PdfPoint(420, 260)), "orthogonal preview");
			AnnotPointerMoved((330, 300));
			AnnotPointerPressed((450, 289));
			_orthoEnabled = false;
			Check(AnnotsHere.Count == 2 && AnnotsHere[^1].Pts[1].Equals(new PdfPoint(450, 260)) &&
				!_multiPointPreviewPending, "commit the click position even with a queued hover");
			await _undo.UndoAsync();
			Check(AnnotsHere.Count == 1, "undo one complete line");
			await _undo.RedoAsync();
			Check(AnnotsHere.Count == 2, "redo one complete line");
			Check(await SaveCurrentPdfAsync(), "save two straight lines");
			await CloseSessionAsync(_s, true);
			await OpenRevuShapeProbeDocumentAsync(output);
			Check(AnnotsHere.Count == 2 && AnnotsHere.All(mark => mark is { Type: "line", Pts.Count: 2, LineStyle: LineStyles.Dash }),
				"reopen both as editable two-point lines");
		}
		else if (mode == "sarasa")
		{
			int row = 0;
			foreach (var label in new[] { "GAS", "HW", "给水" })
			{
				var y = 75 + 85 * row++;
				await ChooseLineStyle(TglAnnotLine, LineStyles.TextLine);
				AnnotPointerPressed((65, y));
				AnnotPointerReleased((65, y));
				AnnotPointerMoved((490, y));
				AnnotPointerPressed((490, y));
				var mark = _selSpec!;
				mark.Author = "LYPDF QA";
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
			Check(!AnnotationMenu.Items.OfType<MenuFlyoutItem>().Any(i => i.Text == LineName(LineStyles.TextLine)),
				"text style is not a standalone annotation command");
			await ChooseLineStyle(TglAnnotLine, LineStyles.TextLine);
			Check(_annotTool == "line" && TglAnnotLine.IsChecked == true, "activate line with text style");
			AnnotPointerPressed((45, 70));
			AnnotPointerReleased((45, 70));
			AnnotPointerMoved((535, 70));
			RefreshMultiPointPreview();
			Check(AnnotsHere.Count == 0 && _multiPointPreview?.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(p => p.Fill != null) == true,
				"preview text after releasing the start point");
			await ChooseLineStyle(TglAnnotLine, LineStyles.Solid);
			await ChooseLineStyle(TglAnnotLine, LineStyles.TextLine);
			Check(_polyPts.Single().Equals(new PdfPoint(45, 70)), "changing the line style preserves its start");
			AnnotPointerPressed((535, 70));
			var first = _selSpec!;
			Check(first is { Type: "line", Pts.Count: 2 } && _annotTool == null && _multiPointPreview == null && AnnotsHere.Count == 1,
				"second click commits a single selected line");
			first.Author = "LYPDF QA";
			Check(first.TextLine is { Label: "TXT", Dashed: false } && PropTextLineLabel.Text == "TXT", "draw default TXT line");
			AnnotTool_Click(TglAnnotLine, new RoutedEventArgs());
			Check(_annotTool == "line" && _drawingLineStyle == null, "normal click restores the saved line preset");
			await ChooseLineStyle(TglAnnotLine, LineStyles.Solid);
			Check(first.TextLine?.Label == "TXT", "a new drawing choice leaves the selected line unchanged");
			AnnotPointerPressed((45, 125));
			AnnotPointerReleased((45, 125));
			AnnotPointerMoved((535, 125));
			AnnotPointerPressed((535, 125));
			var next = _selSpec!;
			Check(next.LineStyle == LineStyles.Solid && next.TextLine == null && next.Type == "line" && AnnotsHere.Count == 2,
				"draw an ordinary line");
			next.Author = "LYPDF QA";
			SetSelectedStyle(LineStyles.TextLine);
			Check(next.TextLine?.Label == "TXT", "apply text style to an existing line");
			await CommitLabel("给水");
			await SetSpacing(15);
			PropTextLineConnector.SelectedIndex = 1;
			PropThicknessBox.Text = "0.65";
			CommitThicknessBox();
			Check(next.TextLine is { Dashed: true, Label: "给水" } && Math.Abs(next.Thickness * 25.4 / 72 - .65) < .001, "change Chinese label, spacing, dashes and line width");
			PropTextLineSpacing.Text = "0";
			await CommitTextLineFieldAsync(PropTextLineSpacing, SelectedTextLine()!.Value.Owner);
			Check(Math.Abs(next.TextLine!.SpacingPt * 25.4 / 72 - 15) < .001, "reject invalid spacing without changing the drawing");
			await ChooseLineStyle(TglAnnotPolyline, LineStyles.Solid);
			AnnotPointerPressed((540, 190));
			AnnotPointerPressed((300, 190));
			await ChooseLineStyle(TglAnnotPolyline, LineStyles.TextLine);
			Check(_polyPts.Count == 2 && next.TextLine?.Label == "给水", "changing the draft style keeps vertices and existing edits");
			Check(_multiPointPreview?.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(p => p.Fill != null) == true,
				"preview text on an unfinished polyline");
			AnnotPointerPressed((150, 280));
			AnnotPointerPressed((45, 280));
			AnnotMultiPointFinish();
			var poly = _selSpec!;
			Check(poly is { Type: "polyline", TextLine.Label: "TXT" } && poly.Pts.Count == 4, "finish a polyline with text style");
			poly.Author = "LYPDF QA";
			SetSelectedStyle(LineStyles.Solid);
			Check(poly.LineStyle == LineStyles.Solid && poly.TextLine == null, "clear text style from a polyline");
			SetSelectedStyle(LineStyles.TextLine);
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
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, Language = UiText.CurrentLanguage, Checks = checks }, new JsonSerializerOptions { WriteIndented = true }));
		async Task ChooseLineStyle(ToggleButton button, LineStyles style)
		{
			var menu = (MenuFlyout)button.ContextFlyout;
			var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Tag is int value && value == (int)style);
			var peer = new MenuFlyoutItemAutomationPeer(item);
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _annotTool == (string)button.Tag && _drawingLineStyle == style, "choose " + style + " for " + button.Tag);
		}
		void SetSelectedStyle(LineStyles style) =>
			PropLineStyle.SelectedItem = PropLineStyle.Items.OfType<ComboBoxItem>().Single(i => i.Tag is int value && value == (int)style);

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
