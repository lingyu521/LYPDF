#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Polyline = Microsoft.UI.Xaml.Shapes.Polyline;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyImportedDashedLinesAsync(string directory, string log)
	{
		string path = Path.Combine(directory, "line-import-input.pdf");
		string progress = Path.Combine(directory, "dash-progress.txt");
		var rounds = new List<object>();
		int closedSelectionChecks = 0;
		float[][] expectedPatterns = [[4, 4], [8, 4, 4, 4], [4, 3, 16, 3], [4, 3, 2, 3], [2, 2], [3, 3]];
		foreach (int round in new[] { 1, 2 })
		{
			string result = Path.Combine(directory, $"line-dash-round-{round}.pdf");
			File.Copy(path, result);
			Trace($"open round {round}");
			await OpenRevuShapeProbeDocumentAsync(result);
			SetCursorMode(round == 1 ? CursorMode.Hand : CursorMode.Select);
			var dashed = AnnotsHere.Where(mark => Dashes(mark) != null).ToArray();
			RegionCheck(AnnotsHere.Count == 7 && dashed.Length == 6 &&
				expectedPatterns.All(pattern => dashed.Count(mark => pattern.SequenceEqual(Dashes(mark)!)) == 1),
				"recover the solid line and all six exact original patterns");
			uint color = round == 1 ? 0xff0000ffu : 0xff00ff00u;
			double widthMm = round == 1 ? .5 : 1;
			var expected = new List<(AnnotSpec Mark, PdfPoint First, PdfPoint Second, float[] Pattern)>();
			foreach (var line in dashed)
			{
				Trace($"select {round}: {expected.Count + 1}");
				var start = line.Pts[0];
				var end = line.Pts[1];
				var pattern = Dashes(line)!;
				if (round == 1)
				{
					var midpoint = ToDip(new PdfPoint((start.X + end.X) / 2, (start.Y + end.Y) / 2));
					var scroll = ContentHost.TransformToVisual(Scroller).TransformPoint(midpoint);
					RegionCheck(BeginHandReadingGesture(midpoint, scroll) && EndReadingPan(false, false, scroll) &&
						_selSpec == line, "select the imported dash through the Hand tool");
				}
				else
					SelectAnnot(line);
				RegionCheck(_importedLineStyleItem != null && ReferenceEquals(PropLineStyle.SelectedItem, _importedLineStyleItem),
					"show the inherited pattern independently of the preset entries");
				string lengths = string.Join(" / ", pattern.Select(length => length.ToString("0.###", CultureInfo.CurrentCulture)));
				CheckClosedStyleLabel(UiText.LF($"PDF 原始节距（{lengths} pt）"));
				closedSelectionChecks++;
				await RegionWaitAsync(() => RenderedHighlightBands(line.Id).Any(band => band.StrokeDashArray?.Count == pattern.Length),
					"render the imported dash array using physical units");
				var to = end.Offset(round == 1 ? -14 : -9, round == 1 ? -3 : 4);
				Trace("drag");
				RegionCheck(TryBeginGeomDrag(ToDip(end)) && _geomVertex == 1 && UpdateGeomDrag(ToDip(to)),
					"drag the editable line endpoint");
				EndGeomDrag(ToDip(to));
				Trace("change color");
				PropLineColor.SelectedItem = PropLineColor.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, color));
				Trace("change width");
				PropThickness.Value = NearestThicknessPreset(widthMm);
				RegionCheck(Near(line.Pts[0], start) && Near(line.Pts[1], to) && line.Color == color &&
					Math.Abs(line.Thickness - widthMm / 25.4 * 72) < .006 &&
					pattern.SequenceEqual(Dashes(line)!), "edit geometry and appearance without substituting a preset");
				await RegionWaitAsync(() => RenderedHighlightBands(line.Id).Any(band =>
					band.StrokeDashArray?.Count == pattern.Length &&
					Math.Abs(band.StrokeThickness - ViewportZoomMath.PtToDip(line.Thickness)) < .005 &&
					band.StrokeDashArray.Select(length => length * band.StrokeThickness * .75)
						.Zip(pattern).All(pair => Math.Abs(pair.First - pair.Second) < .001)),
					"retain the original dash spacing after changing line width");
				expected.Add((line, start, to, pattern));
			}
			SelectAnnot(AnnotsHere.Single(mark => mark.LineStyle == LineStyles.Solid));
			CheckClosedStyleLabel(LineName(LineStyles.Solid));
			closedSelectionChecks++;
			SelectAnnot(dashed[0]);
			string first = string.Join(" / ", Dashes(dashed[0])!.Select(length => length.ToString("0.###", CultureInfo.CurrentCulture)));
			CheckClosedStyleLabel(UiText.LF($"PDF 原始节距（{first} pt）"));
			closedSelectionChecks++;
			Trace("save");
			RegionCheck(await SaveCurrentPdfAsync(), "save the six edited dashed lines");
			using (await PdfiumGate.EnterAsync())
			{
				using var reopened = new PdfDocument(result);
				var marks = AnnotPdfReader.Read(reopened)[0];
				RegionCheck(marks.Count == 7 && reopened.ReadExternalAnnotations().Count == 9, "reopen without losing an annotation");
				foreach (var item in expected)
				{
					var line = marks.Single(mark => mark.Id == item.Mark.Id);
					RegionCheck(Near(line.Pts[0], item.First) && Near(line.Pts[1], item.Second) && line.Color == color &&
						Math.Abs(line.Thickness - widthMm / 25.4 * 72) < .006 && item.Pattern.SequenceEqual(Dashes(line)!),
						"reopen with original dash array and edited geometry, width and color");
				}
			}
			rounds.Add(new { Round = round, File = result, EditableDashes = dashed.Length, ComplexExternal = 9 });
			path = result;
		}

		var presetTest = AnnotsHere.First(mark => Dashes(mark) is [4, 4]);
		Trace("change preset");
		SelectAnnot(presetTest);
		await RegionWaitAsync(() => RenderedHighlightBands(presetTest.Id).OfType<Polyline>()
			.Any(stroke => MatchesLineProbeDashes(stroke, [4, 4])), "draw the original spacing on the page");
		int inheritedThumbnail = _thumbAnnotationSignature;
		PropLineStyle.SelectedItem = PropLineStyle.Items.OfType<ComboBoxItem>()
			.Single(item => Equals(item.Tag, (int)presetTest.LineStyle));
		RegionCheck(Dashes(presetTest) == null, "explicitly selecting the named preset replaces the inherited spacing");
		await RegionWaitAsync(() => inheritedThumbnail != _thumbAnnotationSignature &&
			RenderedHighlightBands(presetTest.Id).OfType<Polyline>().Any(stroke => MatchesLineProbeDashes(stroke, [6, 4])),
			"switching to the preset of the same name redraws the line and invalidates the page thumbnail");
		await _undo.UndoAsync();
		RegionCheck(Dashes(presetTest) is [4, 4], "undo restores the identical inherited spacing");
		await _undo.RedoAsync();
		RegionCheck(Dashes(presetTest) == null, "redo restores the chosen preset");
		await _undo.UndoAsync();
		string presetFile = Path.Combine(directory, "line-dash-presets.pdf");
		File.Copy(path, presetFile);
		await OpenRevuShapeProbeDocumentAsync(presetFile);
		var presets = await VerifyImportedLinePresetsAsync(AnnotsHere.Single(mark => mark.Id == presetTest.Id), presetFile, Trace);
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, File = path, Rounds = rounds, PresetUndoRedo = true, Presets = presets, ClosedSelectionChecks = closedSelectionChecks }));

		void Trace(string entry) => File.AppendAllText(progress, entry + Environment.NewLine);
		static float[]? Dashes(AnnotSpec mark) => mark.ImportedPolylineStroke?.ActiveDashes(mark.LineStyle);
		static bool Near(PdfPoint a, PdfPoint b) => MeasurementGeometry.Distance(a, b) < .015;
	}

	private void CheckClosedStyleLabel(string expected)
	{
		PropLineStyle.ApplyTemplate();
		RootGrid.UpdateLayout();
		RegionCheck(!PropLineStyle.IsDropDownOpen && Equals(PropLineStyle.SelectionBoxItem, expected),
			$"closed line-style selector should display {expected}, displayed {PropLineStyle.SelectionBoxItem}");
	}

	private static bool MatchesLineProbeDashes(Polyline polyline, float[] spacing) =>
		(polyline.StrokeDashArray?.Count ?? 0) == spacing.Length &&
		(spacing.Length == 0 || polyline.StrokeDashArray.Select(value => value * polyline.StrokeThickness * .75)
			.Zip(spacing).All(pair => Math.Abs(pair.First - pair.Second) < .001));

	private async Task<IReadOnlyList<object>> VerifyImportedLinePresetsAsync(AnnotSpec line, string path, Action<string> trace)
	{
		var presets = new (LineStyles Style, float[] Spacing)[]
		{
			(LineStyles.Solid, []), (LineStyles.Dash, [6, 4]), (LineStyles.DashDot, [8, 3, 2, 3]),
			(LineStyles.LongDashDot, [12, 4, 2, 4]), (LineStyles.LongDashDotDot, [14, 4, 2, 4, 2, 4]),
			(LineStyles.Wavy, [])
		};
		var proof = new List<object>();
		var appearances = new HashSet<string>();
		var id = line.Id;
		SelectAnnot(line);
		PropLineStyle.StartBringIntoView();
		await RegionWaitAsync(() => PageImage.Source is BitmapSource, "render the source page before comparing presets");
		var comboPeer = new ComboBoxAutomationPeer(PropLineStyle);
		var popup = (IExpandCollapseProvider)comboPeer.GetPattern(PatternInterface.ExpandCollapse);
		foreach (var (style, spacing) in presets)
		{
			trace($"choose {style} without reselecting or saving");
			var option = PropLineStyle.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, (int)style));
			popup.Expand();
			await Task.Delay(60);
			RegionCheck(PropLineStyle.IsDropDownOpen, "open the dropdown through UI Automation");
			var itemPeer = new ComboBoxItemDataAutomationPeer(option, comboPeer);
			((ISelectionItemProvider)itemPeer.GetPattern(PatternInterface.SelectionItem)).Select();
			if (PropLineStyle.IsDropDownOpen)
				popup.Collapse();
			await RegionWaitAsync(() => _selSpec == line && line.LineStyle == style &&
				RenderedHighlightBands(id).OfType<Polyline>().Any(polyline => MatchesLineProbeDashes(polyline, spacing) &&
					(style != LineStyles.Wavy || polyline.Points.Count > 2)), $"apply {style} directly to the still-selected line");
			CheckClosedStyleLabel(LineName(style));
		}
		foreach (var (style, spacing) in presets)
		{
			trace($"switch {style}");
			SelectAnnot(line);
			PropLineStyle.StartBringIntoView();
			var option = PropLineStyle.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, (int)style));
			PropLineStyle.IsDropDownOpen = true;
			await Task.Delay(60);
			RegionCheck(PropLineStyle.IsDropDownOpen, "open the line style selector");
			PropLineStyle.SelectedItem = option;
			PropLineStyle.IsDropDownOpen = false;
			trace($"selected {PropLineStyle.SelectedIndex}, model {line.LineStyle}, active {_selSpec == line}");
			await RegionWaitAsync(() => line.LineStyle == style && ReferenceEquals(PropLineStyle.SelectedItem, option) &&
				RenderedHighlightBands(id).OfType<Polyline>().Any(polyline =>
					MatchesLineProbeDashes(polyline, spacing) &&
					(style != LineStyles.Wavy || polyline.Points.Count > 2)), $"render the selected {style} preset");
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			var bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(ContentHost);
			var pixels = (await bitmap.GetPixelsAsync()).ToArray();
			var start = ToDip(line.Pts[0]);
			var end = ToDip(line.Pts[1]);
			var xScale = bitmap.PixelWidth / ContentHost.ActualWidth;
			var yScale = bitmap.PixelHeight / ContentHost.ActualHeight;
			var left = Math.Max(0, (int)((Math.Min(start.X, end.X) + Math.Abs(start.X - end.X) * .2) * xScale));
			var right = Math.Min(bitmap.PixelWidth, (int)((Math.Max(start.X, end.X) - Math.Abs(start.X - end.X) * .2) * xScale));
			var top = Math.Max(0, (int)((Math.Min(start.Y, end.Y) - 8) * yScale));
			var bottom = Math.Min(bitmap.PixelHeight, (int)Math.Ceiling((Math.Max(start.Y, end.Y) + 8) * yScale));
			RegionCheck(right > left && bottom > top && pixels.Length == bitmap.PixelWidth * bitmap.PixelHeight * 4,
				"locate the interior of the edited line in the composited view");
			using var crop = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			for (int y = top; y < bottom; y++)
				crop.AppendData(pixels.AsSpan((y * bitmap.PixelWidth + left) * 4, (right - left) * 4));
			var hash = Convert.ToHexString(crop.GetHashAndReset());
			RegionCheck(appearances.Add(hash), $"the composited reading surface shows a distinct line for {style}");
			RegionCheck(await SaveCurrentPdfAsync(), $"save the {style} preset");
			using (await PdfiumGate.EnterAsync())
			{
				using var reopened = new PdfDocument(path);
				var edited = AnnotPdfReader.Read(reopened)[0].Single(mark => mark.Id == id);
				RegionCheck(edited.LineStyle == style && edited.ImportedPolylineStroke == null, $"reopen with the chosen {style} preset");
			}
			string snapshot = Path.Combine(Path.GetDirectoryName(path)!, $"preset-{style}.pdf");
			File.Copy(path, snapshot);
			proof.Add(new { Style = style.ToString(), SpacingPt = spacing, CanvasSHA256 = hash, Pdf = snapshot });
		}
		line.Locked = true;
		SelectAnnot(line);
		RegionCheck(!PropLineStyle.IsEnabled, "the line style selector shows when an annotation is locked");
		line.Locked = false;
		RefreshPropPanel();
		RegionCheck(PropLineStyle.IsEnabled, "unlocking restores the line style selector");
		return proof;
	}

	private async Task VerifyImportedPlainLineAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "line-import-input.pdf");
		string edited = Path.Combine(directory, "line-import-edited.pdf");
		File.Copy(input, edited);
		await OpenRevuShapeProbeDocumentAsync(edited);
		SetCursorMode(CursorMode.Hand);

		var imported = AnnotsHere.Single();
		RegionCheck(imported is { Type: "line", LineStyle: LineStyles.Solid, Locked: false } && imported.Pts.Count == 2,
			"only the ordinary solid line is editable");
		string id = imported.Id;
		var original = imported.Pts.ToArray();
		uint oldColor = imported.Color;
		double oldWidth = imported.Thickness;
		var mid = ToDip(new PdfPoint((original[0].X + original[1].X) / 2, (original[0].Y + original[1].Y) / 2));
		var scrollerPoint = ContentHost.TransformToVisual(Scroller).TransformPoint(mid);
		RegionCheck(BeginHandReadingGesture(mid, scrollerPoint) && EndReadingPan(false, false, scrollerPoint) &&
			_selSpec == imported, "select the imported line in hand mode");
		RegionCheck(HitTestVertex(ToDip(original[0])) == 0 && HitTestVertex(ToDip(original[1])) == 1,
			"both endpoints are selectable");
		var end = ToDip(original[1]);
		var destination = original[1].Offset(-18, -12);
		RegionCheck(TryBeginGeomDrag(end) && _geomDrag == GeomDrag.Vertex && _geomVertex == 1 &&
			UpdateGeomDrag(ToDip(destination)), "drag the second endpoint normally");
		EndGeomDrag(ToDip(destination));
		RegionCheck(imported.Pts[0].Equals(original[0]) && Near(imported.Pts[1], destination),
			"the selected endpoint moves while the first remains fixed");
		await _undo.UndoAsync();
		RegionCheck(imported.Pts.SequenceEqual(original), "undo the imported line drag");
		await _undo.RedoAsync();
		RegionCheck(Near(imported.Pts[1], destination), "redo the imported line drag");

		SelectAnnot(imported);
		const uint blue = 0xff0000ff;
		PropLineColor.SelectedItem = PropLineColor.Items.OfType<ComboBoxItem>()
			.First(item => Equals(item.Tag, blue));
		PropThicknessBox.Text = "1.0";
		CommitThicknessBox();
		double width = 72 / 25.4;
		RegionCheck(oldColor != blue && Math.Abs(oldWidth - width) > .01 &&
			imported.Color == blue && Math.Abs(imported.Thickness - width) < .005,
			"change the real color and line width controls");
		RegionCheck(await SaveCurrentPdfAsync(), "save without rewriting the complex objects");
		await VerifySavedAsync(edited, LineStyles.Solid);

		string restyled = Path.Combine(directory, "line-import-restyled.pdf");
		File.Copy(edited, restyled);
		await OpenRevuShapeProbeDocumentAsync(restyled);
		var line = AnnotsHere.Single(item => item.Id == id);
		SelectAnnot(line);
		PropLineStyle.SelectedItem = PropLineStyle.Items.OfType<ComboBoxItem>()
			.Single(item => Equals(item.Tag, (int)LineStyles.Dash));
		RegionCheck(line.LineStyle == LineStyles.Dash && await SaveCurrentPdfAsync(),
			"change the imported solid line to a standard dashed line");
		await VerifySavedAsync(restyled, LineStyles.Dash);
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = edited, Restyled = restyled, Id = id,
			Original = original, End = destination, WidthPt = width, Color = blue,
			ReadBack = true, HandSelection = true, UndoRedo = true, External = 9
		}));

		async Task VerifySavedAsync(string path, LineStyles style)
		{
			using var gate = await PdfiumGate.EnterAsync();
			using var pdf = new PdfDocument(path);
			var marks = AnnotPdfReader.Read(pdf)[0];
			var mark = marks.Single();
			RegionCheck(mark.Id == id && mark.LineStyle == style && mark.Color == blue &&
				Math.Abs(mark.Thickness - width) < .005 && Near(mark.Pts[0], original[0]) &&
				Near(mark.Pts[1], destination) && pdf.ReadExternalAnnotations().Count == 9,
				"reopen the saved line and all nine original external annotations");
		}

		static bool Near(PdfPoint a, PdfPoint b) => MeasurementGeometry.Distance(a, b) < .015;
	}
}
#endif
