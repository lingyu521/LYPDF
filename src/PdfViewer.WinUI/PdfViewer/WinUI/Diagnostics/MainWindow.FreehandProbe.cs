#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using Polyline = Microsoft.UI.Xaml.Shapes.Polyline;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record PenCase(string Name, string Id, PdfPoint[] Input, PdfPoint[] Points);

	private async Task VerifyFreehandAsync(string directory, string log)
	{
		string output = Path.Combine(directory, "freehand-output.pdf");
		File.Copy(Path.Combine(directory, "freehand.pdf"), output);
		await OpenRevuShapeProbeDocumentAsync(output);
		RegionCheck(AnnotsHere.Count == 0, "start on an unmarked page");
		var (width, height) = _doc!.GetPageSize(_page);
		RegionCheck(width >= 510 && height >= 680, "use a portrait A4 fixture with room for all strokes");
		double scale = DrawingPixelsPerPoint;
		var cases = new List<PenCase>();
		var checks = new List<string>();

		await Draw("arc", Enumerable.Range(0, 361).Select(i =>
		{
			double t = i * Math.PI / 360;
			double r = 185 + .7 * Math.Sin(i * 2.2);
			return new PdfPoint(292 - r * Math.Cos(t), 260 - r * Math.Sin(t));
		}).ToArray());
		await Draw("diagonal", Enumerable.Range(0, 421)
			.Select(i => new PdfPoint(80 + i, 330 + Math.Round(i / 3.0))).ToArray());
		await Draw("hook", [new(100, 550), new(100, 596), new(100, 670), new(184, 670), new(474, 670)]);
		RegionCheck(cases[^1].Points.Contains(new PdfPoint(100, 670)), "preserve the right angle");
		await VerifyWholeStrokeEditing(cases[0]);
		RegionCheck(await SaveCurrentPdfAsync(), "save ink through the document command");
		await CloseSessionAsync(_s, true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => AnnotsHere.Count == cases.Count &&
			cases.All(item => RenderedHighlightBands(item.Id).OfType<Polyline>().Any()), "reopen and render all strokes");
		foreach (var item in cases)
		{
			VerifyStroke(item, "reopen");
			VerifySelection(item, "reopen");
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = output, Page = 0, PixelsPerPoint = scale, Cases = cases, Checks = checks
		}));

		async Task Draw(string name, PdfPoint[] input)
		{
			SetAnnotTool("pen");
			RegionCheck(AnnotPointerPressed((input[0].X, input[0].Y)), "start " + name);
			foreach (var p in input.Skip(1))
				AnnotPointerMoved((p.X, p.Y));
			PenPreviewFrame(null, new object());
			var draft = BuildPenSpec() ?? throw new InvalidOperationException("no ink draft for " + name);
			var points = draft.Pts.ToArray();
			RegionCheck(points[0].Equals(input[0]) && points[^1].Equals(input[^1]), "preserve endpoints " + name);
			RegionCheck(_penPreview != null && AnnotLayer.Children.Contains(_penPreview) &&
				Matches(_penPreview, points), "preview matches draft " + name);
			checks.Add("preview " + name);
			AnnotPointerReleased((input[^1].X, input[^1].Y));
			RegionCheck(_penPreview == null && !_penPreviewPending && AnnotsHere.Count == cases.Count + 1,
				"replace preview with one stroke " + name);
			var item = new PenCase(name, AnnotsHere[^1].Id, input, points);
			VerifyStroke(item, "commit");
			SetAnnotTool(null);
			await _undo.UndoAsync();
			RegionCheck(AnnotsHere.Count == cases.Count && AnnotsHere.All(a => a.Id != item.Id), "undo " + name);
			checks.Add("undo " + name);
			await _undo.RedoAsync();
			VerifyStroke(item, "redo");
			cases.Add(item);
		}

		void VerifyStroke(PenCase item, string stage)
		{
			AnnotSpec mark = AnnotsHere.Single(a => a.Id == item.Id);
			var mid = item.Points[item.Points.Length / 2];
			string label = stage + " " + item.Name;
			RegionCheck(mark.Type == "pen" && mark.Pts.SequenceEqual(item.Points) && HitTestOne(mark, mid.X, mid.Y),
				"geometry and hit test " + label);
			RegionCheck(Matches(RenderedHighlightBands(mark.Id).OfType<Polyline>().Single(), item.Points),
				"rendered vertices " + label);
			checks.Add(label);
		}

		void VerifySelection(PenCase item, string stage)
		{
			var mark = AnnotsHere.Single(a => a.Id == item.Id);
			SelectAnnot(mark);
			string label = stage + " " + item.Name;
			RegionCheck(RenderedHighlightBands("seladorn") is
				[Microsoft.UI.Xaml.Shapes.Rectangle { IsHitTestVisible: false, StrokeDashArray.Count: > 0 }],
				"only a dashed selection frame " + label);
			RegionCheck(GetHandlePoints(mark).Length == 0 && item.Points.All(p =>
				HitTestVertex(ToDip(p)) < 0 && HitTestHandle(ToDip(p)) < 0 && !AnnotationEditControlAt(ToDip(p))),
				"no hidden editing handles " + label);
			checks.Add("frame only " + label);
		}

		async Task VerifyWholeStrokeEditing(PenCase item)
		{
			VerifySelection(item, "before save");
			var start = item.Points[item.Points.Length / 2];
			UpdateRevuShapeDrag(start, start.Offset(12, 8), GeomDrag.Move, "whole stroke");
			var moved = AnnotsHere.Single(a => a.Id == item.Id);
			RegionCheck(moved.Pts.Count == item.Points.Length && moved.Pts.Zip(item.Points)
				.All(pair => Distance(pair.First, pair.Second.Offset(12, 8)) < .01), "move all samples together");
			await _undo.UndoAsync();
			VerifyStroke(item, "undo move");
			SelectAnnot(AnnotsHere.Single(a => a.Id == item.Id));
			DeleteSelected();
			RegionCheck(AnnotsHere.Count == cases.Count - 1 && AnnotsHere.All(a => a.Id != item.Id), "delete one whole stroke");
			await _undo.UndoAsync();
			VerifyStroke(item, "undo delete");
		}

		static bool Matches(Polyline line, PdfPoint[] points)
		{
			if (line.Points.Count != points.Length)
				return false;
			for (int i = 0; i < points.Length; i++)
				if (Math.Abs(line.Points[i].X * .75 - points[i].X) > .0001 ||
					Math.Abs(line.Points[i].Y * .75 - points[i].Y) > .0001)
					return false;
			return true;
		}
	}
}
#endif
