#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task<int> VerifyImageZoomAsync(int page, AnnotSpec[] pictures)
	{
		var rasters = pictures.Where(s => s.VectorPdf == null && s.RasterBgra is { Length: > 0 }).ToArray();
		if (rasters.Length == 0) return 0;
		await RegionWaitAsync(() => !_anchorPending && SharpPageHasCurrentCoverage(VisiblePageRectangle()), "initial fit");
		int frames = 0, missing = 0;
		void Inspect(object? sender, object args)
		{
			if (_page != page) return;
			frames++;
			foreach (var raster in rasters)
			{
				if (_annotationVisualScene is not { } scene || !scene.Objects.TryGetValue(raster, out var elements) ||
					!elements.OfType<Microsoft.UI.Xaml.Controls.Image>().Any(image =>
						image.Source != null && image.Visibility == Visibility.Visible && image.Opacity > 0 &&
						AnnotLayer.Children.Contains(image)))
					missing++;
			}
		}
		Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Inspect;
		try
		{
			var anchor = new Windows.Foundation.Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
			foreach (int delta in new[] { 120, -120 })
			{
				for (int step = 0; step < 5; step++)
				{
					RegionCheck(HandleReadingWheel(delta, Windows.System.VirtualKeyModifiers.None, anchor), "image zoom");
					await Task.Delay(45);
				}
				// Force a rebuild while zoomed: pictures now outside the viewport
				// must survive until the next zoom-out without an extra redraw.
				if (delta > 0) RebuildAnnotLayer(refreshPanels: false);
				await Task.Delay(160);
			}
			GoToFitPage(page);
			// A cache hit can finish before WinUI has arranged the resized host.
			// Run pointer checks only after it has the size used for hit testing.
			await RegionWaitAsync(() => _page == page && !_anchorPending &&
				Math.Abs(ContentHost.ActualWidth - ContentHost.Width) < 1 &&
				Math.Abs(ContentHost.ActualHeight - ContentHost.Height) < 1 &&
				SharpPageHasCurrentCoverage(VisiblePageRectangle()), "return to fit after zoom");
		}
		finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Inspect; }
		RegionCheck(frames > 0 && missing == 0, $"p{page + 1} image zoom frames={frames}, missing={missing}");
		return frames;
	}

	private async Task VerifyManagedImagesAsync(string pdf, string directory, string log)
	{
		var edits = new List<(int Page, string Id, PdfPoint Origin)>();
		int direct = 0, reachable = 0, altPicked = 0, hand = 0, panels = 0, resized = 0, zoomFrames = 0;
		var pageReports = new List<object>();
		foreach (int page in _s.AnnotsByPage.Keys.Order().ToArray())
		{
			GoToPage(page);
			GoToFitPage(page);
			await RegionWaitAsync(() => _page == page && InContentBox(ToDip(new(100, 100))), "show page");
			var pictures = AnnotsHere.Where(item => item.IsImageAnnotation && !item.Locked).ToArray();
			if (pictures.Length == 0) continue;
			zoomFrames += await VerifyImageZoomAsync(page, pictures);
			// Measure the unmodified page before any earlier drag can uncover a picture.
			SelectAnnot(null);
			SetCursorMode(CursorMode.Select);
			foreach (var picture in pictures)
			{
				var a = picture.Pts[0];
				var b = picture.Pts[1];
				bool Hit(double x, double y) => HitTestAnnot(ToDip(new PdfPoint(
					a.X + (b.X - a.X) * x, a.Y + (b.Y - a.Y) * y))) == picture;
				if (Hit(.5, .5)) direct++;
				if (Enumerable.Range(1, 9).Any(x => Enumerable.Range(1, 9).Any(y => Hit(x / 10d, y / 10d))))
					reachable++;
			}
			var originalOrder = AnnotsHere.ToArray();
			foreach (var picture in pictures)
			{
				var a = picture.Pts[0];
				var b = picture.Pts[1];
				var at = ToDip(new PdfPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2));
				SelectAnnot(null);
				RegionCheck(!TryPickImageAt(at, Windows.System.VirtualKeyModifiers.None) &&
					!TryPickImageAt(at, Windows.System.VirtualKeyModifiers.Control), "ordinary selection is unchanged");
				for (int attempt = 0; attempt < AnnotsHere.Count && _selSpec != picture; attempt++)
					RegionCheck(TryPickImageAt(at, Windows.System.VirtualKeyModifiers.Menu),
						$"pick overlapping image p{page + 1} active={_page + 1} at={at.X:F1},{at.Y:F1} " +
						$"size={ContentHost.ActualWidth:F1}x{ContentHost.ActualHeight:F1} layout={ContentHost.Width:F1}x{ContentHost.Height:F1} " +
						$"zoom={_zoom:F4}, tool={_annotTool}, busy={_pageEditInFlight}, mode={CursorModeNow}, group={AnnotationGroupEditActive}");
				RegionCheck(_selSpec == picture && SelectedImageAt(at) == picture, "reach image under other markups");
				altPicked++;
			}
			RegionCheck(originalOrder.SequenceEqual(AnnotsHere), "image cycling preserves stacking order");
			int moved = 0;
			foreach (var image in pictures)
			{
				string where = $"p{page + 1} image {moved + 1}";
				var start = image.Pts[0];
				var center = new PdfPoint((start.X + image.Pts[1].X) / 2, (start.Y + image.Pts[1].Y) / 2);
				SelectAnnot(null);
				SetCursorMode(CursorMode.Select);
				SetCursorMode(CursorMode.Hand);
				SelectAnnot(image);
				ShowPointerAnnotationProperties();
				var at = ToDip(center);
				RegionCheck(!BeginHandReadingGesture(at, at), "selected image must not pan " + where);
				int handle = HitTestHandle(at);
				bool began = TryBeginGeomDrag(at);
				RegionCheck(began && _geomDrag == GeomDrag.Move && _selSpec == image,
					$"hand drag {where} began={began}, kind={_geomDrag}, handle={handle}, same={_selSpec == image}, zoom={_zoom}");
				CancelGeomDrag();
				hand++;
				SetCursorMode(CursorMode.Select);
				SelectAnnot(image);
				RegionCheck(PropImageOutline.Visibility == Visibility.Visible && PropImageSizeGroup.Visibility == Visibility.Visible &&
					PropNativeImageGroup.Visibility != Visibility.Visible && PropOpacityGroup.Visibility == Visibility.Visible &&
					!PropGeoW.IsReadOnly && !PropGeoH.IsReadOnly && PropImageKeepAspect.IsEnabled &&
					PropMarkupType.Text == AnnotationName(image), "standard image properties " + where);
				panels++;
				at = ToDip(center);
				var end = ToDip(center.Offset(38, 32));
				RegionCheck(TryBeginGeomDrag(at) && _geomDrag == GeomDrag.Move && _selSpec == image &&
					UpdateGeomDrag(end), "select drag " + where);
				EndGeomDrag(end);
				RegionCheck(Near(image.Pts[0], start.Offset(38, 32)), "move committed " + where);
				if (moved == 0)
				{
					UndoAnnot();
					await RegionWaitAsync(() => !_historyRunning && Near(image.Pts[0], start), "undo image drag");
					RedoAnnot();
					await RegionWaitAsync(() => !_historyRunning && Near(image.Pts[0], start.Offset(38, 32)), "redo image drag");
					SelectAnnot(image);
					var box = image.StampBox;
					PropGeoW.Text = ImageMillimetres(box.Width * .8);
					ApplyImageSize(PropGeoW);
					RegionCheck(Math.Abs(image.StampBox.Width - box.Width * .8) < .03 &&
						Math.Abs(image.StampBox.Height - box.Height * .8) < .03, "proportional resize " + where);
					PropImageKeepAspect.IsChecked = false;
					PropGeoH.Text = ImageMillimetres(box.Height * .9);
					ApplyImageSize(PropGeoH);
					RegionCheck(Math.Abs(image.StampBox.Width - box.Width * .8) < .03 &&
						Math.Abs(image.StampBox.Height - box.Height * .9) < .03, "independent height " + where);
					PropFillOpacity.Value = 67;
					PropImageOutline.IsChecked = true;
					RegionCheck(image.ImageOutline && Math.Abs(image.FillOpacity - .67) < .001, "opacity and outline " + where);
					resized++;
				}
				edits.Add((page, image.Id, image.Pts[0]));
				moved++;
				if (moved % 5 == 0) await Task.Delay(10);
			}
			pageReports.Add(new { Page = page + 1, moved });
			File.WriteAllText(Path.Combine(directory, "moves.json"), JsonSerializer.Serialize(pageReports));
		}
		GoToPage(edits.First().Page);
		GoToFitPage(_page);
		SelectAnnot(null);
		var source = AnnotsHere.Single(s => s.Id == edits[0].Id);
		var tip = source.Pts[0].Offset(-60, -35);
		var originalGroup = source.GroupId;
		source.Color = 0xff1767a2;
		source.Thickness = 1.7;
		BeginImageLeader(source);
		RegionCheck(CommitImageLeader(ToDip(tip)) && source.ImageOutline &&
			source.Color == 0xff1767a2 && source.Thickness == 1.7, "retain custom image outline");
		UndoAnnot();
		await RegionWaitAsync(() => !_historyRunning && source.GroupId == originalGroup, "undo custom leader");
		SelectAnnot(source);
		PropImageOutline.IsChecked = false;
		RegionCheck(!source.ImageOutline, "prepare image without an outline");
		var savedStroke = (source.Color, source.Thickness);
		BeginImageLeader(source);
		UpdateImageLeaderPreview(ToDip(tip));
		CancelImageLeader();
		RegionCheck(!source.ImageOutline && source.GroupId == originalGroup, "cancel leaves image untouched");
		BeginImageLeader(source);
		RegionCheck(CommitImageLeader(ToDip(source.Pts[0])) && !source.ImageOutline &&
			source.GroupId == originalGroup, "invalid leader position leaves image untouched");
		RegionCheck(CommitImageLeader(ToDip(tip)) && DefaultOutline(source) && AnnotsHere.Any(s =>
			s.GroupId == source.GroupId && s.Type == "polyline" && s.Color == 0xffff007f && IsDefault(s)),
			"add an ACI 230 0.3 mm outline and leader together");
		var newGroup = source.GroupId;
		UndoAnnot();
		await RegionWaitAsync(() => !_historyRunning && source.GroupId == originalGroup &&
			!source.ImageOutline && (source.Color, source.Thickness) == savedStroke &&
			!AnnotsHere.Any(a => a.GroupId == newGroup), "undo both outline and leader");
		RedoAnnot();
		await RegionWaitAsync(() => !_historyRunning && DefaultOutline(source) &&
			source.GroupId == newGroup && AnnotsHere.Count(a => a.GroupId == newGroup) == 2,
			"redo both outline and leader");

		SetAnnotTool(CloudCalloutTool);
		StartCalloutCloudRectangle(new(170, 200), new(170, 200));
		FinishCalloutCloudRectangle(new(305, 280));
		PickCalloutPoint(new(350, 230));
		var cloud = _inlineTextSpec!;
		RegionCheck(cloud is { HasCallout: true } && IsDefault(cloud), "new cloud width");
		FinishInlineText();
		RegionCheck(AnnotsHere.Contains(cloud) && cloud.Text == "", "allow a blank cloud");
		ApplyTextEdit(cloud, "QA", cloud.FontFamily, 14);
		RegionCheck(cloud.TextOutline?.Count > 0, "enter cloud text");
		ApplyTextEdit(cloud, "", cloud.FontFamily, 14);
		RegionCheck(cloud.Text == "" && cloud.TextOutline == null, "clear cloud text");
		UndoAnnot();
		await RegionWaitAsync(() => !_historyRunning && cloud.Text == "QA", "undo text clearing");
		RedoAnnot();
		await RegionWaitAsync(() => !_historyRunning && cloud.Text == "", "redo text clearing");
		SetAnnotTool(ArrowCalloutTool);
		PickCalloutPoint(new(200, 340));
		PickCalloutPoint(new(390, 340));
		var arrow = _inlineTextSpec!;
		SetInlineText("QA");
		FinishInlineText();
		RegionCheck(IsDefault(arrow) && AnnotsHere.Contains(arrow), "arrow callout width");
		foreach (var callout in new[] { arrow, cloud })
		{
			SelectAnnot(callout);
			RegionCheck(!AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
				.Any(r => r.Tag as string == "hl-band:seladorn" && r.StrokeDashArray?.Count > 0), "no selection rectangle");
		}
		var fill = BuildSpec("rect", new(190, 470), new(335, 535))!;
		fill.FillColor = 0xffffff00; fill.FillStyle = FillStyles.Solid; fill.FillOpacity = 1;
		CommitSpec(fill);
		SelectAnnot(fill);
		PropFillHighlight.IsChecked = false;
		PropFillHighlight.IsChecked = true;
		RegionCheck(fill.IsFillHighlight && fill.FillOpacity == 1, "highlight is independent of opacity");
		RegionCheck(AnnoListPanel.RowHeight == 26 && AnnoListPanel.RowMinHeight == 26, "compact annotation list");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "ready to save images");
		RegionCheck(await SaveCurrentPdfAsync(), "save images and callouts");
		using (await PdfiumGate.EnterAsync())
		{
			using var fresh = new PdfDocument(pdf);
			var read = AnnotPdfReader.Read(fresh);
			foreach (var edit in edits)
				RegionCheck(read[edit.Page].Single(a => a.Id == edit.Id) is { IsImageAnnotation: true } actual &&
					Near(actual.Pts[0], edit.Origin), "reopen moved image");
			var items = read[edits[0].Page];
			RegionCheck(items.Single(a => a.Id == cloud.Id) is { Callout: AnnotationCallout.Cloud, Text: "" } &&
				items.Single(a => a.Id == arrow.Id).Text == "QA", "reopen cloud and arrow");
			RegionCheck(items.Single(a => a.Id == fill.Id).IsFillHighlight, "reopen highlighted fill");
			var reopened = items.Single(a => a.Id == source.Id);
			RegionCheck(reopened.GroupId == source.GroupId && source.GroupId != null && DefaultOutline(reopened) &&
				items.Any(a => a.GroupId == reopened.GroupId && a.Type == "polyline" &&
				a.Color == 0xffff007f && IsDefault(a)), "reopen ACI 230 image outline and leader");
		}
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, hand, direct, reachable, altPicked, panels, resized,
			Moved = edits.Count, pageReports, zoomFrames, ImageLeaderOutline = true, CloudBlank = true, RowHeight = AnnoListPanel.RowHeight }));
		static bool DefaultOutline(AnnotSpec s) => s.ImageOutline && s.Color == 0xffff007f && IsDefault(s);
		static bool IsDefault(AnnotSpec s) => Math.Abs(s.Thickness * 25.4 / 72 - .3) < 1e-6;
		static bool Near(PdfPoint p, PdfPoint q) => Math.Abs(p.X - q.X) < .02 && Math.Abs(p.Y - q.Y) < .02;
	}
}
#endif
