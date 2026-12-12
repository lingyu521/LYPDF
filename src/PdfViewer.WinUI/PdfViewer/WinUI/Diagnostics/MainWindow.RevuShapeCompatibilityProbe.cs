#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record RevuShapeSpec(int Page, string Kind, string Id, PdfPoint[] Points,
		string? Text, ArrowStyles Arrow, ArrowStyles ArrowTail, LineStyles Style, double? CloudIntensity,
		uint Color, uint FillColor, double Thickness, double FillOpacity, bool Locked, string? FontFamily,
		double FontSize, bool TextFrame, uint? TextFrameColor, CalloutAttachment Attachment)
	{
		internal static RevuShapeSpec Capture(int page, string kind, AnnotSpec annotation) => new(page + 1, kind,
			annotation.Id, annotation.Pts.ToArray(), annotation.Text, annotation.Arrow, annotation.ArrowTail,
			annotation.LineStyle, annotation.CloudIntensity, annotation.Color, annotation.FillColor,
			annotation.Thickness, annotation.FillOpacity, annotation.Locked, annotation.FontFamily,
			annotation.FontSize, annotation.TextFrame, annotation.TextFrameColor, annotation.CalloutAttachment);

		internal bool GeometryMatches(AnnotSpec annotation) => Points.Length == annotation.Pts.Count &&
			Points.Zip(annotation.Pts).All(pair => MeasurementGeometry.Distance(pair.First, pair.Second) < .04);

		internal bool PropertiesMatch(AnnotSpec annotation) => Text == annotation.Text && Arrow == annotation.Arrow &&
			ArrowTail == annotation.ArrowTail && Style == annotation.LineStyle && Color == annotation.Color &&
			FillColor == annotation.FillColor && Math.Abs(Thickness - annotation.Thickness) < .001 &&
			Math.Abs(FillOpacity - annotation.FillOpacity) < .001 && Locked == annotation.Locked &&
			FontFamily == annotation.FontFamily && Math.Abs(FontSize - annotation.FontSize) < .01 &&
			TextFrame == annotation.TextFrame && TextFrameColor == annotation.TextFrameColor &&
			Attachment == annotation.CalloutAttachment &&
			Math.Abs((CloudIntensity ?? 1) - (annotation.CloudIntensity ?? 1)) < .001;
	}

	private async Task RunRevuShapeCompatibilityProbeAsync(string directory, string log, string mode)
	{
		string input = Path.Combine(directory, "revu-shapes.pdf");
		if (mode == "generate")
		{
			string path = Path.Combine(directory, "lypdf-shapes.pdf");
			File.Copy(Path.Combine(directory, "neutral-shapes-source.pdf"), path);
			await OpenRevuShapeProbeDocumentAsync(path);
			DrawRevuShapeProbeCallout(cloud: true, new(326, 162), new(92, 67), new(219, 134));
			DrawRevuShapeProbeCallout(cloud: false, new(278, 339), new(99, 250), default);
			CommitSpec(new AnnotSpec
			{
				Type = "polygon", Pts = [new(84, 465), new(298, 465), new(298, 526), new(84, 526)],
				LineStyle = LineStyles.RevisionCloud, CloudIntensity = 1, Thickness = 1.6,
				Subject = "Cloud QA", Author = "Synthetic QA"
			});
			CommitSpec(new AnnotSpec
			{
				Type = "polyline", Pts = [new(459, 560), new(533, 460), new(723, 422), new(725, 505), new(651, 590), new(592, 510)],
				Arrow = ArrowStyles.Filled30, LineStyle = LineStyles.Dash, Thickness = 1.75,
				Subject = "Polyline QA", Author = "Synthetic QA"
			});
			RegionCheck(AnnotsHere.Count == 4 && await SaveCurrentPdfAsync(), "save the four editable shapes for Revu");
			var reread = await ReadRevuShapeProbeDocumentAsync(path);
			RegionCheck(reread.Managed.Length == 4 && reread.External.Length == 0, "reopen the four exported markups in LYPDF");
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, File = path, reread.Managed }));
			return;
		}

		var original = await ReadRevuShapeProbeDocumentAsync(input);
		if (mode == "inspect")
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, File = input,
				original.Managed, original.External }));
			return;
		}

		var rounds = new List<object>();
		for (int round = 1; round <= 2; round++)
		{
			string path = Path.Combine(directory, $"lypdf-revu-round-{round}.pdf");
			File.Copy(input, path);
			await OpenRevuShapeProbeDocumentAsync(path);
			string[] required = ["Cloud+", "Callout", "Cloud", "Polyline"];
			var targets = required.Select(kind =>
			{
				var matches = _s.AnnotsByPage.SelectMany(page => page.Value
					.Where(mark => RevuShapeProbeKind(mark) == kind).Select(mark => (Page: page.Key, Mark: mark))).ToArray();
				RegionCheck(matches.Length == 1 && !matches[0].Mark.Locked, $"found one editable {kind}, got {matches.Length}");
				return (Kind: kind, matches[0].Page, matches[0].Mark);
			}).ToArray();
			var before = targets.Select(target => RevuShapeSpec.Capture(target.Page, target.Kind, target.Mark)).ToArray();

			foreach (var (kind, page, mark) in targets)
			{
				GoToFitPage(page);
				await RegionWaitAsync(() => _page == page && AnnotsHere.Contains(mark), $"open the {kind} page");
				SelectAnnot(mark);
				if (mark.HasCallout)
				{
					var current = mark.Pts.ToArray();
					var frame = TextAnnotationGeometry.Frame(mark);
					PdfPoint center = new((frame[0].X + frame[2].X) * .5, (frame[0].Y + frame[2].Y) * .5);
					prepare(center);
					UpdateRevuShapeDrag(center, center.Offset(13, 9), GeomDrag.CalloutText, kind);
					RegionCheck(MeasurementGeometry.Distance(current[0], mark.Pts[0]) > 6 &&
						current.Skip(3).SequenceEqual(mark.Pts.Skip(3)), $"move {kind} textbox with its target fixed");

					var origin = AnnotationCalloutGeometry.Controls(mark)[1];
					prepare(origin);
					current = mark.Pts.ToArray();
					UpdateRevuShapeDrag(origin, origin.Offset(-8, -6), GeomDrag.Vertex, kind);
					RegionCheck(current.Take(2).SequenceEqual(mark.Pts.Take(2)) &&
						!current.Skip(3).SequenceEqual(mark.Pts.Skip(3)), $"move {kind} control with its text frame fixed");

					BeginInlineText(mark);
					RegionCheck(_inlineTextEditor != null, $"open the {kind} text editor");
					string label = $"{kind} QA {round}";
					SetInlineText(label);
					ResizeInlineText();
					FinishInlineText();
					RegionCheck(mark.Text == label, $"edit {kind} text");
				}
				else
				{
					var current = mark.Pts.ToArray();
					var origin = mark.Type == "polygon" || mark.Type == "polyline" ? mark.Pts[1] : GetHandlePoints(mark)[4];
					prepare(origin);
					UpdateRevuShapeDrag(origin, origin.Offset(12, -7),
						mark.Type == "rect" ? GeomDrag.Resize : GeomDrag.Vertex, kind);
					RegionCheck(!current.SequenceEqual(mark.Pts), $"move the {kind} control point");
					SelectAnnot(mark);
					if (kind == "Cloud")
						PropCloudIntensity.Value = round == 1 ? 1.6 : .75;
					else
					{
						var style = mark.LineStyle == LineStyles.Dash ? LineStyles.Solid : LineStyles.Dash;
						PropLineStyle.SelectedItem = PropLineStyle.Items.OfType<ComboBoxItem>()
							.Single(item => Equals(item.Tag, (int)style));
						RegionCheck(mark.LineStyle == style, "apply the polyline style through its property menu");
					}
					RegionCheck(mark.Pts.Count == current.Length, $"retain the {kind} control point count");
				}
			}

			var expected = targets.Select(target => RevuShapeSpec.Capture(target.Page, target.Kind, target.Mark)).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), $"save LYPDF edit round {round}");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(path);
				var pages = AnnotPdfReader.Read(saved);
				foreach (var expectedMark in expected)
				{
					var matches = pages[expectedMark.Page - 1].Where(mark => mark.Id == expectedMark.Id).ToArray();
					RegionCheck(matches.Length == 1 && expectedMark.Kind == RevuShapeProbeKind(matches[0]) &&
						expectedMark.GeometryMatches(matches[0]) && expectedMark.PropertiesMatch(matches[0]),
						$"reopen {expectedMark.Kind} with its geometry and style after round {round}");
				}
			}
			rounds.Add(new { Round = round, File = path, Before = before, After = expected });
			input = path;
		}
		var cloudHistory = await VerifyRevuCloudPlusHistoryAsync(Path.Combine(directory, "revu-shapes.pdf"), directory);
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, Rounds = rounds, CloudHistory = cloudHistory,
			original.Managed, original.External }));

		void prepare(PdfPoint point) => RegionCheck(InContentBox(ToDip(point)), "edit a point inside the viewport");
	}

	private async Task<object> VerifyRevuCloudPlusHistoryAsync(string source, string directory, string? id = null)
	{
		string path = Path.Combine(directory, "lypdf-cloudplus-undo.pdf");
		File.Copy(source, path);
		await OpenRevuShapeProbeDocumentAsync(path);
		var (page, cloud) = _s.AnnotsByPage.SelectMany(p => p.Value.Select(mark => (p.Key, mark)))
			.Single(pair => pair.mark.Callout == AnnotationCallout.Cloud && (id == null || pair.mark.Id == id));
		GoToFitPage(page);
		await RegionWaitAsync(() => _page == page && AnnotsHere.Contains(cloud), "open the original Cloud+ for deletion");
		int initial = await CountPdfMarkupsAsync();
		SelectAnnotationSet([cloud], cloud);
		DeleteSelectedAnnotationSet();
		RegionCheck(!AnnotsHere.Contains(cloud) && await SaveCurrentPdfAsync(), "save a native Cloud+ deletion");
		int afterDelete = await CountPdfMarkupsAsync();
		RegionCheck(afterDelete == initial - 2, "remove both the leader and its grouped cloud outline");
		RegionCheck(_undo.CanUndo, "keep deletion in the undo stack after save");
		await _undo.UndoAsync();
		RegionCheck(AnnotsHere.Contains(cloud) && await SaveCurrentPdfAsync(), "restore native Cloud+ through undo");
		int afterUndo = await CountPdfMarkupsAsync();
		var reopened = await ReadRevuShapeProbeDocumentAsync(path);
		RegionCheck(afterUndo == initial && reopened.Managed.Count(item => item.Id == cloud.Id && item.Kind == "Cloud+") == 1,
			"reopen the restored group as a single editable Cloud+");
		return new { InitialObjects = initial, AfterDelete = afterDelete, AfterUndo = afterUndo, File = path };

		async Task<int> CountPdfMarkupsAsync()
		{
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(path);
				nint loaded = PdfiumNative.FPDF_LoadPageMetadata(saved.DocPtr, page);
				RegionCheck(loaded != 0, "load the Cloud+ page metadata");
				try { return PdfiumNative.FPDFPage_GetAnnotCount(loaded); }
				finally { PdfiumNative.FPDF_ClosePage(loaded); }
			}
		}
	}

	private static string RevuShapeProbeKind(AnnotSpec annotation) =>
		annotation.HasCallout ? (annotation.Callout == AnnotationCallout.Cloud ? "Cloud+" : "Callout") :
		RevisionCloudGeometry.IsCloud(annotation) ? "Cloud" :
		annotation.Type == "polyline" && annotation.Measurement == null ? "Polyline" : annotation.Type;

	private async Task OpenRevuShapeProbeDocumentAsync(string path)
	{
		RegionCheck(await OpenPdfAsync(path), $"open {Path.GetFileName(path)}");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Select);
		SetAnnotTool(null);
		GoToFitPage(0);
		await SetContentSnapEnabledAsync(enabled: false);
		_gridSnapEnabled = false;
		await RegionWaitAsync(() => _page == 0 && _s.BookmarkReadOperations == 0 && Scroller.ActualWidth > 100,
			"realize the reading surface and finish loading bookmarks");
	}

	private void UpdateRevuShapeDrag(PdfPoint origin, PdfPoint target, GeomDrag expected, string kind)
	{
		RegionCheck(TryBeginGeomDrag(ToDip(origin)) && _geomDrag == expected && UpdateGeomDrag(ToDip(target)),
			$"drag the {kind} geometry through the reading surface");
		EndGeomDrag(ToDip(target));
	}

	private void DrawRevuShapeProbeCallout(bool cloud, PdfPoint textOrigin, PdfPoint target, PdfPoint farCorner)
	{
		var mark = new AnnotSpec
		{
			Type = "text", Callout = cloud ? AnnotationCallout.Cloud : AnnotationCallout.Arrow,
			Arrow = cloud ? ArrowStyles.None : ArrowStyles.Hollow, FontFamily = "Arial", FontSize = 16,
			Text = cloud ? "Cloud reference" : "Arrow reference", Subject = cloud ? "Cloud+" : "Callout",
			Author = "Synthetic QA", Color = cloud ? 0xff202020 : 0xffe00000,
			Thickness = 1.4, TextFrame = cloud, TextFrameColor = cloud ? 0u : null, TextBoxMinWidth = 165,
			TextBoxMinHeight = 35, FillColor = cloud ? 0xffffff75 : 0u, FillOpacity = cloud ? .7 : 1,
			Pts = [textOrigin, textOrigin, target, target], CloudIntensity = cloud ? 1 : null
		};
		if (cloud)
			mark.Pts.Add(farCorner);
		RegionCheck(RegenerateText(mark), "shape the reference label");
		TextAnnotationGeometry.PlaceFrameAtOrigin(mark, textOrigin);
		AnnotationCalloutGeometry.SetAttachment(mark, CalloutAttachment.Left, AnnotationCalloutGeometry.DefaultLandingLength);
		CommitSpec(mark);
	}

	private static async Task<(RevuShapeSpec[] Managed, object[] External)> ReadRevuShapeProbeDocumentAsync(string path)
	{
		using (await PdfiumGate.EnterAsync())
		{
			using var document = new PdfDocument(path);
			var managed = AnnotPdfReader.Read(document).SelectMany(page => page.Value.Select(mark =>
				RevuShapeSpec.Capture(page.Key, RevuShapeProbeKind(mark), mark))).ToArray();
			var external = document.ReadExternalAnnotations().Select(item => (object)new { Page = item.Page + 1,
				item.Subtype, item.Subject }).ToArray();
			return (managed, external);
		}
	}
}
#endif
