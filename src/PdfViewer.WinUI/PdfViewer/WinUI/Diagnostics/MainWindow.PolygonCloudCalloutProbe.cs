#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private static readonly CalloutAttachment[] PolygonProbeSides =
		[CalloutAttachment.Top, CalloutAttachment.Bottom, CalloutAttachment.Right, CalloutAttachment.Left];

	private async Task RunPolygonCloudCalloutProbeAsync(string directory, string log, string mode)
	{
		if (mode == "generate")
		{
			await GeneratePolygonCloudCalloutProbeAsync(directory, log);
			return;
		}

		string source = Path.Combine(directory, "revu-polygon-cloudplus.pdf");
		var initial = await ReadRevuShapeProbeDocumentAsync(source);
		if (mode == "inspect")
		{
			var polygons = initial.Managed.Where(IsPolygonCloud).ToArray();
			RegionCheck(polygons.Length != 0, "recognize a native polygon Cloud+ as editable");
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode,
				File = source, Polygons = polygons, initial.Managed, initial.External }));
			return;
		}

		var initialMark = initial.Managed.FirstOrDefault(IsPolygonCloud);
		RegionCheck(initialMark != null, "recognize the irregular Revu Cloud+ instead of an external or rectangular mark");
		var id = initialMark!.Id;
		var rounds = new List<object>();
		string input = source;
		for (int round = 1; round <= 2; round++)
		{
			string path = Path.Combine(directory, $"lypdf-polygon-round-{round}.pdf");
			File.Copy(input, path);
			await OpenRevuShapeProbeDocumentAsync(path);
			int page = initialMark.Page - 1;
			GoToFitPage(page);
			var mark = _s.AnnotsByPage[page].Single(item => item.Id == id);
			await RegionWaitAsync(() => _page == page && AnnotsHere.Contains(mark), "realize the polygon Cloud+ page");
			RegionCheck(mark.HasPolygonCloud && !mark.Locked, "open the selected polygon as an unlocked Cloud+");
			var before = RevuShapeSpec.Capture(page, "Cloud+", mark);
			VerifyPolygonVertexDrag(mark, vertex: 0, delta: new(-6, -5), snap: false);
			VerifyPolygonTextDrag(mark);
			VerifyCalloutDockSide(mark, round == 1 ? CalloutAttachment.Top : CalloutAttachment.Left);

			SelectAnnot(mark);
			BeginInlineText(mark);
			RegionCheck(_inlineTextEditor != null && _inlineCalloutVisual != null, "edit an imported polygon Cloud+ label inline");
			string label = $"Polygon Cloud+ QA round {round}";
			SetInlineText(label);
			ResizeInlineText();
			FinishInlineText();
			RegionCheck(mark.Text == label, "apply the edited Cloud+ text");
			var after = RevuShapeSpec.Capture(page, "Cloud+", mark);
			RegionCheck(await SaveCurrentPdfAsync(), "save the native Cloud+ edit");
			await VerifyPolygonRoundtripAsync(path, [after], checkDock: true);
			rounds.Add(new { Round = round, File = path, Before = before, After = after });
			input = path;
		}

		var history = await VerifyRevuCloudPlusHistoryAsync(source, directory, id);
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, File = input,
			Rounds = rounds, History = history, initial.Managed, initial.External }));

		static bool IsPolygonCloud(RevuShapeSpec item) => item.Kind == "Cloud+" && item.Points.Length >= 6;
	}

	private async Task GeneratePolygonCloudCalloutProbeAsync(string directory, string log)
	{
		string path = Path.Combine(directory, "lypdf-polygon-cloudplus.pdf");
		File.Copy(Path.Combine(directory, "neutral-shapes-source.pdf"), path);
		await OpenRevuShapeProbeDocumentAsync(path);

		PdfPoint[] vertices = [new(60, 80), new(161, 55), new(185, 153), new(141, 153),
			new(128, 107), new(60, 154)];
		AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
		Pick(vertices[0]);
		Pick(vertices[1].Offset(8, 11));
		RegionCheck(TryUndoAnnotationDraft() && _polyPts.Count == 1, "undo a polygon draft point");
		foreach (var vertex in vertices.Skip(1))
			Pick(vertex);
		AnnotPointerMoved((174, 186));
		RefreshMultiPointPreview();
		RegionCheck(_multiPointPreview?.Children.Count > 0 && _polyPts.Count == vertices.Length, "show the polygon sketch at its live vertices");
		Scroller.Focus(FocusState.Programmatic);
		RegionCheck(TryHandleAnnotationDrawingEnter() && _calloutCloudReady, "close the polygon through the drawing Enter command");
		Pick(new(242, 121));
		var polygon = FinishText("Polygon Cloud+");
		RegionCheck(polygon.HasPolygonCloud && AnnotationCalloutGeometry.CloudCorners(polygon).SequenceEqual(vertices) &&
			!AnnotationCalloutGeometry.CloudShape(polygon).HasFillContent, "commit a closed, hollow polygon Cloud+ with the clicked corners");

		VerifyPolygonVertexDrag(polygon, vertex: 0, delta: new(7, 8), snap: true);
		VerifyPolygonVertexCommands(polygon);
		VerifyPolygonTextDrag(polygon);

		AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
		Pick(new(460, 85), ctrl: true);
		AnnotPointerMoved((558, 157));
		AnnotPointerReleased((558, 157));
		Pick(new(608, 136));
		var rectangle = FinishText("Rectangle Cloud+");
		RegionCheck(rectangle.HasCallout && !rectangle.HasPolygonCloud && rectangle.Pts.Count == 5 &&
			AnnotationCalloutGeometry.CloudCorners(rectangle).Length == 4, "preserve the Ctrl-drag rectangle drawing path");

		AnnotTool_Click(TglAnnotCallout, new RoutedEventArgs());
		Pick(new(107, 303));
		Pick(new(245, 370));
		var arrow = FinishText("Arrow Callout");
		RegionCheck(arrow is { Callout: AnnotationCallout.Arrow, Arrow: ArrowStyles.Hollow }, "keep the arrow Callout drawing path");

		AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
		Pick(new(489, 290));
		Pick(new(560, 300));
		CancelMultiPointAnnotation();
		RegionCheck(_polyPts.Count == 0 && !_calloutCloudReady && StampGhostLayer.Children.Count == 0 &&
			AnnotsHere.Count == 3, "cancel the polygon draft without adding a markup");
		SetAnnotTool(null);

		var sides = new List<object>();
		foreach (var side in PolygonProbeSides)
		{
			VerifyCalloutDockSide(polygon, side);
			VerifyCalloutDockSide(rectangle, side);
			VerifyCalloutDockSide(arrow, side);
			var expected = new[] { polygon, rectangle, arrow }.Select(mark => RevuShapeSpec.Capture(0,
				RevuShapeProbeKind(mark), mark)).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), $"save the {side} callout landing");
			await VerifyPolygonRoundtripAsync(path, expected, checkDock: true);
			string evidence = Path.Combine(directory, $"lypdf-landing-{side.ToString().ToLowerInvariant()}.pdf");
			File.Copy(path, evidence);
			sides.Add(new { Side = side.ToString(), File = evidence, Count = expected.Length });
		}

		var reopened = await ReadRevuShapeProbeDocumentAsync(path);
		RegionCheck(reopened.Managed.Length == 3 && reopened.External.Length == 0, "save three editable source markups for Revu");
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = "generate", File = path,
			Sides = sides, reopened.Managed, reopened.External, PolygonVertexCount = vertices.Length,
			PolygonSnap = true, AddAndRemoveVertex = true, TextTargetFixed = true, Cancel = true, DraftUndo = true }));

		void Pick(PdfPoint point, bool ctrl = false) =>
			RegionCheck(AnnotPointerPressed((point.X, point.Y), ctrl), "pick the active annotation tool point");

		AnnotSpec FinishText(string text)
		{
			RegionCheck(_inlineTextEditor != null && _inlineCalloutVisual != null, "see the leader while editing the text");
			SetInlineText(text);
			ResizeInlineText();
			FinishInlineText();
			RegionCheck(_inlineCalloutVisual == null, "finish the inline callout after accepting its label");
			var mark = AnnotsHere.Last();
			mark.Author = "Synthetic QA";
			return mark;
		}
	}

	private void VerifyPolygonVertexDrag(AnnotSpec mark, int vertex, PdfPoint delta, bool snap)
	{
		var before = AnnotationCalloutGeometry.CloudCorners(mark);
		var initialFrame = TextAnnotationGeometry.Frame(mark).ToArray();
		int index = vertex + 1;
		var origin = AnnotationCalloutGeometry.Controls(mark)[index];
		var target = origin.Offset(delta.X, delta.Y);
		const double gridPoints = 10;
		_gridSpacingMillimetres = gridPoints / 2.834645669291339;
		_gridSnapEnabled = snap;
		try
		{
			SelectAnnot(mark);
			RegionCheck(HitTestVertex(ToDip(origin)) == index, "hit the polygon Cloud+ vertex control");
			UpdateRevuShapeDrag(origin, target, GeomDrag.Vertex, "polygon Cloud+ vertex");
		}
		finally { _gridSnapEnabled = false; }

		var expected = snap ? CadDrawingMath.SnapGrid(target, gridPoints) : target;
		var after = AnnotationCalloutGeometry.CloudCorners(mark);
		RegionCheck(MeasurementGeometry.Distance(after[vertex], expected) < .15 &&
			MeasurementGeometry.Distance(before[vertex], after[vertex]) > 1 && before.Length == after.Length &&
			before.Where((_, slot) => slot != vertex).SequenceEqual(after.Where((_, slot) => slot != vertex)) &&
			TextAnnotationGeometry.Frame(mark).SequenceEqual(initialFrame), "move only the specified polygon vertex and keep the text frame fixed");
	}

	private void VerifyPolygonTextDrag(AnnotSpec mark)
	{
		var priorVertices = AnnotationCalloutGeometry.CloudCorners(mark);
		var frame = TextAnnotationGeometry.Frame(mark);
		var center = new PdfPoint((frame[0].X + frame[2].X) * .5, (frame[0].Y + frame[2].Y) * .5);
		var original = mark.Pts[0];
		SelectAnnot(mark);
		UpdateRevuShapeDrag(center, center.Offset(10, 8), GeomDrag.CalloutText, "polygon Cloud+ text frame");
		RegionCheck(MeasurementGeometry.Distance(original, mark.Pts[0]) > 5 &&
			priorVertices.SequenceEqual(AnnotationCalloutGeometry.CloudCorners(mark)), "move the text with all polygon vertices stationary");
	}

	private void VerifyPolygonVertexCommands(AnnotSpec mark)
	{
		var before = AnnotationCalloutGeometry.CloudCorners(mark);
		var closingEdge = new PdfPoint((before[0].X + before[^1].X) * .5, (before[0].Y + before[^1].Y) * .5);
		SelectAnnot(mark);
		RegionCheck(ChangeAnnotationVertex(NewAnnotationVertexContext(mark, closingEdge), remove: false),
			"insert a node on the polygon Cloud+ closing edge via the vertex command");
		var after = AnnotationCalloutGeometry.CloudCorners(mark);
		RegionCheck(after.Length == before.Length + 1 && after.Take(before.Length).SequenceEqual(before) &&
			MeasurementGeometry.Distance(after[^1], closingEdge) < .01, "retain every existing vertex and append the new closing-edge node");
		RegionCheck(ChangeAnnotationVertex(NewAnnotationVertexContext(mark, after[^1]), remove: true) &&
			AnnotationCalloutGeometry.CloudCorners(mark).SequenceEqual(before), "remove only the added polygon vertex");
	}

	private void VerifyCalloutDockSide(AnnotSpec mark, CalloutAttachment side)
	{
		var frame = TextAnnotationGeometry.Frame(mark);
		var edge = side switch
		{
			CalloutAttachment.Top => (0, 1),
			CalloutAttachment.Right => (1, 2),
			CalloutAttachment.Bottom => (2, 3),
			_ => (3, 0)
		};
		var target = new PdfPoint((frame[edge.Item1].X + frame[edge.Item2].X) * .5,
			(frame[edge.Item1].Y + frame[edge.Item2].Y) * .5);
		int control = AnnotationCalloutGeometry.AttachmentControlIndex(mark);
		var before = mark.Pts.Skip(3).ToArray();
		SelectAnnot(mark);
		if (mark.CalloutAttachment != side)
		{
			var origin = AnnotationCalloutGeometry.Controls(mark)[control];
			RegionCheck(HitTestVertex(ToDip(origin)) == control, "hit the attachment grip for the current side");
			UpdateRevuShapeDrag(origin, target, GeomDrag.Vertex, $"callout attachment {side}");
		}
		RegionCheck(mark.CalloutAttachment == side && mark.Pts.Skip(3).SequenceEqual(before), "attach the leader without changing its target");

		var leader = AnnotationCalloutGeometry.Leader(mark);
		RegionCheck(MeasurementGeometry.Distance(leader[0], target) < .08, $"dock at the {side} midpoint");
		VerifyOrthogonalLanding(mark, side);
		double length = MeasurementGeometry.Distance(leader[0], leader[1]);
		var adjustment = side switch
		{
			CalloutAttachment.Top => new PdfPoint(7, -9), CalloutAttachment.Bottom => new PdfPoint(7, 9),
			CalloutAttachment.Right => new PdfPoint(9, -7), _ => new PdfPoint(-9, 7)
		};
		UpdateRevuShapeDrag(leader[1], leader[1].Offset(adjustment.X, adjustment.Y), GeomDrag.Vertex, "callout landing length");
		var updated = AnnotationCalloutGeometry.Leader(mark);
		RegionCheck(MeasurementGeometry.Distance(updated[0], updated[1]) > length + 5 &&
			mark.Pts.Skip(3).SequenceEqual(before), "lengthen the orthogonal landing without moving the target");
		VerifyOrthogonalLanding(mark, side);
	}

	private static async Task VerifyPolygonRoundtripAsync(string path, IReadOnlyList<RevuShapeSpec> expected, bool checkDock)
	{
		using (await PdfiumGate.EnterAsync())
		{
			using var document = new PdfDocument(path);
			var pages = AnnotPdfReader.Read(document);
			foreach (var item in expected)
			{
				var mark = pages[item.Page - 1].Single(candidate => candidate.Id == item.Id);
				RegionCheck(item.GeometryMatches(mark) && item.PropertiesMatch(mark), "reopen the same callout geometry and editable properties");
				if (checkDock)
					VerifyOrthogonalLanding(mark, item.Attachment);
			}
		}
	}

	private static void VerifyOrthogonalLanding(AnnotSpec mark, CalloutAttachment side)
	{
		var leader = AnnotationCalloutGeometry.Leader(mark);
		RegionCheck(leader.Length == 3, "draw the callout as one landing and one leader segment");
		double x = leader[1].X - leader[0].X, y = leader[1].Y - leader[0].Y;
		bool aligned = side switch
		{
			CalloutAttachment.Top => Math.Abs(x) < .001 && y < -1,
			CalloutAttachment.Bottom => Math.Abs(x) < .001 && y > 1,
			CalloutAttachment.Right => Math.Abs(y) < .001 && x > 1,
			CalloutAttachment.Left => Math.Abs(y) < .001 && x < -1,
			_ => false
		};
		RegionCheck(aligned, $"keep the {side} landing on its outward page axis");
	}
}
#endif
