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
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record CurveProbeMark(string Id, string Kind, AnnotationArc? Arc, AnnotationCurveSegment[] Segments,
		PdfPoint[] Vertices, uint Fill, string? Text);

	private async Task RunCurveAnnotationProbeAsync(string directory, string log, string mode)
	{
		string source = Path.Combine(directory, "curve-input.pdf");
		if (mode == "arc-handles")
		{
			await RunArcHandleParityProbeAsync(directory, source, log);
			return;
		}
		if (mode == "controls")
		{
			await RunCurveControlParityProbeAsync(directory, source, log);
			return;
		}
		if (mode == "generate")
		{
			string path = Path.Combine(directory, "lypdf-curves.pdf");
			File.Copy(source, path);
			await OpenRevuShapeProbeDocumentAsync(path);
			GoToFitPage(0);
			await RegionWaitAsync(() => _page == 0 && InContentBox(ToDip(new PdfPoint(230, 210))),
				"show the synthetic curve sheet");

			Draw(CircularArcTool, "Create circular arc", new(310, 214), new(345, 139), new(417, 119));
			Draw(EllipticalArcTool, "Create ellipse arc", new(55, 110), new(227, 222), new(99, 113), new(58, 190));
			Draw(SectorArcTool, "Create filled sector", new(551, 216), new(568, 148), new(672, 111));
			Draw("polyline", "Create polyline", new(55, 395), new(111, 318), new(151, 362), new(206, 304));
			Draw("polygon", "Create polygon", new(310, 385), new(353, 317), new(440, 330), new(459, 405), new(368, 423));

			SetAnnotTool(CloudCalloutTool);
			foreach (var vertex in new PdfPoint[] { new(535, 380), new(554, 325), new(620, 302), new(645, 365), new(589, 393) })
				RegionCheck(AnnotPointerPressed((vertex.X, vertex.Y)), "pick a Cloud+ outline point");
			FinishCalloutCloudPolygon();
			RegionCheck(_calloutCloudReady && AnnotPointerPressed((628, 398)) && _inlineTextEditor != null,
				"place a curved Cloud+ label using the drawing tool");
			SetInlineText("Curve reference");
			ResizeInlineText();
			FinishInlineText();
			RegionCheck(AnnotsHere.Count == 6, "commit the Cloud+ markup");
			SetAnnotTool(null);

			foreach (var mark in AnnotsHere)
			{
				mark.Author = "Synthetic QA";
				if (!AnnotationCurveGeometry.Supports(mark))
					continue;
				SelectAnnot(mark);
				var anchors = AnnotationCurveGeometry.Vertices(mark);
				var middle = new PdfPoint((anchors[0].X + anchors[1].X) * .5, (anchors[0].Y + anchors[1].Y) * .5);
				ChangeAnnotationCurve(NewAnnotationVertexContext(mark, middle), 0, curved: true);
				RegionCheck(mark.CurveSegments is { Count: 1 },
					"convert edge 1 using the shape context menu command");
				ChangeAnnotationCurve(NewAnnotationVertexContext(mark, middle), 0, curved: false);
				RegionCheck(mark.CurveSegments is not { Count: > 0 }, "return the edge to a straight segment");
				ChangeAnnotationCurve(NewAnnotationVertexContext(mark, middle), 0, curved: true);
				RegionCheck(mark.CurveSegments is { Count: 1 },
					"restore an editable Bézier segment using the menu command");
				if (mark.Type == "polyline")
				{
					ChangeAnnotationCurve(NewAnnotationVertexContext(mark, VertexMidpoint(anchors, 1)), 1, curved: true);
					RegionCheck(mark.CurveSegments is { Count: 2 }, "join two converted segments at a single editable node");
				}
				if (mark.Type == "polygon")
				{
					ChangeAnnotationControlPoint(NewAnnotationVertexContext(mark, anchors[3]), 3, curved: true);
					RegionCheck(mark.CurveSegments is { Count: 3 }, "exercise a smooth node and one-sided neighboring grips");
				}
			}
			VerifyCurveTestCoverage(AnnotsHere);
			await DragCurveProbeControlsAsync(AnnotsHere, 1);
			var expected = AnnotsHere.Select(CaptureCurveProbeMark).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), "save all six curves through the normal document command");
			var reopened = await ReadCurveProbeDocumentAsync(path);
			VerifyCurveProbeReopen(expected, reopened.Managed);
			RegionCheck(reopened.External == 0, "reopen without falling back to external geometry");
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, File = path,
				reopened.Managed, reopened.External }));

			void Draw(string tool, string message, params PdfPoint[] points)
			{
				int count = AnnotsHere.Count;
				SetAnnotTool(tool);
				foreach (var point in points)
					RegionCheck(AnnotPointerPressed((point.X, point.Y)), message);
				if (tool is "polyline" or "polygon")
				{
					Scroller.Focus(FocusState.Programmatic);
					RegionCheck(TryHandleAnnotationDrawingEnter(), "finish the multi-point draft");
				}
				RegionCheck(AnnotsHere.Count == count + 1, message);
			}

			static PdfPoint VertexMidpoint(IReadOnlyList<PdfPoint> points, int edge) =>
				new((points[edge].X + points[edge + 1].X) / 2, (points[edge].Y + points[edge + 1].Y) / 2);
			return;
		}

		var original = await ReadCurveProbeDocumentAsync(source);
		if (mode == "inspect")
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode,
				original.Managed, original.External }));
			return;
		}
		RegionCheck(original.Managed.Length == 6 && original.External == 0,
			$"recognize six editable objects (managed {original.Managed.Length}, external {original.External})");
		var rounds = new List<object>();
		for (int round = 1; round <= 2; round++)
		{
			string path = Path.Combine(directory, $"lypdf-curves-round-{round}.pdf");
			File.Copy(source, path);
			await OpenRevuShapeProbeDocumentAsync(path);
			GoToFitPage(0);
			await RegionWaitAsync(() => _page == 0 && InContentBox(ToDip(new PdfPoint(230, 210))),
				"render the six curve types");
			VerifyCurveTestCoverage(AnnotsHere);
			RegionCheck(AnnotsHere.Count == 6 && AnnotsHere.All(mark => !mark.Locked), "open all six curves for editing");
			await DragCurveProbeControlsAsync(AnnotsHere, round);
			var expected = AnnotsHere.Select(CaptureCurveProbeMark).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), "save the dragged controls through the normal document command");
			var reopened = await ReadCurveProbeDocumentAsync(path);
			VerifyCurveProbeReopen(expected, reopened.Managed);
			RegionCheck(reopened.External == 0, "all six objects remain editable after saving");
			rounds.Add(new { Round = round, File = path, reopened.Managed, reopened.External });
			source = path;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = mode, File = source,
			original.Managed, original.External, Rounds = rounds }));
	}

	private async Task RunCurveControlParityProbeAsync(string directory, string source, string log)
	{
		string path = Path.Combine(directory, "lypdf-control-edits.pdf");
		File.Copy(source, path);
		await OpenRevuShapeProbeDocumentAsync(path);
		GoToFitPage(0);
		await RegionWaitAsync(() => _page == 0 && InContentBox(ToDip(new PdfPoint(230, 210))),
			"display the Revu-authored control-point sheet");
		VerifyCurveTestCoverage(AnnotsHere);
		RegionCheck(AnnotsHere.Count == 6 && AnnotsHere.All(mark => !mark.Locked), "read editable native Revu objects");
		RegionCheck(AnnotsHere.Count(mark => mark.Arc is { IsCircular: true }) == 2,
			"recover exact circle geometry for the Revu circle and sector");
		var polyline = AnnotsHere.Single(mark => mark.Type == "polyline");
		SelectAnnot(polyline);
		var anchor = polyline.Pts[1];
		var original = Pair();
		RegionCheck(Opposite(anchor, original.In, original.Out), "import two opposed Revu handles");

		var mid = new PdfPoint((polyline.Pts[2].X + polyline.Pts[3].X) / 2, (polyline.Pts[2].Y + polyline.Pts[3].Y) / 2);
		var menu = new MenuFlyout();
		AddCurveEdgeCommands(menu, NewAnnotationVertexContext(polyline, mid));
		RegionCheck(menu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == ArcSegmentCommand(true)),
			"show the Arc Segment command on a straight edge");
		var nodeMenu = new MenuFlyout();
		AddCurveEdgeCommands(nodeMenu, NewAnnotationVertexContext(polyline, anchor));
		RegionCheck(nodeMenu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == UiText.L("将控制点转换为折角")),
			"show the separate corner conversion at a smooth node");

		SetCursorMode(CursorMode.Hand);
		Drag(CurveHandleBase + 2, original.Out.Offset(3, -18));
		var linked = Pair();
		RegionCheck(Opposite(anchor, linked.In, linked.Out) &&
			Math.Abs(MeasurementGeometry.Distance(anchor, original.In) - MeasurementGeometry.Distance(anchor, linked.In)) < .05 &&
			!linked.In.Equals(original.In), "linked drag rotates the other handle and preserves its length in Hand mode");

		Drag(CurveHandleBase + 2, linked.Out.Offset(0, 23), independent: true);
		var detached = Pair();
		RegionCheck(detached.In.Equals(linked.In) && !Opposite(anchor, detached.In, detached.Out),
			"Ctrl edits one handle and leaves its opposite unchanged");

		Drag(CurveHandleBase + 2, anchor.Offset(30, 12), angleSnap: true);
		var snapped = Pair();
		var from = ToDip(anchor);
		var to = ToDip(snapped.Out);
		double angle = Math.Atan2(to.Y - from.Y, to.X - from.X) / (Math.PI / 4);
		RegionCheck(Math.Abs(angle - Math.Round(angle)) < .001 && snapped.In.Equals(detached.In),
			"Shift constrains the drag direction to a 45-degree increment");

		var anchorBefore = polyline.Pts[1];
		var start = ToDip(anchorBefore);
		var end = ToDip(anchorBefore.Offset(5, -9));
		RegionCheck(TryBeginGeomDrag(start, curveControlOverride: false) && _geomVertex == 1 &&
			UpdateGeomDrag(end, curveAngleSnapOverride: false), "drag the anchor instead of panning");
		EndGeomDrag();
		var moved = Pair();
		var shift = new PdfPoint(polyline.Pts[1].X - anchorBefore.X, polyline.Pts[1].Y - anchorBefore.Y);
		RegionCheck(MeasurementGeometry.Distance(anchorBefore, polyline.Pts[1]) > 3 &&
			MeasurementGeometry.Distance(moved.In, snapped.In.Offset(shift.X, shift.Y)) < .04 &&
			MeasurementGeometry.Distance(moved.Out, snapped.Out.Offset(shift.X, shift.Y)) < .04,
			"anchor drag translates both active handles by the same distance");
		var nextAnchor = polyline.Pts[2];
		ChangeAnnotationCurve(NewAnnotationVertexContext(polyline, mid), 2, curved: true);
		var cuspBefore = SegmentPair(1, 2);
		RegionCheck(Opposite(nextAnchor, cuspBefore.In, nextAnchor.Offset(
			nextAnchor.X - cuspBefore.Out.X, nextAnchor.Y - cuspBefore.Out.Y)),
			"converted edge projects its handle on the same side at an existing cusp");
		Drag(CurveHandleBase + 4, cuspBefore.Out.Offset(12, 3));
		var cuspAfter = SegmentPair(1, 2);
		RegionCheck(Opposite(nextAnchor, cuspAfter.In, cuspAfter.Out) &&
			Math.Abs(MeasurementGeometry.Distance(nextAnchor, cuspBefore.In) -
				MeasurementGeometry.Distance(nextAnchor, cuspAfter.In)) < .05,
			"normal drag from parallel grips places them opposite without changing the other length");

		SetCursorMode(CursorMode.Select);
		var polygon = AnnotsHere.Single(mark => mark.Type == "polygon");
		SelectAnnot(polygon);
		var corner = ToDip(polygon.Pts[2]);
		RegionCheck(!AnnotationCurveGeometry.HasCurvedVertex(polygon, 2), "start with a one-sided adjacent curve");
		RegionCheck(TryBeginGeomDrag(corner, curveControlOverride: true) && _geomVertex == 2,
			"Ctrl selects a geometry control instead of toggling whole-object selection");
		EndGeomDrag();
		RegionCheck(AnnotationCurveGeometry.HasCurvedVertex(polygon, 2), "Ctrl click converts the corner to a curve");
		await _undo.UndoAsync();
		RegionCheck(!AnnotationCurveGeometry.HasCurvedVertex(polygon, 2), "undo a corner conversion");
		await _undo.RedoAsync();
		RegionCheck(AnnotationCurveGeometry.HasCurvedVertex(polygon, 2), "redo a corner conversion");

		var expected = AnnotsHere.Select(CaptureCurveProbeMark).ToArray();
		RegionCheck(await SaveCurrentPdfAsync(), "save the linked, independent and anchor edits");
		var reopened = await ReadCurveProbeDocumentAsync(path);
		VerifyCurveProbeReopen(expected, reopened.Managed);
		RegionCheck(reopened.External == 0, "reopen all six cases and advanced handles");
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = "controls", File = path,
			reopened.Managed, reopened.External, Checked = new[] { "segment-menu", "node-menu", "linked-drag", "ctrl-drag", "cusp-drag",
				"shift-45", "anchor-translation-in-hand-mode", "ctrl-node-toggle", "undo-redo", "save-reopen" } }));

		(PdfPoint In, PdfPoint Out) Pair() => SegmentPair(0, 1);

		(PdfPoint In, PdfPoint Out) SegmentPair(int incoming, int outgoing) =>
			(polyline.CurveSegments!.Single(c => c.Edge == incoming).Control2,
				polyline.CurveSegments!.Single(c => c.Edge == outgoing).Control1);

		void Drag(int handle, PdfPoint target, bool independent = false, bool angleSnap = false)
		{
			var origin = ToDip(CurveHandleDisplayPosition(polyline, handle));
			RegionCheck(TryBeginGeomDrag(origin, curveControlOverride: independent) && _geomVertex == handle &&
				UpdateGeomDrag(ToDip(target), curveAngleSnapOverride: angleSnap), "drag the requested Bézier handle");
			EndGeomDrag();
		}

		static bool Opposite(PdfPoint node, PdfPoint incoming, PdfPoint outgoing)
		{
			double ix = incoming.X - node.X, iy = incoming.Y - node.Y;
			double ox = outgoing.X - node.X, oy = outgoing.Y - node.Y;
			double norm = Math.Sqrt((ix * ix + iy * iy) * (ox * ox + oy * oy));
			return norm > 0 && ix * ox + iy * oy < 0 && Math.Abs(ix * oy - iy * ox) < norm * 1e-5;
		}
	}

	private async Task RunArcHandleParityProbeAsync(string directory, string source, string log)
	{
		var rounds = new List<object>();
		foreach (int round in new[] { 1, 2 })
		{
			string path = Path.Combine(directory, $"arc-handles-round-{round}.pdf");
			File.Copy(source, path);
			await OpenRevuShapeProbeDocumentAsync(path);
			GoToFitPage(0);
			await RegionWaitAsync(() => _page == 0 && InContentBox(ToDip(new PdfPoint(230, 210))),
				"render the Revu arc sheet");
			VerifyCurveTestCoverage(AnnotsHere);
			SetCursorMode(round == 1 ? CursorMode.Hand : CursorMode.Select);
			var arcs = AnnotsHere.Where(mark => mark.Arc != null).ToArray();
			RegionCheck(arcs.Count(mark => mark.Arc!.IsCircular) == 2, "start with the exact circle and sector");
			var checks = new List<object>();
			foreach (var mark in arcs)
			{
				SelectAnnot(mark);
				var before = mark.Arc!;
				var handles = ArcEditControlLayout(before);
				RegionCheck(handles.Length == 7 && Enum.GetValues<ArcEditHandle>()
					.All(handle => HitTestVertex(ToDip(handles[(int)handle])) == (int)handle),
					$"hit all seven grips for {mark.Id}");
				if (round == 1)
				{
					Drag(mark, ArcEditHandle.Start,
						AnnotationPlacement.Rotate(handles[(int)ArcEditHandle.Start], before.Center, -18), shift: true);
					var edited = mark.Arc!;
					double step = Polar(edited, ArcEditHandle.Start) / (Math.PI / 12);
					RegionCheck(Near(before.Center, edited.Center) && Near(before.AxisX, edited.AxisX) &&
						Near(before.AxisY, edited.AxisY) && NearGrip(before, edited, ArcEditHandle.End) &&
						!NearGrip(before, edited, ArcEditHandle.Start) && Math.Abs(step - Math.Round(step)) < .001,
						"Shift moves one endpoint along the ellipse in 15-degree increments");
					Drag(mark, ArcEditHandle.End, AnnotationPlacement.Rotate(
						AnnotationArcGeometry.EditHandlePoint(edited, ArcEditHandle.End), edited.Center, 13));
					var extended = mark.Arc!;
					RegionCheck(NearGrip(edited, extended, ArcEditHandle.Start) &&
						!NearGrip(edited, extended, ArcEditHandle.End), "move the other endpoint independently");
					var rotation = ArcEditControlLayout(extended)[(int)ArcEditHandle.Rotation];
					bool precise = mark.HasFillContent;
					Drag(mark, ArcEditHandle.Rotation, AnnotationPlacement.Rotate(rotation, extended.Center,
						precise ? 28.7 : 31), shift: precise);
					var rotated = mark.Arc!;
					var expectedAxis = AnnotationPlacement.Rotate(extended.AxisX, new(0, 0), precise ? 29 : 30);
					RegionCheck(Near(extended.Center, rotated.Center) && Near(expectedAxis, rotated.AxisX) &&
						extended.IsCircular == rotated.IsCircular && SamePolar(extended, rotated),
						"rotate the original frame about its center and preserve local angles");
					if (precise)
					{
						await _undo.UndoAsync();
						RegionCheck(Near(extended.AxisX, mark.Arc!.AxisX), "undo the sector rotation");
						await _undo.RedoAsync();
						RegionCheck(Near(rotated.AxisX, mark.Arc!.AxisX), "redo the sector rotation");
					}
				}
				else
				{
					var corner = handles[(int)ArcEditHandle.BottomRight];
					var opposite = handles[(int)ArcEditHandle.TopLeft];
					var target = corner.Offset((opposite.X - corner.X) * .17, (opposite.Y - corner.Y) * .17)
						.Offset(before.AxisX.X * .16, before.AxisX.Y * .16);
					Drag(mark, ArcEditHandle.BottomRight, target);
					var resized = mark.Arc!;
					RegionCheck(NearGrip(before, resized, ArcEditHandle.TopLeft) &&
						!NearGrip(before, resized, ArcEditHandle.BottomRight) && SamePolar(before, resized) &&
						!resized.IsCircular, "resize a rotated frame about the opposite corner and keep its polar angles");
				}
				checks.Add(new { mark.Id, Before = before, After = mark.Arc, Filled = mark.HasFillContent, Grips = handles.Length });
			}
			var expected = AnnotsHere.Select(CaptureCurveProbeMark).ToArray();
			RegionCheck(await SaveCurrentPdfAsync(), "save the edited arc frames");
			var reopened = await ReadCurveProbeDocumentAsync(path);
			VerifyCurveProbeReopen(expected, reopened.Managed);
			RegionCheck(reopened.External == 0, "keep all six objects editable");
			foreach (var mark in expected.Where(mark => mark.Arc != null))
			{
				var first = mark.Arc!;
				var second = reopened.Managed.Single(item => item.Id == mark.Id).Arc!;
				RegionCheck(first.IsCircular == second.IsCircular && Near(first.Center, second.Center) &&
					Near(first.AxisX, second.AxisX) && Near(first.AxisY, second.AxisY), "reopen the original arc frame");
			}
			rounds.Add(new { Round = round, File = path, Checks = checks, reopened.Managed, reopened.External });
			source = path;
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Mode = "arc-handles", File = source,
			Rounds = rounds, External = 0 }));

		void Drag(AnnotSpec mark, ArcEditHandle handle, PdfPoint target, bool shift = false)
		{
			var from = ToDip(ArcEditControlLayout(mark.Arc!)[(int)handle]);
			var to = ToDip(target);
			RegionCheck(TryBeginGeomDrag(from) && _geomVertex == (int)handle &&
				UpdateGeomDrag(to, curveAngleSnapOverride: shift), $"drag the arc {handle} grip");
			EndGeomDrag(to, curveAngleSnapOverride: shift);
		}

		static bool Near(PdfPoint a, PdfPoint b) => MeasurementGeometry.Distance(a, b) < .065;
		static bool NearGrip(AnnotationArc a, AnnotationArc b, ArcEditHandle handle) =>
			Near(AnnotationArcGeometry.EditHandlePoint(a, handle), AnnotationArcGeometry.EditHandlePoint(b, handle));
		static double Polar(AnnotationArc arc, ArcEditHandle handle)
		{
			var point = AnnotationArcGeometry.EditHandlePoint(arc, handle);
			double x = point.X - arc.Center.X, y = point.Y - arc.Center.Y;
			double Along(PdfPoint axis) => (x * axis.X + y * axis.Y) / Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y);
			return Math.Atan2(Along(arc.AxisY), Along(arc.AxisX));
		}
		static bool SamePolar(AnnotationArc a, AnnotationArc b) =>
			new[] { ArcEditHandle.Start, ArcEditHandle.End }.All(handle =>
				Math.Abs(Math.IEEERemainder(Polar(a, handle) - Polar(b, handle), Math.Tau)) < .001);
	}

	private static void VerifyCurveTestCoverage(IReadOnlyCollection<AnnotSpec> annotations)
	{
		RegionCheck(annotations.Count(mark => mark.Arc is not null) == 3 &&
			annotations.Count(mark => mark.Arc is not null && mark.HasFillContent) == 1 &&
			annotations.Count(mark => mark.CurveSegments is { Count: > 0 }) == 3 &&
			annotations.Any(mark => mark.HasPolygonCloud && mark.CurveSegments is { Count: > 0 }),
			"cover circular arc, elliptical arc, filled sector, curved polyline, curved polygon and curved Cloud+");
	}

	private async Task DragCurveProbeControlsAsync(IReadOnlyCollection<AnnotSpec> marks, int round)
	{
		foreach (var mark in marks.ToArray())
		{
			SelectAnnot(mark);
			await RegionWaitAsync(() => _selSpec == mark, "select the curve for direct control-point editing");
			if (mark.Arc is { } arc)
			{
				var handle = ArcEditControlLayout(arc)[(int)ArcEditHandle.Start];
				var endpoint = AnnotationArcGeometry.EditHandlePoint(arc, ArcEditHandle.Start);
				Drag(handle, AnnotationPlacement.Rotate(endpoint, arc.Center, 10 + round), "arc start");
				RegionCheck(mark.Arc != arc && AnnotationArcGeometry.IsValid(mark.Arc), "persist changed circular/elliptic arc model");
				continue;
			}
			var before = mark.CurveSegments!.ToArray();
			var vertices = AnnotationCurveGeometry.Vertices(mark).ToArray();
			var segment = before[0];
			var startVertex = vertices[segment.Edge];
			var endVertex = vertices[(segment.Edge + 1) % vertices.Length];
			var length = MeasurementGeometry.Distance(startVertex, endVertex);
			RegionCheck(length > 0, "drag a handle on a nondegenerate edge");
			double offset = 12 + round * 4;
			var control = new[] { segment.Control1, segment.Control2 }.MaxBy(point =>
				vertices.Min(vertex => MeasurementGeometry.Distance(vertex, point)));
			Drag(control, control.Offset(-(endVertex.Y - startVertex.Y) * offset / length,
				(endVertex.X - startVertex.X) * offset / length), "Bézier control handle");
			RegionCheck(mark.CurveSegments != null && !before.SequenceEqual(mark.CurveSegments) &&
				AnnotationCurveGeometry.IsValid(mark) && vertices.SequenceEqual(AnnotationCurveGeometry.Vertices(mark)),
				"adjust curve handles while preserving the path's anchor vertices");
		}

		void Drag(PdfPoint origin, PdfPoint target, string label)
		{
			var start = ToDip(origin);
			var end = ToDip(target);
			RegionCheck(TryBeginGeomDrag(start) && _geomDrag == GeomDrag.Vertex && UpdateGeomDrag(end),
				$"drag the {label} through the viewport");
			EndGeomDrag(end);
		}
	}

	private static CurveProbeMark CaptureCurveProbeMark(AnnotSpec mark) => new(mark.Id,
		mark.Arc != null ? "Arc" : mark.HasPolygonCloud ? "Cloud+" : mark.Type ?? "",
		mark.Arc, mark.CurveSegments?.ToArray() ?? [], mark.Pts.ToArray(), mark.FillColor, mark.Text);

	private static async Task<(CurveProbeMark[] Managed, int External)> ReadCurveProbeDocumentAsync(string path)
	{
		using (await PdfiumGate.EnterAsync())
		{
			using var document = new PdfDocument(path);
			return (AnnotPdfReader.Read(document).Values.SelectMany(page => page).Select(CaptureCurveProbeMark).ToArray(),
				document.ReadExternalAnnotations().Count);
		}
	}

	private static void VerifyCurveProbeReopen(CurveProbeMark[] expected, CurveProbeMark[] actual)
	{
		RegionCheck(expected.Length == actual.Length, "preserve the PDF curve objects");
		foreach (var mark in expected)
		{
			var match = actual.Single(item => item.Id == mark.Id);
			RegionCheck(mark.Kind == match.Kind && mark.Fill == match.Fill && mark.Text == match.Text &&
				mark.Segments.Length == match.Segments.Length &&
				mark.Segments.Zip(match.Segments).All(pair => pair.First.Edge == pair.Second.Edge &&
					Near(pair.First.Control1, pair.Second.Control1) && Near(pair.First.Control2, pair.Second.Control2)),
				$"reopen {mark.Kind} with the saved controls and fill");
			if (mark.Arc is { } first)
				RegionCheck(match.Arc is { } second && AnnotationArcGeometry.ControlPoints(first).Take(3)
					.Zip(AnnotationArcGeometry.ControlPoints(second)).All(pair => Near(pair.First, pair.Second)),
					"retain the three visible arc control positions");
			else
				RegionCheck(mark.Vertices.Length == match.Vertices.Length &&
					mark.Vertices.Zip(match.Vertices).All(pair => Near(pair.First, pair.Second)),
					$"reopen {mark.Kind} with the original anchor nodes");
		}

		static bool Near(PdfPoint a, PdfPoint b) => MeasurementGeometry.Distance(a, b) <= .06;
	}
}
#endif
