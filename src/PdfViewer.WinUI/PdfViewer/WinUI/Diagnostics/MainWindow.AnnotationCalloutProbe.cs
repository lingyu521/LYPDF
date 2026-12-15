#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Polygon = Microsoft.UI.Xaml.Shapes.Polygon;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationCalloutProbeAsync(string directory)
	{
		var log = Path.Combine(directory, "annotation-callouts.json");
		var pdf = Path.Combine(directory, "annotation-callouts.pdf");
		try
		{
			string fixture = Path.Combine(directory, "neutral-callout-source.pdf");
			if (File.Exists(fixture))
				File.Copy(fixture, pdf);
			else
				await Task.Run(() => PdfBlankDocument.WriteNew(pdf, 595, 700, 1));
			RegionCheck(await OpenPdfAsync(pdf), "open callout fixture");
			SetContinuousReading(false);
			GoToFitPage(0);
			await RegionWaitAsync(() => Scroller.ActualWidth > 100 && double.IsFinite(ToDip(new(60, 70)).X), "realize the reading surface");
			await ApplyAnnotIconsAsync();
			await ApplyModeIconsAsync(force: true);
			RegionCheck(TglAnnotCallout.Content is Image && TglAnnotCloudCallout.Content is Image &&
				TglAnnotationLasso.Content is Image, "load all three original icons");

			AnnotTool_Click(TglAnnotCallout, new RoutedEventArgs());
			Pick(70, 76);
			Pick(225, 160);
			var plain = FinishText("Check this detail");
			RegionCheck(plain is { Callout: AnnotationCallout.Arrow, TextFrame: true, Arrow: ArrowStyles.Hollow } &&
				plain.Pts.Count == 4 && _annotTool == null, "create and select arrow callout");
			RegionCheck(plain.TextOutline is { Count: > 0 },
				$"generate callout text outlines ({plain.FontFamily}, {string.Join(", ", plain.TextRuns?.Select(run => run.FontFamily) ?? [])})");
			RegionCheck(HitCalloutDrawing(plain, new(130, 118)), "hit the first leader segment");
			var newTip = new PdfPoint(62, 68);
			Drag(plain, 1, newTip);
			RegionCheck(Close(plain.Pts[3], newTip), "move the arrow tip through its displayed control");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Close(plain.Pts[3], new(70, 76)), "undo moving the tip");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && Close(plain.Pts[3], newTip), "redo moving the tip");
			Drag(plain, 0, new(187, 161));
			RegionCheck(Close(plain.Pts[2], new(187, 160)), "lengthen the shelf while keeping it horizontal");
			await CheckTextMove(plain);
			VerifyAttachment(plain, CalloutAttachment.Left, 3, 0);
			var grip = AnnotationCalloutGeometry.AttachmentControlIndex(plain);
			var beforeReconnect = plain.Pts.ToArray();
			var frame = TextAnnotationGeometry.Frame(plain);
			Drag(plain, grip, Mid(frame[0], frame[1]));
			VerifyAttachment(plain, CalloutAttachment.Top, 0, 1);
			var previousElbow = AnnotationCalloutGeometry.Controls(plain)[0];
			Drag(plain, 0, previousElbow.Offset(-21, -28));
			RegionCheck(Close(AnnotationCalloutGeometry.Controls(plain)[0], previousElbow.Offset(0, -28)),
				"lengthen the vertical landing after connecting at the top");
			Drag(plain, grip, Mid(frame[3], frame[2]));
			VerifyAttachment(plain, CalloutAttachment.Bottom, 3, 2);
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && plain.CalloutAttachment == CalloutAttachment.Top,
				"undo moving the connection to the bottom");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && plain.CalloutAttachment == CalloutAttachment.Bottom,
				"redo moving the connection to the bottom");
			Drag(plain, grip, Mid(frame[1], frame[2]));
			VerifyAttachment(plain, CalloutAttachment.Right, 1, 2);
			Drag(plain, grip, Mid(frame[0], frame[3]));
			VerifyAttachment(plain, CalloutAttachment.Left, 3, 0);
			Drag(plain, 0, beforeReconnect[2]);
			SelectAnnot(plain);
			var handle = GetHandlePoints(plain)[3];
			RegionCheck(TryBeginGeomDrag(ToDip(handle)), "begin text frame resize");
			UpdateGeomDrag(ToDip(handle.Offset(32, 0)));
			EndGeomDrag();
			RegionCheck(TextAnnotationGeometry.FrameWidth(plain) >= 181 && Close(plain.Pts[3], newTip),
				"resizing the frame preserves the reference point");
			SelectCombo(PropLineStyle, (int)LineStyles.Wavy);
			await RegionWaitAsync(() => AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Polyline>().Any(line =>
				Equals(line.Tag, BandTag + plain.Id) && line.Points.Count > 3), "render the wavy leader");
			SelectCombo(PropLineStyle, (int)LineStyles.Dash);
			PropThickness.Value = NearestThicknessPreset(0.2);
			await PickTextBackground(plain, 0xffffff00);
			PropFillOpacity.Value = 60;
			RegionCheck(plain.LineStyle == LineStyles.Dash, $"apply callout dash, got {plain.LineStyle}");
			RegionCheck(Math.Abs(plain.Thickness * 25.4 / 72 - 0.2) < 0.0001,
				$"apply callout width, got {plain.Thickness * 25.4 / 72} mm");
			RegionCheck(plain.FillColor == 0xffffff00 && Math.Abs(plain.FillOpacity - 0.6) < 0.001,
				$"apply textbox fill, got {plain.FillColor:X8} at {plain.FillOpacity}; {TxtStatus.Text}");

			AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
			Pick(90, 290, controlDown: true);
			AnnotPointerMoved((215, 420));
			AnnotPointerReleased((215, 420));
			Pick(340, 470);
			var cloud = FinishText("云线区域 Clouded area");
			RegionCheck(cloud is { Callout: AnnotationCallout.Cloud, TextFrame: true, TextOutline.Count: > 0 } &&
				PropCloudIntensityGroup.Visibility == Visibility.Visible && PropFillGroup.Visibility == Visibility.Collapsed &&
				PropTextBackgroundColor.IsEnabled, "show cloud strength and textbox background with a hollow cloud");
			Drag(cloud, 1, new(73, 275));
			RegionCheck(Close(cloud.Pts[3], new(73, 275)) && Close(cloud.Pts[4], new(215, 420)),
				"resize the cloud from one corner while keeping the opposite corner fixed");
			Drag(cloud, 2, new(230, 265));
			RegionCheck(Close(cloud.Pts[3], new(73, 265)) && Close(cloud.Pts[4], new(230, 420)),
				"drag the opposite top corner without distorting the rectangle");
			await CheckTextMove(cloud);
			SelectAnnot(cloud);
			BeginInlineText(cloud);
			CheckInlineGeometry();
			FinishInlineText();
			var cloudFrame = TextAnnotationGeometry.Frame(cloud);
			Drag(cloud, AnnotationCalloutGeometry.AttachmentControlIndex(cloud), Mid(cloudFrame[0], cloudFrame[1]));
			VerifyAttachment(cloud, CalloutAttachment.Top, 0, 1);
			SelectAnnot(cloud);
			PropCloudIntensity.Value = 1.6;
			SelectCombo(PropLineStyle, (int)LineStyles.DashDot);
			await PickTextBackground(cloud, 0xff00ffff);
			PropFillOpacity.Value = 50;
			RegionCheck(cloud.CloudIntensity == 1.6 && cloud.LineStyle == LineStyles.DashDot &&
				cloud.FillColor == 0xff00ffff && !AnnotationCalloutGeometry.CloudShape(cloud).HasFillContent,
				"apply line style and textbox fill while the cloud remains hollow");
			await RegionWaitAsync(() => AnnotLayer.Children.OfType<FrameworkElement>().Any(element =>
				Equals(element.Tag, BandTag + cloud.Id) && element is Polygon { Name: "TextBoxBackground",
					Fill: SolidColorBrush { Color.B: 255 } }), "refresh the live callout fill");

			var outside = BuildSpec("rect", new(205, 119), new(245, 137))!;
			CommitSpec(outside);
			ToggleAnnotationLasso();
			RegionCheck(_annotTool == LassoTool && TglAnnotationLasso.IsChecked == true, "activate lasso mode");
			PdfPoint[] concave = [new(40, 54), new(266, 54), new(266, 110), new(120, 110), new(120, 192), new(40, 192)];
			Pick(concave[0].X, concave[0].Y);
			foreach (var point in concave.Skip(1))
				UpdateMarquee(ToDip(point));
			EndMarquee();
			RegionCheck(GetSelectedAnnotationSet().Select(a => a.Id).SequenceEqual([plain.Id]) && _annotTool == null,
				"concave lasso selects the visible leader and excludes a mark in the bounding-box void");
			BeginMarquee(ToDip(new(60, 260)), pointerSelection: true, addSelection: true, lasso: true);
			foreach (var point in new PdfPoint[] { new(241, 260), new(241, 430), new(60, 430) })
				UpdateMarquee(ToDip(point));
			EndMarquee();
			RegionCheck(GetSelectedAnnotationSet().Select(a => a.Id).ToHashSet().SetEquals([plain.Id, cloud.Id]),
				"add a cloud reference to the existing selection");
			BeginMarquee(ToDip(new(60, 260)), pointerSelection: true, lasso: true);
			UpdateMarquee(ToDip(new(241, 260)));
			RegionCheck(CancelPointerMarquee() && _lassoBand == null && GetSelectedAnnotationSet().Count == 2,
				"cancel a lasso without changing the selection");
			BeginMarquee(ToDip(new(105, 301)), pointerSelection: true, lasso: true);
			foreach (var point in new PdfPoint[] { new(152, 301), new(152, 353), new(105, 353) })
				UpdateMarquee(ToDip(point));
			EndMarquee();
			RegionCheck(GetSelectedAnnotationSet().Count == 0, "a lasso inside the hollow cloud misses its outline");
			SelectAnnot(null);
			AnnotsHere.Remove(outside);
			RebuildAnnotLayer();
			foreach (var mark in new[] { plain, cloud })
			{
				SelectAnnot(mark);
				var tip = new PdfPoint(545, mark == plain ? 83 : 510);
				CaptureAnnotationVertexContext(ToDip(mark.Pts[0]));
				var context = _annotationVertexContext!;
				RegionCheck(AnnotationVertexContextCurrent(context), "select a single callout for adding leaders");
				BeginAddLeader(context);
				RegionCheck(HandlePendingLeader(ToDip(tip), false) && StampGhostLayer.Children.Count > 0, "preview a branch");
				RegionCheck(HandlePendingLeader(ToDip(tip), true) && mark.ExtraLeaderCount == 1, "place a branch");
				RegionCheck(LeaderAtPoint(mark, tip) == 1 && HitCalloutDrawing(mark, tip), "hit an independent branch");
				Drag(mark, AnnotationCalloutGeometry.AttachmentControlIndex(mark) + 1, tip.Offset(-10, 10));
				RegionCheck(Close(mark.Pts[^1], tip.Offset(-10, 10)), "move an independent leader endpoint");
				ChangeLeader(NewAnnotationVertexContext(mark, mark.Pts[^1])!, default, 1);
				RegionCheck(mark.ExtraLeaderCount == 0, "delete one branch");
				UndoAnnot();
				await RegionWaitAsync(() => !_historyRunning && mark.ExtraLeaderCount == 1, "undo branch deletion");
				RedoAnnot();
				await RegionWaitAsync(() => !_historyRunning && mark.ExtraLeaderCount == 0, "redo branch deletion");
				UndoAnnot();
				await RegionWaitAsync(() => !_historyRunning && mark.ExtraLeaderCount == 1, "restore branch before saving");
			}
			SelectAnnot(null);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare to save callouts");
			RegionCheck(await SaveCurrentPdfAsync(), "save the callouts as PDF annotations");
			using (await PdfiumGate.EnterAsync())
			{
				using var saved = new PdfDocument(pdf);
				var marks = AnnotPdfReader.Read(saved).Values.SelectMany(items => items).ToDictionary(a => a.Id);
				RegionCheck(marks[plain.Id].HasCallout && marks[plain.Id].ExtraLeaderCount == 1 && marks[plain.Id].Pts.SequenceEqual(plain.Pts) &&
					marks[plain.Id].CalloutAttachment == CalloutAttachment.Left &&
					marks[plain.Id].LineStyle == LineStyles.Dash && marks[plain.Id].FillColor == plain.FillColor,
					"read the arrow callout back with geometry, line and fill");
				RegionCheck(marks[cloud.Id].HasCallout && marks[cloud.Id].ExtraLeaderCount == 1 && marks[cloud.Id].Pts.SequenceEqual(cloud.Pts) &&
					marks[cloud.Id].CalloutAttachment == CalloutAttachment.Top &&
					marks[cloud.Id].FillColor == 0xff00ffff && !AnnotationCalloutGeometry.CloudShape(marks[cloud.Id]).HasFillContent,
					"read the cloud callout back with geometry and textbox background");
			}
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, MultipleLeaders = true, ToolIcons = 3, ArrowControls = 2,
				CloudCorners = 4, FrameHandles = 8, UndoRedo = true, LineAndFill = true, ConcaveLasso = true,
				AddSelection = true, Cancel = true, SaveReadback = true, InlineLeader = true,
				FixedTargets = true, OrthogonalLanding = true, AttachmentSides = 4, Pdf = pdf }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		void Pick(double x, double y, bool controlDown = false) =>
			RegionCheck(AnnotPointerPressed((x, y), controlDown), "pick a drawing point");

		AnnotSpec FinishText(string value)
		{
			RegionCheck(_inlineTextEditor != null, "open the actual inline textbox");
			CheckInlineGeometry();
			SetInlineText(value);
			ResizeInlineText();
			CheckInlineGeometry();
			FinishInlineText();
			RegionCheck(_inlineCalloutVisual == null, "remove the temporary callout canvas on commit");
			return AnnotsHere.Last();
		}

		void CheckInlineGeometry()
		{
			InlineTextLayer.UpdateLayout();
			RegionCheck(_inlineCalloutVisual is { Visibility: Visibility.Visible, ActualWidth: > 0 } visual &&
				InlineTextLayer.Children.Contains(visual) &&
				visual.Children.OfType<Microsoft.UI.Xaml.Shapes.Polyline>().Any(line => line.Points.Count >= 3) &&
				(_inlineTextSpec?.Callout != AnnotationCallout.Cloud ||
					visual.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(path => path.Data != null)),
				"show the arrow or cloud and leader while typing in the real inline editor");
		}

		async Task CheckTextMove(AnnotSpec spec)
		{
			SelectAnnot(spec);
			var before = spec.Pts.ToArray();
			var center = Mid(TextAnnotationGeometry.Frame(spec)[0], TextAnnotationGeometry.Frame(spec)[2]);
			RegionCheck(TryBeginGeomDrag(ToDip(center)) && _geomDrag == GeomDrag.CalloutText, "begin text-only drag");
			UpdateGeomDrag(ToDip(center.Offset(12, 20)));
			RegionCheck(Close(spec.Pts[0], before[0].Offset(12, 20)) && spec.Pts.Skip(3).SequenceEqual(before.Skip(3)),
				"keep the arrow tip or cloud stationary during the drag");
			EndGeomDrag();
			var after = spec.Pts.ToArray();
			RegionCheck(Close(after[0], before[0].Offset(12, 20)) && after.Skip(3).SequenceEqual(before.Skip(3)),
				"keep the arrow tip or cloud stationary after commit");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && spec.Pts.SequenceEqual(before), "undo text-only drag");
			RedoAnnot();
			await RegionWaitAsync(() => !_historyRunning && spec.Pts.SequenceEqual(after), "redo text-only drag");
			UndoAnnot();
			await RegionWaitAsync(() => !_historyRunning && spec.Pts.SequenceEqual(before), "restore before further edits");
		}

		void Drag(AnnotSpec spec, int index, PdfPoint target)
		{
			SelectAnnot(spec);
			var origin = ToDip(AnnotationCalloutGeometry.Controls(spec)[index]);
			RegionCheck(HitTestVertex(origin) == index && TryBeginGeomDrag(origin), "begin dragging a callout control");
			UpdateGeomDrag(ToDip(target));
			EndGeomDrag();
		}

		async Task PickTextBackground(AnnotSpec spec, uint color)
		{
			var combo = PropTextBackgroundColor;
			RegionCheck(_selSpec == spec && combo.IsEnabled && !_propUpdating, "enable the textbox background picker");
			var target = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag is uint rgb && rgb == color);
			RegionCheck(target != null, $"find color {color:X8} in the textbox palette");
			combo.SelectedItem = target;
			await RegionWaitAsync(() => spec.FillColor == color,
				$"apply {color:X8} in textbox palette index {combo.SelectedIndex}, status {TxtStatus.Text}");
		}

		static void SelectCombo(ComboBox combo, int tag) => combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
			.Single(item => Equals(item.Tag, tag));
		static bool Close(PdfPoint a, PdfPoint b) => MeasurementGeometry.Distance(a, b) < 0.1;
		static PdfPoint Mid(PdfPoint a, PdfPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
		static void VerifyAttachment(AnnotSpec spec, CalloutAttachment side, int a, int b)
		{
			var frame = TextAnnotationGeometry.Frame(spec);
			var leader = AnnotationCalloutGeometry.Leader(spec);
			bool isVertical = side is CalloutAttachment.Top or CalloutAttachment.Bottom;
			RegionCheck(spec.CalloutAttachment == side && leader.Length == 3 && Close(leader[0], Mid(frame[a], frame[b])) &&
				Math.Abs(isVertical ? leader[1].X - leader[0].X : leader[1].Y - leader[0].Y) < 0.001,
				$"attach at the {side} midpoint with an orthogonal landing");
		}
	}
}
#endif
