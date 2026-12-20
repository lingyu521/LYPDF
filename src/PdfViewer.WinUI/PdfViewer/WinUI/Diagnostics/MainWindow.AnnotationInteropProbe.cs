#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Services.App;
using PdfViewer.Services.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record InteropCase(int Page, string Id, string Key, string Title, string Marker, double[] Box);
	private const string InteropAuthor = "工程复核 QA";

	// Use a disposable copy of a PDF with a native, editable FreeText callout.
	private async Task VerifyEditableMarkupAsync(string directory, string log)
	{
		string pdf = Path.Combine(directory, "adopted.pdf");
		File.Copy(Path.Combine(directory, "markup-source.pdf"), pdf);
		RegionCheck(await OpenPdfAsync(pdf), "open the external markup fixture");
		SetContinuousReading(false);
		GoToFitPage(0);
		await RegionWaitAsync(() => Scroller.ActualWidth > 100 && _s.BookmarkReadOperations == 0, "prepare external markup selection");
		ExternalPdfAnnotation item;
		using (await PdfiumGate.EnterAsync())
		{
			var native = _doc.ReadExternalAnnotationsOnPage(0);
			RegionCheck(!native.Any(a => a.CanAdopt && (a.IsLocked || a.IsReply || a.GroupParentIndex >= 0)),
				"locked and linked objects stay native");
			item = native.Last(a => a.CanAdopt && a.Subtype == PdfiumNative.FPDF_ANNOT_FREETEXT);
		}
		int before = AnnotsHere.Count;
		SetExternalPointerMarkup(_doc, item);
		await AdoptExternalMarkupAsync(item, false);
		RegionCheck(AnnotsHere.Count == before + 1, "convert in place: " + TxtStatus.Text);
		var adopted = AnnotsHere.Last();
		RegionCheck(_selSpec == adopted && adopted.HasCallout, "select the converted callout");
		string id = adopted.Id;
		UndoAnnot();
		await RegionWaitAsync(() => !_historyRunning && AnnotsHere.Count == before, "undo native conversion");
		RedoAnnot();
		await RegionWaitAsync(() => !_historyRunning && AnnotsHere.Any(a => a.Id == id), "redo native conversion");
		adopted = AnnotsHere.Single(a => a.Id == id);
		SelectAnnot(adopted);
		int extras = adopted.ExtraLeaderCount;
		ChangeLeader(NewAnnotationVertexContext(adopted, default)!, new(141, 233), -1);
		RegionCheck(adopted.ExtraLeaderCount == extras + 1, "edit converted markup");
		var polygon = BuildPointSpec("polygon", [new(5, 5), new(100, 5), new(90, 120)]);
		RegionCheck(polygon.Thickness == AnnotSpec.DefaultStrokePoints && polygon.FillStyle == FillStyles.Hatch &&
			polygon.HatchColor == 0xffff007f && polygon.FillLineWidth == HatchPatternOps.StandardWidth, "polygon tool defaults");
		CommitSpec(polygon);
		SelectAnnot(polygon);
		double[] widths = [HatchPatternOps.FineWidth, .8, 1.6, 2.6];
		int[] coverage = new int[widths.Length];
		for (int i = 0; i < widths.Length; i++)
		{
			PropFillLineWidth.SelectedIndex = i;
			RegionCheck(Math.Abs(polygon.FillLineWidth - widths[i]) < 1e-6, "apply hatch weight");
			var pixels = new byte[120 * 120 * 4];
			HatchRaster.DrawPattern(pixels, 120, 120, polygon.EffectiveHatchPattern!, .5,
				HatchPatternOps.StrokeWidth(polygon.FillLineWidth, .5), 1, ToColor(polygon.HatchColor), 255, false);
			coverage[i] = pixels.Where((_, j) => j % 4 == 3).Sum(alpha => (int)alpha);
			RegionCheck(i == 0 ? coverage[i] > 0 : coverage[i] > coverage[i - 1], "distinguish raster hatch weights");
		}
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare markup save");
		RegionCheck(await SaveCurrentPdfAsync(), "save converted markup: " + TxtStatus.Text);
		using (await PdfiumGate.EnterAsync())
		{
			using var reopened = new PdfDocument(pdf);
			var marks = AnnotPdfReader.Read(reopened)[0];
			var reread = marks.Single(s => s.Id == id);
			RegionCheck(reread.Text == adopted.Text && reread.Pts.SequenceEqual(adopted.Pts) &&
				reread.ExtraLeaderCount == extras + 1, "read back text and every leader tip");
			RegionCheck(marks.Single(s => s.Id == polygon.Id).FillLineWidth == widths[^1], "read back selected hatch weight");
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Before = before, ExtraLeaders = extras + 1, Coverage = coverage }));
	}

	// The fixture is an isolated copy with grouped text labels and ellipses. Do not log drawing content.
	private async Task VerifyRevuGroupsAsync(string directory, string log)
	{
		string pdf = Path.Combine(directory, "edited-groups.pdf");
		File.Copy(Path.Combine(directory, "markup-source.pdf"), pdf);
		RegionCheck(await OpenPdfAsync(pdf), "open grouped annotation fixture");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Select);
		await SetContentSnapEnabledAsync(enabled: false);
		_gridSnapEnabled = false;
		await RegionWaitAsync(() => Scroller.ActualWidth > 100 && _s.BookmarkReadOperations == 0, "prepare group test");
		var groupCount = _s.AnnotsByPage.Values.SelectMany(items => items).Where(IsRevu).GroupBy(s => s.GroupId).Count();
		RegionCheck(groupCount > 0 && !_s.HasUnsavedAnnotations, "editable groups on clean open");
		var observations = new List<object>();
		var edits = new List<(int Page, string Group, string Id, string Text, string Other, PdfPoint Point)>();
		foreach (int page in _s.AnnotsByPage.Keys.Order().ToArray())
		{
			GoToPage(page);
			GoToFitPage(page);
			await RegionWaitAsync(() => _page == page && InContentBox(ToDip(new(100, 100))), "show grouped page");
			SelectAnnot(null);
			var labels = AnnotsHere.Where(s => IsRevu(s) && s.Type == "text").ToArray();
			if (labels.Length == 0) continue;
			var picks = labels.Where(s => HitTestAnnot(ToDip(Center(s))) == s).ToArray();
			observations.Add(new { Page = page + 1, Labels = labels.Length, Hits = picks.Length });
			RegionCheck(picks.Length == labels.Length, $"hit every distinct group label on page {page+1} ({picks.Length}/{labels.Length})");
			var label = picks[0];
			var members = AnnotsHere.Where(s => s.GroupId == label.GroupId).ToArray();
			var other = members.First(s => s.Type != "text");
			var original = members.Select(AnnotationGrouping.Geometry.Capture).ToArray();
			var center = Center(label);
			var point = ToDip(center);
			RegionCheck(TryPickAnnotAt(point) && GetSelectedAnnotationSet().Count == members.Length, "one click selects group");
			RegionCheck(PropGroupAppearance.Visibility == Visibility.Collapsed && PropMemberAppearance.Visibility == Visibility.Visible,
				"external markup groups use the ordinary annotation properties");
			RegionCheck(TryBeginGeomDrag(point) && UpdateGeomDrag(ToDip(center.Offset(16, 12))), "start group move");
			EndGeomDrag(ToDip(center.Offset(16, 12)));
			RegionCheck(GeometryMatches(members, original, new(16, 12)), "group translation");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && GeometryMatches(members, original, default), "undo move");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && GeometryMatches(members, original, new(16, 12)), "redo move");
			RegionCheck(OpenAnnotationPropertiesAt(ToDip(Center(label))) && _inlineTextSpec == label &&
				_inlineTextEditor != null && AnnotationGroupEditActive && GetSelectedAnnotationSet().Count == 1,
				"double-click opens only the group label");
			string value = "QA" + (page + 1);
			_inlineTextEditor!.Document.SetText(Microsoft.UI.Text.TextSetOptions.None, value);
			FinishInlineText();
			RegionCheck(label.Text == value, "change text in group");
			ExitAnnotationGroupEditing();
			edits.Add((page, label.GroupId!, label.Id, value, other.Id, other.Pts[0]));
		}
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare group save");
		RegionCheck(await SaveCurrentPdfAsync(), "save grouped file");
		using (await PdfiumGate.EnterAsync())
		{
			using var reopened = new PdfDocument(pdf);
			var all = AnnotPdfReader.Read(reopened);
			RegionCheck(all.Values.SelectMany(p => p).Where(IsRevu).GroupBy(s => s.GroupId).Count() == groupCount, "round-trip groups");
			foreach (var test in edits)
			{
				var items = all[test.Page].Where(s => s.GroupId == test.Group).ToArray();
				RegionCheck(items.Single(s => s.Id == test.Id).Text == test.Text &&
					items.Single(s => s.Id == test.Other).Pts[0].Equals(test.Point), "read back group label and border");
			}
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Groups = groupCount, observations }));
		static bool IsRevu(AnnotSpec s) => s.GroupId?.StartsWith("Revu:", StringComparison.Ordinal) == true;
		static PdfPoint Center(AnnotSpec s) => new((s.Pts[0].X + s.Pts[1].X) / 2, (s.Pts[0].Y + s.Pts[1].Y) / 2);
	}

	private async Task VerifyRevuFramesAsync(string directory, string log)
	{
		string pdf = Path.Combine(directory, "edited-frames.pdf");
		File.Copy(Path.Combine(directory, "markup-source.pdf"), pdf);
		RegionCheck(await OpenPdfAsync(pdf), "open markup fixture");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Select);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable &&
			Scroller.ActualWidth > 100 && _s.BookmarkReadOperations == 0, "prepare frame probe");
		var images = _doc!.LoadedExternalAnnotations!.Where(m => m.IsImageMarkup && m.CanTranslateAsWhole).ToArray();
		var layouts = new List<object>();
		var boxes = _s.AnnotsByPage.Values.SelectMany(a => a).Where(s => s.WrapText && s.Type == "text").ToArray();
		var wrappedCallouts = 0;
		foreach (var box in boxes)
		{
			var lines = new List<FormattedTextOutlineProvider.LinePlacement>();
			var shape = FormattedTextOutlineProvider.Get(box, lines);
			RegionCheck(shape != null && shape.Polys.SelectMany(p => p).All(p =>
				p.X <= box.TextBoxWidth + .5 && p.Y <= box.TextBoxHeight + .5),
				"wrapped content fits the original frame");
			if (box.HasCallout && lines.Count > 1) wrappedCallouts++;
			if (box.HasCallout || box.Text?.Length < 20) continue;
			layouts.Add(new { Length = box.Text?.Length, box.FontSize, box.Rotation, Width = box.TextBoxWidth,
				Height = box.TextBoxHeight, InkBottom = shape?.MaxY, Starts = lines.Select(l => l.Start).ToArray() });
		}
		File.WriteAllText(Path.Combine(directory, "layout.json"), JsonSerializer.Serialize(new { layouts, wrappedCallouts }));
		RegionCheck(wrappedCallouts > 0, "find a multiline callout");
		if (_s.AnnotsByPage.Values.SelectMany(items => items).Any(s => s.IsImageAnnotation))
		{
			await VerifyManagedImagesAsync(pdf, directory, log);
			return;
		}
		int attempted = 0, selected = 0, direct = 0, properties = 0, hand = 0;
		var overlaps = new List<object>();
		foreach (var image in images)
		{
			if (_page != image.Page) GoToPage(image.Page);
			SelectAnnot(null);
			var box = image.Area;
			var point = ToDip(new(box.X + box.Width / 2, box.Y + box.Height / 2));
			attempted++;
			bool DirectAt(Windows.Foundation.Point at)
			{
				ClearExternalPointerSelection();
				if (!TryBeginExternalLineMove(at, null)) return false;
				bool match = ExternalPointerMarkup == image;
				CancelGeomDrag();
				return match;
			}
			if (DirectAt(point)) direct++;
			else
			{
				ClearExternalPointerSelection();
				var covering = HitTestAnnot(point)?.Type ?? "external";
				var points = from x in new[] { .2, .5, .8 } from y in new[] { .2, .5, .8 }
					select ToDip(new(box.X + box.Width * x, box.Y + box.Height * y));
				overlaps.Add(new { Page = image.Page + 1, covering, Accessible = points.Any(DirectAt) });
			}
			SetExternalPointerMarkup(_doc, image);
			if (PropNativeImageGroup.Visibility == Visibility.Visible && PropNativeImageApply.IsEnabled &&
				!PropNativeImageW.IsReadOnly && !PropNativeImageH.IsReadOnly &&
				PropNativeImageX.Text == ImageMillimetres(box.X) && PropNativeImageY.Text == ImageMillimetres(box.Y) &&
				PropNativeImageW.Text == ImageMillimetres(box.Width) && PropNativeImageH.Text == ImageMillimetres(box.Height))
				properties++;
			var previous = ExternalPointerMarkup;
			ClearExternalPointerSelection();
			if (TryBeginExternalLineMove(point, previous))
			{
				if (ExternalPointerMarkup == image) selected++;
				CancelGeomDrag();
			}
		}
		SetCursorMode(CursorMode.Hand);
		foreach (var image in images)
		{
			if (_page != image.Page) GoToPage(image.Page);
			SetExternalPointerMarkup(_doc, image);
			ClearExternalPointerSelection();
			var box = image.Area;
			var point = ToDip(new(box.X + box.Width / 2, box.Y + box.Height / 2));
			if (!TryBeginExternalLineMove(point, image)) continue;
			if (ExternalPointerMarkup == image) hand++;
			CancelGeomDrag();
		}
		SetCursorMode(CursorMode.Select);
		File.WriteAllText(Path.Combine(directory, "picks.json"),
			JsonSerializer.Serialize(new { attempted, selected, direct, properties, hand, overlaps }));
		RegionCheck(hand == attempted, "drag selected images in hand mode");
		RegionCheck(properties == attempted, "inspect every selected image");
		var source = images.First();
		GoToPage(source.Page);
		SelectAnnot(null);
		var rect = source.Area;
		var center = new PdfPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
		var endpoint = ToDip(center.Offset(35, 24));
		SetExternalPointerMarkup(_doc, source);
		ClearExternalPointerSelection();
		RegionCheck(TryBeginExternalLineMove(ToDip(center), source) && ExternalPointerMarkup == source &&
			UpdateGeomDrag(endpoint), "begin image drag");
		RegionCheck(await FinishExternalLineMoveAsync(endpoint, true), "finish image drag");
		var moved = _doc!.LoadedExternalAnnotations!.Single(a => a.Page == source.Page && a.Index == source.Index);
		RegionCheck(Math.Abs(moved.Area.X - rect.X - 35) < .01 && Math.Abs(moved.Area.Y - rect.Y - 24) < .01, "verify image movement");
		RegionCheck(attempted > 0 && attempted == selected, "drag every selected image");
		RegionCheck(PropMarkupType.Text == UiText.L("图片") && PropNativeImageGroup.Visibility == Visibility.Visible,
			"show image properties");
		RegionCheck(PropScrollContent.Children.IndexOf(PropMarkupTypeRow) == 1 &&
			PropDefaultHeading.Visibility == Visibility.Collapsed, "first visible property is the type");
		PropNativeImageRatio.IsChecked = true;
		PropNativeImageW.Text = ImageMillimetres(rect.Width * .8);
		PropNativeImageX.Text = ImageMillimetres(rect.X + 30);
		await ApplyNativeImageBoundsAsync();
		var scaled = _doc!.LoadedExternalAnnotations!.Single(a => a.Page == source.Page && a.Index == source.Index);
		RegionCheck(Math.Abs(scaled.Area.X - rect.X - 30) < .01 && Math.Abs(scaled.Area.Width - rect.Width * .8) < .01 &&
			Math.Abs(scaled.Area.Height - rect.Height * .8) < .01, "apply image geometry and aspect ratio");
		bool HasSize(double width) => !_historyRunning && _doc?.LoadedExternalAnnotations?.Any(a =>
			a.Page == source.Page && a.Index == source.Index && Math.Abs(a.Area.Width - width) < .01) == true;
		UndoAnnot();
		await RegionWaitAsync(() => HasSize(rect.Width), "undo image size");
		RedoAnnot();
		await RegionWaitAsync(() => HasSize(scaled.Area.Width), "redo image size");
		var current = _doc!.LoadedExternalAnnotations!.Single(a => a.Page == source.Page && a.Index == source.Index);
		SetExternalPointerMarkup(_doc, current);
		PropNativeImageRatio.IsChecked = false;
		PropNativeImageH.Text = "0";
		await ApplyNativeImageBoundsAsync();
		RegionCheck(_doc.LoadedExternalAnnotations!.Single(a => a.Page == source.Page && a.Index == source.Index).Area
			.Equals(current.Area), "reject zero height");
		PropNativeImageH.Text = ImageMillimetres(rect.Height * .9);
		PropNativeImageY.Text = ImageMillimetres(rect.Y + 12);
		await ApplyNativeImageBoundsAsync();
		var adjusted = _doc!.LoadedExternalAnnotations!.Single(a => a.Page == source.Page && a.Index == source.Index);
		RegionCheck(Math.Abs(adjusted.Area.Y - rect.Y - 12) < .01 && Math.Abs(adjusted.Area.Height - rect.Height * .9) < .01 &&
			Math.Abs(adjusted.Area.Width - current.Area.Width) < .01 && Math.Abs(adjusted.Area.X - current.Area.X) < .01,
			"independent height and Y position");
		SelectAnnot(null);
		ClearExternalPointerSelection();
		var paragraph = AnnotsHere.Where(a => a.WrapText && !a.HasCallout).MaxBy(a => a.Text?.Length ?? 0)!;
		var colored = AnnotsHere.First(a => a.WrapText && !a.HasCallout && a.FillColor == 0xff80ff80 && a.Color == 0xff8000ff);
		var leader = AnnotsHere.Where(a => a.WrapText && a.HasCallout).MaxBy(a => a.Text?.Length ?? 0)!;
		var edits = new List<(string Id, string Value, double Width)>();
		foreach (var target in new[] { paragraph, colored, leader })
		{
			SelectAnnot(null);
			var middle = new PdfPoint((target.Pts[0].X + target.Pts[1].X) / 2, (target.Pts[0].Y + target.Pts[1].Y) / 2);
			RegionCheck(OpenAnnotationPropertiesAt(ToDip(middle)) && _inlineTextSpec == target &&
				_inlineTextEditor?.TextWrapping == TextWrapping.Wrap, "open wrapped editor " + target.Type + target.FontSize);
			RegionCheck(PropMarkupType.Text == AnnotationName(target), "show markup type");
			RegionCheck(_inlineTextEditor!.Width < target.TextBoxMinWidth * 1.34, "keep inline editor within width");
			double width = target.TextBoxMinWidth;
			string value = (target.Text ?? "").TrimEnd() + " QA";
			SetInlineText(value);
			FinishInlineText();
			RegionCheck(target.Text == value && target.TextOutline?.Count > 0 &&
				Math.Abs(target.TextBoxWidth.GetValueOrDefault() - width) < .01, "edit within frame");
			edits.Add((target.Id, value, width));
		}
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare save");
		RegionCheck(await SaveCurrentPdfAsync(), "save frame edits");
		using (await PdfiumGate.EnterAsync())
		{
			using var reopened = new PdfDocument(pdf);
			var read = AnnotPdfReader.Read(reopened)[source.Page];
			foreach (var edit in edits)
			{
				var text = read.Single(s => s.Id == edit.Id);
				RegionCheck(text.Text == edit.Value && text.WrapText && text.TextOutline?.Count > 0 &&
					Math.Abs(text.TextBoxWidth.GetValueOrDefault() - edit.Width) < .01, "recover wrapped text");
			}
			var actual = reopened.ReadExternalAnnotationsOnPage(source.Page).Single(a => a.Index == source.Index);
			RegionCheck(actual.Area.Equals(adjusted.Area), "recover image bounds");
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, attempted, selected, direct, properties, hand, overlaps, wrappedCallouts, Edits = edits.Count }));
	}

	private async Task RunAnnotationInteropProbeAsync(string directory)
	{
		string log = Path.Combine(directory, "annotation-interop.json");
		string path = Path.Combine(directory, "LYPDF-annotation-compatibility.pdf");
		var expected = new Dictionary<string, string[]>();
		try
		{
			_recoveryStore = new DocumentRecoveryStore(Path.Combine(directory, "recovery"));
			if (Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_MARKUP_PROBE") == "1")
			{
				await VerifyRevuDocumentAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_FRAME_MARKUP_PROBE") == "1")
			{
				await VerifyRevuFramesAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_GROUP_MARKUP_PROBE") == "1")
			{
				await VerifyRevuGroupsAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_ADOPT_MARKUP_PROBE") == "1")
			{
				await VerifyEditableMarkupAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_FREEHAND_PROBE") == "1")
			{
				await VerifyFreehandAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_TEXT_LINE_PROBE") is "draw" or "external" or "reopen" or "sarasa" or "points")
			{
				await VerifyTextLinesAsync(directory, log, Environment.GetEnvironmentVariable("LYPDF_TEXT_LINE_PROBE")!);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_CURVE_ANNOTATION_PROBE") is string curveMode &&
				curveMode is "generate" or "edit" or "inspect" or "controls" or "arc-handles")
			{
				await RunCurveAnnotationProbeAsync(directory, log, curveMode);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_POLYGON_CALLOUT_PROBE") is "generate" or "edit" or "inspect")
			{
				await RunPolygonCloudCalloutProbeAsync(directory, log,
					Environment.GetEnvironmentVariable("LYPDF_POLYGON_CALLOUT_PROBE")!);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_REVU_SHAPE_ROUNDTRIP") is string shapeProbe &&
				shapeProbe is "generate" or "edit" or "inspect")
			{
				await RunRevuShapeCompatibilityProbeAsync(directory, log,
					shapeProbe);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_CUSTOM_HATCH_MATRIX") == "1")
			{
				await VerifyCustomHatchMatrixAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_STANDARD_HATCH_MATRIX") == "1")
			{
				await VerifyStandardHatchMatrixAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_HATCH_FIXTURE") == "1")
			{
				await VerifyHatchResizeRoundTripAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_LINE_FIXTURE") == "1")
			{
				await VerifyStandardLineAnnotationsAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_IMPORTED_LINE_PROBE") == "1")
			{
				await VerifyImportedPlainLineAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_IMPORTED_DASH_PROBE") == "1")
			{
				await VerifyImportedDashedLinesAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_LINE_MOVE_PROBE") == "1")
			{
				await VerifyExternalLineMoveAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_LINE_ENDPOINT_PROBE") == "1")
			{
				await VerifyExternalLineEndpointsAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_COMPLEX_POLYLINE_PROBE") == "1")
			{
				await VerifyExternalPolylineAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_STYLED_LINE_PROPERTIES_PROBE") is "line" or "polyline")
			{
				await VerifyStyledLinePropertiesAsync(directory, log);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_ROUNDTRIP_INPUT") is { Length: > 0 } input)
			{
				if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_REVU_MOVES") == "1")
					await VerifyRevuMovedAnnotationsAsync(input, directory, log);
				else
					await VerifyExternalAppearanceRoundTripAsync(input, directory);
				Environment.Exit(0);
				return;
			}
			if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_UPGRADE_FIXTURE") == "1")
			{
				string prior = Path.Combine(directory, "annotation-upgrade.pdf");
				RegionCheck(await OpenPdfAsync(prior), "open an existing interop workbook");
				int upgrades = _s.AnnotsByPage.Values.SelectMany(items => items).Count(item => item.RequiresSharedMarkupSave);
				RegionCheck(upgrades >= 3 && await SaveCurrentPdfAsync(), "write the fields missing in the existing workbook");
				using (await PdfiumGate.EnterAsync())
				{
					using var upgraded = new PdfDocument(prior);
					RegionCheck(AnnotPdfReader.Read(upgraded).Values.SelectMany(items => items)
						.All(item => !item.RequiresSharedMarkupSave), "reopen the upgraded workbook");
				}
				File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, File = prior, Upgrades = upgrades }));
				Environment.Exit(0);
				return;
			}
			await VerifyAnnotationAuthorSettingsAsync(directory);
			var cases = JsonSerializer.Deserialize<InteropCase[]>(File.ReadAllText(Path.Combine(directory, "annotation-guide.json")))!;
			File.Copy(Path.Combine(directory, "annotation-guide.pdf"), path);
			RegionCheck(await OpenPdfAsync(path), "open the blank interoperability guide");
			SetContinuousReading(false);

			foreach (var page in cases.GroupBy(item => item.Page))
			{
				GoToFitPage(page.Key);
				await RegionWaitAsync(() => _page == page.Key, $"activate page {page.Key + 1}");
				if (page.Any(item => item.Key.StartsWith("markup:", StringComparison.Ordinal)))
					await EnsureTextSnapshotAsync();

				foreach (var row in page)
				{
					int start = AnnotsHere.Count;
					if (row.Key.StartsWith("markup:", StringComparison.Ordinal))
						DrawInteropMarkup(row);
					else if (row.Key != "link")
						DrawInteropCase(row, directory);
					if (row.Key == "note")
						await AddInteropReplyAsync(AnnotsHere[start]);
					if (row.Key == "imagestamp:leader")
					{
						var target = new PdfPoint(row.Box[0] - (row.Box[2] - row.Box[0]) * .7,
							(row.Box[1] + row.Box[3]) / 2);
						BeginImageLeader(AnnotsHere[start]);
						UpdateImageLeaderPreview(ToDip(target));
						RegionCheck(CommitImageLeader(ToDip(target)), "draw an image leader using the regular command");
					}
					var added = AnnotsHere.Skip(start).ToArray();
					RegionCheck(added.Length > 0 || row.Key == "link", $"created {row.Title}");
					RegionCheck(added.All(spec => spec.Author == InteropAuthor), $"author assigned for {row.Title}");
					expected[row.Id] = added.Select(spec => spec.Id).ToArray();
				}
			}

			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "wait for the workbook outline");
			RegionCheck(await SaveCurrentPdfAsync(), "save all cases through the standard PDF save path");
			using (await PdfiumGate.EnterAsync())
			{
				using var reopened = new PdfDocument(path);
				var stored = AnnotPdfReader.Read(reopened).Values.SelectMany(items => items).ToArray();
				var storedIds = stored.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
				RegionCheck(storedIds.SetEquals(expected.Values.SelectMany(ids => ids)),
					$"reopen with all {expected.Values.Sum(ids => ids.Length)} annotation IDs, got {stored.Length}");
				RegionCheck(stored.All(item => item.Author == InteropAuthor), "read the new authors back from native markup");
				RegionCheck(PdfLinks.ReadPage(reopened, 6).Any(link => link.Target.Page == 0), "preserve the internal link");
			}
			string beforeStyle = Path.Combine(directory, "LYPDF-before-style-edit.pdf");
			File.Copy(path, beforeStyle);
			GoToFitPage(0);
			AnnotSpec shape = AnnotsHere.First(item => item.Id == expected[cases[0].Id][0]);
			shape.Thickness = 2.9;
			shape.LineStyle = LineStyles.Dash;
			AfterAnnotChange();
			await RegionWaitAsync(() => RenderedHighlightBands(shape.Id).Any(band => band.StrokeDashArray?.Count == 2),
				"render the updated dash lengths in the live editor");
			var stroke = RenderedHighlightBands(shape.Id).Single(band => band.StrokeDashArray?.Count == 2);
			RegionCheck(stroke.StrokeDashArray.Select(length => length * stroke.StrokeThickness * 0.75)
				.Zip(new[] { 6.0, 4.0 }).All(pair => Math.Abs(pair.First - pair.Second) < 1e-6),
				"the editor and saved PDF use the same physical dash lengths");
			RegionCheck(await SaveCurrentPdfAsync(), "save the LYPDF rectangle line style change");
			await VerifyCloudSaveDeltaAsync(path, directory, cases.First(item => item.Key == "callout:CloudTop").Page);
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, ProductInfo.Version, File = path,
				BeforeStyle = beforeStyle, Author = InteropAuthor, AuthorSettings = true, ActualReply = true,
				CompanionCreateReplaceDelete = true,
				Pages = cases.Select(item => item.Page).Distinct().Count(), Cases = cases.Length, Expected = expected }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), Expected = expected }));
			Environment.Exit(1);
		}
	}

	private async Task VerifyCloudSaveDeltaAsync(string source, string directory, int pageIndex)
	{
		string path = Path.Combine(directory, "LYPDF-cloud-delta.pdf");
		File.Copy(source, path);
		RegionCheck(await OpenPdfAsync(path), "open a copy for the cloud callout save test");
		GoToFitPage(pageIndex);
		await RegionWaitAsync(() => _page == pageIndex && _s.BookmarkReadOperations == 0, "open the cloud callout page");
		var cloud = AnnotsHere.First(item => item.Callout == AnnotationCallout.Cloud);
		int markups = AnnotsHere.Count;
		var target = cloud.Pts.Skip(3).ToArray();
		var original = cloud.Pts[0];
		await VerifyAsync(markups, 2);

		AnnotationCalloutGeometry.MoveTextFrame(cloud, 13, 17);
		AfterAnnotChange();
		RegionCheck(!cloud.Pts[0].Equals(original) && cloud.Pts.Skip(3).SequenceEqual(target) && await SaveCurrentPdfAsync(),
			"replace a text box without moving its cloud");
		await VerifyAsync(markups, 2);
		RegionCheck(AnnotsHere.Remove(cloud), "delete one cloud callout");
		AfterAnnotChange();
		RegionCheck(await SaveCurrentPdfAsync(), "save the cloud callout deletion");
		await VerifyAsync(markups - 1, 1);
		AnnotsHere.Add(cloud);
		AfterAnnotChange();
		RegionCheck(await SaveCurrentPdfAsync(), "save the restored cloud callout");
		await VerifyAsync(markups, 2);

		async Task VerifyAsync(int expectedMarkups, int expectedCompanions)
		{
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(path);
				var items = AnnotPdfReader.Read(saved)[pageIndex];
				RegionCheck(items.Count == expectedMarkups &&
					saved.ReadExternalAnnotations().All(item => item.Page != pageIndex),
					"read the cloud callouts without duplicating the outlines in the annotation list");
				nint page = PdfiumNative.FPDF_LoadPageMetadata(saved.DocPtr, pageIndex);
				try
				{
					RegionCheck(PdfiumNative.FPDFPage_GetAnnotCount(page) == expectedMarkups + expectedCompanions,
						"keep exactly one native companion per cloud callout");
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
			}
		}
	}

	private async Task VerifyRevuMovedAnnotationsAsync(string source, string directory, string log)
	{
		string path = Path.Combine(directory, "LYPDF-revu-moves-reopened.pdf");
		File.Copy(source, path);
		RegionCheck(await OpenPdfAsync(path), "reopen the markups moved by Revu");
		var document = _doc;
		ExternalPdfAnnotation polyline;
		using (await PdfiumGate.EnterAsync())
		{
			var external = document.ReadExternalAnnotations();
			polyline = external.Single(item => item.Page == 1 && item.Subject == "Polyline");
			RegionCheck(external.Any(item => item.Page == 8 && item.Subtype == PdfiumNative.FPDF_ANNOT_POLYLINE) &&
				external.Count(item => item.Page == 3 && item.Subtype == PdfiumNative.FPDF_ANNOT_FREETEXT) == 9 &&
				external.Count(item => item.Page == 3 && item.Subtype == PdfiumNative.FPDF_ANNOT_POLYGON) == 2,
				"show the PDF-native appearances of the moved leaders, text boxes and cloud outlines");
		}
		const string editedSubject = "Polyline round-trip";
		RegionCheck(await ApplyExternalAnnotationChangeAsync(document, [polyline], false, "QA subject",
			copy => copy.SetExternalAnnotationDetails(polyline, editedSubject, null)),
			"edit the moved polyline subject in LYPDF");
		RegionCheck(await SaveCurrentPdfAsync(), "save the Revu-edited PDF from LYPDF");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(path);
			RegionCheck(saved.ReadExternalAnnotations().Any(item => item.Page == 1 && item.Subject == editedSubject),
				"read the subject back from LYPDF's saved copy");
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, File = path, RevuAppearances = true }));
	}

	private async Task VerifyHatchResizeRoundTripAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "hatch-input.pdf");
		FillStyles[] styles = [FillStyles.Horizontal, FillStyles.Grid, FillStyles.Brick, FillStyles.Dots];
		var evidence = new List<object>();
		for (int round = 1; round <= 2; round++)
		{
			string copy = Path.Combine(directory, $"hatch-round-{round}.pdf");
			File.Copy(input, copy);
			RegionCheck(await OpenPdfAsync(copy), $"open hatch resize round {round}");
			SetContinuousReading(false);
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			GoToFitPage(0);
			await SetContentSnapEnabledAsync(enabled: false);
			_gridSnapEnabled = false;
			RegionCheck(AnnotsHere.Count == styles.Length, "load the four shared rectangles as editable markups");
			var expected = new Dictionary<string, (FillStyles Style, PdfPoint Start, PdfPoint End)>();
			foreach (var fill in styles)
			{
				var mark = AnnotsHere.Single(item => item.FillStyle == fill ||
					fill == FillStyles.Dots && item.FillStyle == FillStyles.StandardDots10 ||
					fill == FillStyles.Brick && item.FillStyle == FillStyles.StandardBrick);
				var originalStyle = mark.FillStyle;
				RegionCheck(mark is { Type: "rect", FillColor: 0, Locked: false } && mark.HatchColor == 0xffff0000,
					$"recognize {fill}, its hatch color and transparent background");
				await RegionWaitAsync(() => InContentBox(ToDip(mark.Pts[1])) && RenderedHighlightBands(mark.Id).Count > 0,
					$"show the {fill} appearance in the document viewport");
				SelectAnnot(mark);
				var start = mark.Pts[0];
				var target = mark.Pts[1].Offset(round == 1 ? 12 : -17, round == 1 ? 8 : -15);
				RegionCheck(TryBeginGeomDrag(ToDip(mark.Pts[1])) && _geomDrag == GeomDrag.Resize && _geomHandle == 4,
					$"resize the {fill} rectangle by its lower-right control point");
				RegionCheck(UpdateGeomDrag(ToDip(target)), $"update the {fill} rectangle during the drag");
				EndGeomDrag(ToDip(target));
				RegionCheck(Distance(mark.Pts[0], start) < 0.01 && Distance(mark.Pts[1], target) < 0.01 && mark.FillStyle == originalStyle,
					$"keep the opposite corner and the {fill} pattern");
				expected.Add(mark.Id, (originalStyle, start, target));
			}
			SelectAnnot(null);
			RegionCheck(await SaveCurrentPdfAsync(), $"save hatch resize round {round}");
			await CloseCurrentFileAsync();
			RegionCheck(await OpenPdfAsync(copy), $"reopen hatch resize round {round}");
			RegionCheck(AnnotsHere.Count == styles.Length && AnnotsHere.All(item =>
				expected.TryGetValue(item.Id, out var saved) && item.FillStyle == saved.Style && item.FillColor == 0 &&
				Distance(item.Pts[0], saved.Start) < 0.01 && Distance(item.Pts[1], saved.End) < 0.01),
				"reopen the same four IDs, geometry and editable pattern styles");
			evidence.Add(new { Round = round, File = copy, Markups = expected.Keys.ToArray() });
			await CloseCurrentFileAsync();
			input = copy;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, ProductInfo.Version, Rounds = evidence }));
	}

	private async Task VerifyStandardLineAnnotationsAsync(string directory, string log)
	{
		string path = Path.Combine(directory, "LYPDF-line-roundtrip.pdf");
		File.Copy(Path.Combine(directory, "line-move-layout.pdf"), path);
		RegionCheck(await OpenPdfAsync(path), "open the line and hand selection fixture");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Hand);
		SetAnnotTool(null);
		GoToFitPage(0);
		await RegionWaitAsync(() => InContentBox(ToDip(new PdfPoint(240, 140))), "lay out the line fixture");
		await SetContentSnapEnabledAsync(enabled: false);
		_gridSnapEnabled = false;
		var line = AddLine("Dashed double arrow", 140, LineStyles.Dash, ArrowStyles.Full, ArrowStyles.Filled30, 0xff215183);
		AddLine("Dash-dot open arrow", 245, LineStyles.DashDot, ArrowStyles.None, ArrowStyles.Half, 0xff943636);
		AddLine("Wave with arrow", 350, LineStyles.Wavy, ArrowStyles.None, ArrowStyles.Full, 0xff176f55);
		SelectAnnot(null);
		var content = ToDip(new PdfPoint(240, 140));
		var scroll = ContentHost.TransformToVisual(Scroller).TransformPoint(content);
		RegionCheck(BeginHandReadingGesture(content, scroll), "start a click in hand mode");
		var smallMotion = new Windows.Foundation.Point(scroll.X + 1, scroll.Y + 1);
		RegionCheck(MoveReadingPan(smallMotion) && !_handReadingMoved && EndReadingPan(false, false, smallMotion) &&
			_selSpec == line && _annotationSideTab == 3, "select a line and display properties despite slight mouse motion");
		RegionCheck(AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Ellipse>()
			.Count(shape => Equals(shape.Tag, "hl-band:seladorn")) == 2, "a straight line shows only two vertex handles");

		for (int index = 0; index < 2; index++)
		{
			var original = line.Pts.ToArray();
			var handle = ToDip(original[index]);
			var target = original[index].Offset(index == 0 ? -15 : 17, 0);
			RegionCheck(!BeginHandReadingGesture(handle, scroll) && TryBeginGeomDrag(handle) &&
				_geomDrag == GeomDrag.Vertex && _geomVertex == index, "the selected endpoint takes priority over hand panning");
			EndGeomDrag(ToDip(target));
			RegionCheck(Distance(line.Pts[index], target) < 0.01 && line.Pts[1 - index].Equals(original[1 - index]),
				"the opposite endpoint stays fixed");
			await _undo.UndoAsync();
			RegionCheck(line.Pts.SequenceEqual(original), "undo the endpoint edit");
			await _undo.RedoAsync();
			RegionCheck(Distance(line.Pts[index], target) < 0.01, "redo the endpoint edit");
		}

		SelectAnnot(null);
		RegionCheck(BeginHandReadingGesture(ToDip(new PdfPoint(565, 160)), scroll) &&
			MoveReadingPan(new Windows.Foundation.Point(scroll.X + 36, scroll.Y + 12)) && _handReadingMoved &&
			EndReadingPan(false, false) && _selSpec == null, "dragging blank space pans without selecting");
		GoToFitPage(1);
		var externalPoint = new PdfPoint(180, 155);
		await RegionWaitAsync(() => _page == 1 && InContentBox(ToDip(externalPoint)), "activate the external annotation page");
		content = ToDip(externalPoint);
		scroll = ContentHost.TransformToVisual(Scroller).TransformPoint(content);
		RegionCheck(BeginHandReadingGesture(content, scroll) && EndReadingPan(false, false, scroll), "click a native markup in hand mode");
		await RegionWaitAsync(() => ExternalPointerMarkup?.Subject == "External rectangle" && _externalPointerFrame != null,
			"select and outline the native markup");
		RegionCheck(ClearExternalPointerSelection(), "clear the native markup selection");
		RegionCheck(await SaveCurrentPdfAsync(), "save the three cross-reader drawing styles");

		string legacy = Path.Combine(directory, "line-legacy.pdf");
		RegionCheck(await OpenPdfAsync(legacy), "open the prior release's legacy Ink line fixture");
		var legacyLines = _s.AnnotsByPage.Values.SelectMany(page => page).Where(item => item.HasLegacyInkLine)
			.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		RegionCheck(legacyLines.Count > 0 && await SaveCurrentPdfAsync(), "an explicit save upgrades untouched legacy lines");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(legacy);
			var lines = AnnotPdfReader.Read(saved).Values.SelectMany(items => items).Where(item => legacyLines.Contains(item.Id)).ToArray();
			RegionCheck(lines.Length == legacyLines.Count && lines.All(item => !item.HasLegacyInkLine),
				"reopen the upgraded line annotations with their identities unchanged");
		}
		bool controlSnapping = File.Exists(Path.Combine(directory, "annotation-control-snap.pdf"));
		if (controlSnapping)
			await VerifyAnnotationControlSnappingAsync(directory);
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, File = path, UpgradedLegacyLines = legacyLines.Count,
			TwoHandles = true, HandClickAndPan = true, NativeSelection = true, UndoRedo = true, ControlSnapping = controlSnapping }));

		AnnotSpec AddLine(string name, double y, LineStyles style, ArrowStyles tail, ArrowStyles arrow, uint color)
		{
			var item = new AnnotSpec { Type = "line", Pts = [new(108, y), new(470, y)], Note = name,
				LineStyle = style, ArrowTail = tail, Arrow = arrow, Color = color, Thickness = 3 };
			CommitSpec(item);
			return item;
		}
	}

	private async Task VerifyAnnotationAuthorSettingsAsync(string directory)
	{
		string preferences = Path.Combine(directory, "author-settings.json");
		string font = Path.Combine(directory, "author-font.json");
		string automation = Path.Combine(directory, "author-automation.json");
		var defaults = new ViewerPreferences();
		defaults.Save(preferences);
		UiFonts.SavePreference(UiFonts.PreferSystem, font);
		AutomationConfigurationStore.Save(new AutomationConfiguration(), automation);
		RegionCheck(ViewerPreferences.Load(preferences).EffectiveAnnotationAuthor == Environment.UserName, "older preferences use the Windows username");
		_viewerPreferences.AnnotationAuthor = null;
		Task pending = ShowGeneralSettingsAsync(preferences, font, automation, "workspace");
		await RegionWaitAsync(() => _settingsDialog?.IsLoaded == true, "open annotation author setting");
		var field = TypographyVisuals(_settingsDialog).OfType<TextBox>().Single(item => item.Name == "SettingsAnnotationAuthor");
		RegionCheck(field.Text == Environment.UserName, "the author field displays the Windows username");
		field.Text = "  " + InteropAuthor + "  ";
		InvokeRegionButton(TypographyVisuals(_settingsDialog).OfType<Button>().Single(item => item.Name == "PrimaryButton"));
		await pending;
		RegionCheck(ViewerPreferences.Load(preferences).EffectiveAnnotationAuthor == InteropAuthor &&
			_viewerPreferences.EffectiveAnnotationAuthor == InteropAuthor, "custom Unicode author persists and takes effect");
	}

	private async Task AddInteropReplyAsync(AnnotSpec parent)
	{
		Task discussion = ShowAnnotationDiscussionAsync(parent, _page);
		await RegionWaitAsync(() => _annotationDiscussionDialog?.IsLoaded == true, "open discussion");
		ContentDialog dialog = _annotationDiscussionDialog;
		var input = TypographyVisuals(dialog).OfType<TextBox>().Single(item => Equals(item.Tag, "annotationReplyInput"));
		input.Text = "Checked / 已确认";
		Button send = TypographyVisuals(dialog).OfType<Button>().Single(item => item.Name == "PrimaryButton");
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && send.IsEnabled, "enable sending the discussion reply");
		InvokeRegionButton(send);
		await RegionWaitAsync(() => AnnotsHere.Any(item => item.ParentId == parent.Id && item.Author == InteropAuthor), "save a reply with the chosen author");
		dialog.Hide();
		await discussion;
	}

	private async Task VerifyExternalAppearanceRoundTripAsync(string sourcePath, string directory)
	{
		string path = Path.Combine(directory, "LYPDF-revu-roundtrip.pdf");
		File.Copy(sourcePath, path);
		RegionCheck(await OpenPdfAsync(path), "open the Bluebeam-edited PDF");
		var document = _doc;
		ExternalPdfAnnotation shape;
		int managedCount;
		using (await PdfiumGate.EnterAsync())
		{
			shape = document.ReadExternalAnnotations().First(item => item.Page == 0 &&
				item.Subtype == PdfiumNative.FPDF_ANNOT_SQUARE && item.Contents == "Transparent rectangle");
			RegionCheck(!shape.IsLocked && shape.LineWidth > 0 && shape.FillOpacity is > 0 and < 1,
				"Bluebeam stroke width and semi-transparent fill read back");
			var managed = AnnotPdfReader.Read(document);
			managedCount = managed.Values.Sum(items => items.Count);
			RegionCheck(!managed.GetValueOrDefault(0, []).Any(item => item.Note == "Transparent rectangle"),
				"the externally edited shape uses the PDF appearance");
		}
		const string subject = "往返复核 QA";
		RegionCheck(await ApplyExternalAnnotationChangeAsync(document, [shape], false, "QA subject",
			copy => copy.SetExternalAnnotationDetails(shape, subject, null)), "edit Bluebeam markup subject in LYPDF");
		await _undo.UndoAsync();
		await _undo.RedoAsync();
		RegionCheck(await SaveCurrentPdfAsync(), "save the externally edited PDF again");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(path);
			var actual = saved.ReadExternalAnnotations().Single(item => item.Page == shape.Page && item.Subject == subject);
			RegionCheck(actual.Author == shape.Author && actual.Contents == shape.Contents &&
				actual.LineWidth == shape.LineWidth && actual.FillOpacity == shape.FillOpacity && actual.Area.Equals(shape.Area),
				"keep Bluebeam author, stroke, fill and dimensions after undo, redo and save");
		}
		string recolored = await VerifyExternalColorEditAsync(path, directory, subject);
		File.WriteAllText(Path.Combine(directory, "annotation-interop.json"), JsonSerializer.Serialize(new
		{
			Passed = true, ProductInfo.Version, File = path, SavedAppearanceRetained = true,
			StandardSubjectEdited = true, UndoRedo = true, shape.LineWidth, shape.FillOpacity,
			ManagedAfterBluebeamSave = managedCount, Recolored = recolored
		}));
	}

	private async Task<string> VerifyExternalColorEditAsync(string baseline, string directory, string subject)
	{
		const uint changedStroke = 0xffa93761, changedFill = 0xff61bc7a;
		string path = Path.Combine(directory, "LYPDF-revu-visual-edit.pdf");
		File.Copy(baseline, path);
		RegionCheck(await OpenPdfAsync(path), "open a copy for the color edit");
		var document = _doc;
		ExternalPdfAnnotation shape;
		using (await PdfiumGate.EnterAsync())
			shape = document.ReadExternalAnnotations().Single(item => item.Page == 0 && item.Subject == subject);
		Task pending = ShowExternalAnnotationPropertiesAsync(shape, () => document == _doc, false);
		ContentDialog? dialog = null;
		await RegionWaitAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
			.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
			.FirstOrDefault(item => Equals(item.Tag, "externalAnnotationProperties")))?.IsLoaded == true,
			"open the external annotation properties dialog");
		var fields = TypographyVisuals(dialog!).OfType<TextBox>().ToDictionary(field => field.Name);
		fields["ExternalAnnotationStroke"].Text = "invalid";
		await RegionWaitAsync(() => !dialog!.IsPrimaryButtonEnabled, "reject an invalid color in the dialog");
		fields["ExternalAnnotationStroke"].Text = "#A93761";
		fields["ExternalAnnotationFill"].Text = "#61BC7A";
		Button apply = TypographyVisuals(dialog!).OfType<Button>().Single(item => item.Name == "PrimaryButton");
		await RegionWaitAsync(() => apply.IsEnabled, "enable the color change");
		InvokeRegionButton(apply);
		await pending;
		RegionCheck(document != _doc, "commit the standard colors through the dialog");
		await _undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
			RegionCheck(_doc.ReadExternalAnnotations().Single(item => item.Page == 0 && item.Subject == subject).StrokeColor == shape.StrokeColor,
				"undo the external color change");
		await _undo.RedoAsync();
		RegionCheck(await SaveCurrentPdfAsync(), "save the recolored external annotation");
		using (await PdfiumGate.EnterAsync())
		{
			using var saved = new PdfDocument(path);
			var actual = saved.ReadExternalAnnotations().Single(item => item.Page == 0 && item.Subject == subject);
			RegionCheck(actual.StrokeColor == changedStroke && actual.FillColor == changedFill &&
				actual.Author == shape.Author && actual.LineWidth == shape.LineWidth && actual.LineStyle == shape.LineStyle &&
				actual.FillOpacity == shape.FillOpacity && actual.Area.Equals(shape.Area),
				"reopen with the new colors and the existing appearance geometry and opacity");
		}
		return path;
	}

	private void DrawInteropMarkup(InteropCase row)
	{
		var snapshot = _textSnap!;
		int offset = snapshot.RawChars(0, snapshot.Count).IndexOf(row.Marker, StringComparison.Ordinal);
		RegionCheck(offset >= 0, $"find the real text for {row.Title}");
		_textSel[_page] = (offset, row.Marker.Length);
		var tool = row.Key.Split(':')[1];
		var button = tool switch
		{
			"highlight" => TglAnnotHighlight,
			"underline" => TglAnnotUnderline,
			"strikeout" => TglAnnotStrikeout,
			_ => TglAnnotSquiggly
		};
		AnnotTool_Click(button, new RoutedEventArgs());
	}

	private void DrawInteropCase(InteropCase row, string directory)
	{
		const uint ink = 0xff225892, fill = 0xffef9b3d, accent = 0xffb33546;
		var parts = row.Key.Split(':');
		string mode = parts[0];
		string option = parts.Length > 1 ? parts[1] : "";
		double width = row.Box[2] - row.Box[0], height = row.Box[3] - row.Box[1];
		PdfPoint P(double x, double y) => new(row.Box[0] + width * x, row.Box[1] + height * y);
		List<PdfPoint> Concave() => [P(.12, .25), P(.85, .25), P(.85, .7), P(.55, .7), P(.55, .5), P(.12, .5)];
		var spec = new AnnotSpec
		{
			Type = mode, Pts = [P(.12, .25), P(.85, .77)], Color = ink,
			FillOpacity = .56, HatchColor = accent, Thickness = 1.9, Note = row.Title
		};
		switch (mode)
		{
			case "rect":
				spec.FillColor = fill;
				break;
			case "ellipse":
				spec.LineStyle = LineStyles.Dash;
				spec.Rotation = -12;
				break;
			case "polygon":
				spec.Pts = Concave();
				spec.LineStyle = LineStyles.DashDot;
				break;
			case "cloudrect":
			case "cloudellipse":
			case "cloudpolygon":
				spec.Type = mode["cloud".Length..];
				spec.LineStyle = LineStyles.RevisionCloud;
				spec.CloudIntensity = mode == "cloudellipse" ? 1.6 : 1.1;
				if (spec.Type == "polygon")
					spec.Pts = Concave();
				break;
			case "line":
				spec.LineStyle = Enum.Parse<LineStyles>(option);
				break;
			case "arrow":
				spec.Type = "line";
				spec.Arrow = Enum.Parse<ArrowStyles>(option);
				spec.ArrowTail = spec.Arrow;
				spec.Pts = [P(.12, .62), P(.85, .34)];
				break;
			case "pen":
				spec.Pts = Enumerable.Range(0, 45).Select(i => P(.12 + .76 * i / 44, .5 + .26 * Math.Sin(i / 4.5))).ToList();
				break;
			case "polyline":
				spec.Pts = [P(.09, .7), P(.35, .3), P(.62, .7), P(.9, .31)];
				spec.Arrow = ArrowStyles.Filled30;
				break;
			case "fill":
				spec.Type = "rect";
				spec.FillStyle = Enum.Parse<FillStyles>(option);
				spec.FillColor = spec.FillStyle == FillStyles.Solid ? fill : 0;
				spec.FillScaleOverride = 0.65;
				spec.Pts = [P(.08, .14), P(.92, .88)];
				break;
			case "free":
			case "callout":
				spec.Type = "text";
				spec.Text = mode == "free" && option == "rotated" ? "工程复核\nRotated note" : "图纸复核 / Review";
				spec.FontFamily = "SimHei";
				spec.FontSize = 14;
				spec.Pts = [P(option == "rotated" ? .15 : .28, option == "rotated" ? .56 : .42)];
				spec.TextFrame = option != "left";
				spec.TextBoxMinWidth = 108;
				spec.TextBoxMinHeight = 28;
				spec.TextVerticalAlignment = 1;
				spec.TextAlignment = option == "center" ? 1 : 0;
				spec.FillColor = option == "center" ? fill : 0;
				spec.Rotation = option == "rotated" ? -24 : 0;
				if (option == "rotated")
					spec.TextRuns = [new TextFormatRun(0, 4, "SimHei", 16), new TextFormatRun(5, 12, "Segoe UI", 12)];
				if (mode == "callout")
				{
					bool cloud = option.StartsWith("Cloud", StringComparison.Ordinal);
					var side = Enum.Parse<CalloutAttachment>(cloud ? option[5..] : option);
					var target = side switch
					{
						CalloutAttachment.Left => P(.09, .70),
						CalloutAttachment.Right => P(.94, .25),
						CalloutAttachment.Top => P(.14, .13),
						_ => P(.13, .86)
					};
					spec.Callout = cloud ? AnnotationCallout.Cloud : AnnotationCallout.Arrow;
					spec.Arrow = cloud ? ArrowStyles.None : ArrowStyles.Hollow;
					spec.CalloutAttachment = side;
					spec.Pts.AddRange([spec.Pts[0], target, target]);
					if (cloud) spec.Pts.Add(target.Offset(40, side == CalloutAttachment.Top ? 25 : -25));
					TextAnnotationGeometry.PlaceFrameAtOrigin(spec, spec.Pts[0]);
					AnnotationCalloutGeometry.SetAttachment(spec, side, AnnotationCalloutGeometry.DefaultLandingLength);
				}
				RegionCheck(RegenerateText(spec), $"create the text appearance for {row.Title}");
				break;
			case "fillhighlight":
				spec.Type = "rect";
				spec.IsFillHighlight = true;
				spec.FillColor = 0xffffdc35;
				break;
			case "measure":
				bool hatch = option == "AreaHatch";
				var kind = Enum.Parse<MeasurementKind>(hatch ? "Area" : option == "LengthIn" ? "Length" : option);
				spec.Type = MeasurementGeometry.Closed(kind) ? "polygon" : "polyline";
				spec.Pts = kind switch
				{
					MeasurementKind.Angle => [P(.15, .65), P(.39, .73), P(.72, .22)],
					MeasurementKind.Polylength => [P(.1, .63), P(.35, .28), P(.61, .65), P(.86, .28)],
					MeasurementKind.Perimeter or MeasurementKind.Area => [P(.16, .23), P(.78, .24), P(.85, .76), P(.2, .77)],
					_ => [P(.19, .63), P(.73, .34)]
				};
				spec.FillColor = kind == MeasurementKind.Area && !hatch ? fill : 0;
				spec.FillStyle = hatch ? FillStyles.Hatch : FillStyles.None;
				spec.Measurement = NewMeasurementSpec(kind);
				spec.Measurement.Scale = MeasurementScale.FromRatio(50);
				spec.Measurement.Unit = hatch ? "ft" : option == "LengthIn" ? "in" : "m";
				spec.Measurement.Name = row.Title;
				RegionCheck(PrepareMeasurementLabel(spec) != null, $"draw a measurement label for {row.Title}");
				break;
			case "stamp":
				spec = BuildStampSpec(P(.12, .32), P(.85, .69), "审核  CHECKED")!;
				break;
			case "imagestamp":
			case "transparentstamp":
			case "raster":
			case "vector":
				spec.Type = mode is "imagestamp" or "transparentstamp" ? "stamp" : "snapshot";
				spec.IsImageAnnotation = spec.Type == "stamp";
				spec.ImageOutline = mode == "imagestamp";
				spec.StampBox = new PdfRect(spec.Pts[0].X, spec.Pts[0].Y, width * .73, height * .52);
				if (mode == "vector")
					spec.VectorPdf = File.ReadAllBytes(Path.Combine(directory, "vector-asset.pdf"));
				else
				{
					spec.RasterW = 96;
					spec.RasterH = 56;
					spec.RasterBgra = MakeInteropRaster(mode == "transparentstamp");
				}
				break;
			case "group":
				var group = Guid.NewGuid().ToString("N");
				CommitSpec(new AnnotSpec { Type = "line", Color = accent, Thickness = 2, Arrow = ArrowStyles.Full,
					Pts = [P(.21, .66), P(.76, .28)], GroupId = group });
				spec.GroupId = group;
				spec.Type = "rect";
				break;
			case "note":
				spec.Type = "rect";
				spec.Note = "Review comment / 图纸复核";
				break;
		}
		CommitSpec(spec);
	}

	private static byte[] MakeInteropRaster(bool transparent)
	{
		const int width = 96, height = 56;
		var pixels = new byte[width * height * 4];
		for (int y = 0; y < height; y++)
		for (int x = 0; x < width; x++)
		{
			double radius = Math.Sqrt(Math.Pow((x - 48) / 42.0, 2) + Math.Pow((y - 28) / 24.0, 2));
			byte alpha = transparent && radius > 1 ? (byte)0 : (byte)255;
			int i = (y * width + x) * 4;
			pixels[i] = alpha == 0 ? (byte)0 : (byte)(x < 48 ? 178 : 72);
			pixels[i + 1] = alpha == 0 ? (byte)0 : (byte)(y < 28 ? 160 : 111);
			pixels[i + 2] = alpha == 0 ? (byte)0 : (byte)(x < 48 ? 45 : 233);
			pixels[i + 3] = alpha;
		}
		return pixels;
	}
}
#endif
