// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationInputProbeAsync(string directory)
	{
		var checks = new List<string>();
		void Check(bool condition, string label)
		{
			RegionCheck(condition, label);
			checks.Add(label);
		}
		bool Pointer() => _annotTool == null && CursorModeNow == CursorMode.Select && _inlineTextEditor == null &&
			!_annotDragging && _polyPts.Count == 0 && !AnnotToolButtons.Any(button => button.IsChecked == true);
		string result = Path.Combine(directory, "annotation-input.json");
		try
		{
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			if (Environment.GetEnvironmentVariable("LYPDF_ANNOTATION_APPEARANCE_PROBE") == "1")
			{
				string path = _doc.FilePath;
				using (await PdfiumGate.EnterAsync())
				using (var test = new PdfDocument(path))
				{
					bool Mark(byte[] pixels, int width)
					{
						int p = (width * 720 + 480) * 4;
						return pixels[p] < 50 && pixels[p + 1] < 50 && pixels[p + 2] > 200;
					}
					foreach (bool show in new[] { true, false, true })
					{
						var thumb = test.RenderThumbnailInteractive(0, 600, () => false, show);
						Check(Mark(thumb.Pixels, thumb.Width) == show, "external annotation in thumbnail " + show);
						var reference = test.RenderReviewRegion(0, 1, 0, 0, 600, 800, false, 0, show);
						Check(Mark(reference.Pixels, reference.Width) == show, "external annotation on reference " + show);
						var active = test.RenderReviewRegion(0, 1, 0, 0, 600, 800, true, 0, show);
						Check(Mark(active.Pixels, active.Width) == show, "external annotation on active sheet " + show);
						var preview = RasterExport.RenderInteractivePreview(test, test.AcquirePage(0), 600, 800, 0, () => false, show);
						Check(Mark(preview!, 600) == show, "external annotation in continuous preview " + show);
					}
				}
			}
			foreach (var tool in new[] { "ellipse", "pen", "stamp", "rect", "line", "polyline", "polygon", "cloud", RectCloudTool })
			{
				int before = AnnotsHere.Count;
				SetAnnotTool(tool);
				AnnotPointerPressed((80, 80));
				AnnotPointerMoved((155, 110));
				AnnotPointerReleased((180, 130));
				if (tool is "rect" or "line" or "polyline" or "polygon" or "cloud" or RectCloudTool)
				{
					Check(_annotTool == tool && AnnotsHere.Count == before, tool + " keeps draft after first point");
					AnnotPointerPressed((200, 130));
					if (tool is "polyline" or "polygon" or "cloud")
					{
						AnnotPointerPressed((120, 190));
						AnnotMultiPointFinish();
					}
				}
				Check(AnnotsHere.Count == before + 1 && Pointer(), tool + " commits once and exits");
				Check(_lastAnnotationDrawingCommand == tool, tool + " remains repeatable");
			}
			const string rewritten = "原文 A\n第十二行 123";
			var edited = new List<(string Tool, string Id)>();
			foreach (var tool in new[] { "text", ArrowCalloutTool, CloudCalloutTool, RectCloudCalloutTool })
			{
				int before = AnnotsHere.Count;
				SetAnnotTool(tool);
				if (tool != "text")
				{
					AnnotPointerPressed((45, 225));
					if (tool == RectCloudCalloutTool) AnnotPointerPressed((133, 298));
					if (tool == CloudCalloutTool)
					{
						AnnotPointerPressed((133, 225));
						AnnotPointerPressed((133, 298));
						AnnotMultiPointFinish();
					}
					Check(_annotTool == tool && _inlineTextEditor == null, tool + " waits for label");
				}
				AnnotPointerPressed((260, 264));
				var editor = _inlineTextEditor!;
				await RegionWaitAsync(() => editor.IsLoaded && ReferenceEquals(FocusManager.GetFocusedElement(editor.XamlRoot), editor),
					tool + " focused on first edit");
				Check(editor.ActualHeight > 0 && editor.Height > 0 && _annotTool == tool, tool + " empty first line");
				await RegionWaitAsync(() => _annotationCaret is { Visibility: Visibility.Visible } caret && caret.Y2 > caret.Y1,
					tool + " visible caret for empty text");
				if (_annotationBlink != null)
				{
					await RegionWaitAsync(() => _annotationCaret!.Opacity == 0, tool + " caret off");
					await RegionWaitAsync(() => _annotationCaret!.Opacity == 1, tool + " caret on");
				}
				Check(_annotationCaret!.Opacity == 1, tool + " insertion caret");
				Check(_inlineTextSpec is { FontSize: 14, TextBoxMinHeight: 21, TextBoxMinHeightFollowsFont: true }
					&& _inlineMinHeight == 21 && _propTextMinHeight!.Value == 21,
					tool + " 14 pt starts at a 21 pt minimum");
				Check(_inlineTextSpec!.TextVerticalAlignment == 1 && _inlineVerticalAlignment == 1 &&
					_propTextVerticalAlignment!.SelectedIndex == 1 && _inlineAlignment == 0,
					tool + " new text is vertically centered and left aligned");
				double DraftHeight() => TextFrameSideLength(_inlineTextFramePoints![0], _inlineTextFramePoints[3]);
				Check(Math.Abs(DraftHeight() - 21) < 0.01, tool + " first visible frame is 21 pt");
				if (tool != "text")
					Check(_inlineTextSpec!.TextBoxHeight == 21, tool + " preview and first edit share the compact frame");
				PropTextSize.Value = 15;
				Check(_propTextMinHeight!.Value == 23 && Math.Abs(DraftHeight() - 23) < 0.01,
					tool + " changing size before typing updates the frame");
				PropTextSize.Value = 14;
				const string sample = "原文 A\n第二行 123";
				SetInlineText(sample);
				Check(SelectInlineAnnotationText(editor) && editor.Document.Selection.StartPosition == 0 &&
					editor.Document.Selection.EndPosition == sample.Length && GetInlineText() == sample, tool + " selects only multiline text");
				Check(_annotationCaret.Visibility == Visibility.Collapsed, tool + " selection hides caret");
				ChangeTextFormat(size: 15);
				Check(_inlineMinHeight == 23 && _propTextMinHeight!.Value == 23, tool + " selected 15 pt rounds to 23 pt");
				SelectInlineAnnotationText(editor);
				ChangeTextFormat(size: 14);
				FinishInlineText();
				Check(_annotationCaret == null && _annotationBlink == null && AnnotsHere.Count == before + 1 && Pointer(), tool + " completion returns to pointer");
				var spec = AnnotsHere.Last();
				Check(spec.TextBoxMinHeight == 21 && spec.TextBoxHeight > 21, tool + " multiple lines grow above the minimum");
				BeginInlineText(spec);
				Check(!SelectInlineAnnotationText(editor) && SelectInlineAnnotationText(_inlineTextEditor!) &&
					_inlineTextEditor!.Document.Selection.EndPosition == sample.Length, tool + " reopened selection");
				var reopened = _inlineTextEditor!;
				ApplyNativeAnnotationText(reopened, new("原文 A\r\n第行 123", 7, 0, NativeImeCloseReason.Blur));
				Check(GetInlineText() == "原文 A\n第行 123" && reopened.Document.Selection.StartPosition == 6,
					tool + " delete within the second line");
				ApplyNativeAnnotationText(reopened, new("原文 A\r\n第十二行 123", 9, 0, NativeImeCloseReason.Blur));
				Check(GetInlineText() == rewritten && reopened.Document.Selection.StartPosition == 8,
					tool + " insert before the original suffix");
				FinishInlineText();
				Check(AnnotsHere.Count == before + 1 && spec.Text == rewritten, tool + " re-edit does not duplicate");
				edited.Add((tool, spec.Id));
			}
			SetAnnotTool("text");
			AnnotPointerPressed((285, 420));
			SetInlineText("switch");
			SetAnnotTool("ellipse");
			Check(_annotTool == "ellipse" && AnnotsHere.Last().Text == "switch", "explicit tool switch takes precedence");
			SetAnnotTool("text");
			AnnotPointerPressed((285, 460));
			int count = AnnotsHere.Count;
			FinishInlineText();
			Check(AnnotsHere.Count == count && Pointer(), "empty text ends without a second box");
			foreach (var tool in new[] { "highlight", "underline", "squiggly", "strikeout" })
			{
				SetAnnotTool(tool);
				await EnsureTextSnapshotAsync();
				var text = _textSnap!;
				int offset = text.RawChars(0, text.Count).IndexOf("ANNOTATION", StringComparison.Ordinal);
				Check(offset >= 0, tool + " fixture text");
				var boxes = text.RectsTopLeft(offset, 10);
				var first = boxes[0];
				var last = boxes[^1];
				var end = (last.X + last.Width / 2, last.Y + last.Height / 2);
				AnnotPointerPressed((first.X + first.Width / 2, first.Y + first.Height / 2));
				AnnotPointerMoved(end);
				AnnotPointerReleased(end);
				Check(Pointer() && AnnotsHere.Count == ++count && AnnotsHere.Last().Type == tool, tool + " ends after text drag");
			}
			var source = AnnotsHere.First(a => a.Type == "rect");
			var target = AnnotsHere.First(a => a.Type == "ellipse");
			source.Color = 0xff24ac67;
			var original = target.Color;
			SelectAnnot(source);
			FormatPainter_Click(MenuFormatPainter, new RoutedEventArgs());
			Check(_formatPainterActive && !FormatPainterAwaitingSource, "one selected source switches straight to brush");
			Check(ApplyFormatPainterTo([target]) && target.Color == source.Color && _formatPainterActive,
				"apply captured stroke and keep brush active");
			CancelFormatPainter();
			await _s.Undo.UndoAsync();
			Check(target.Color == original, "undo painted appearance");
			SelectAnnotationSet([source, target]);
			Check(BeginFormatPainter() && FormatPainterAwaitingSource, "multiple sources require explicit pick");
			CancelFormatPainter();
			SelectAnnot(null);
			Check(BeginFormatPainter() && FormatPainterAwaitingSource, "no source requires explicit pick");
			var p = ToDip(AnnotsHere.Last(a => a.Type == "text").Pts[0]);
			Check(FormatPainterPointerPressed(p) && !FormatPainterAwaitingSource, "pick source on page");
			FormatPainterPointerReleased(p);
			CancelFormatPainter();
			Check(TglAnnotationVisibility.IsChecked == true && _annotationsVisible, "annotations visible by default");
			SelectAnnot(source);
			var ids = AnnotsHere.Select(a => a.Id).ToArray();
			var revision = _s.AnnotationPreviewRevision;
			void Toggle(bool show)
			{
				TglAnnotationVisibility.IsChecked = show;
				AnnotationVisibility_Click(TglAnnotationVisibility, new RoutedEventArgs());
			}
			var hit = ToDip(source.Pts[0]);
			Check(HitTestAnnot(hit) != null, "annotation at test point");
			Toggle(false);
			await RegionWaitAsync(() => TglAnnotationVisibility.Content is Microsoft.UI.Xaml.Controls.Image { Tag: string tag } &&
				tag.StartsWith("AnnotationsHidden|False|", StringComparison.Ordinal), "hidden icon");
			Check(!_annotationsVisible && AnnotLayer.Visibility == Visibility.Collapsed && HitTestAnnot(hit) == null &&
				GetSelectedAnnotationSet().Count == 0, "hidden annotations are not selected or pickable");
			Check(_s.AnnotationPreviewRevision == revision && ids.SequenceEqual(AnnotsHere.Select(a => a.Id)), "view change preserves document");
			Toggle(true);
			await RegionWaitAsync(() => TglAnnotationVisibility.Content is Microsoft.UI.Xaml.Controls.Image { Tag: string tag } &&
				tag.StartsWith("AnnotationsShown|True|", StringComparison.Ordinal), "visible icon");
			Check(_annotationsVisible && AnnotLayer.Visibility == Visibility.Visible && HitTestAnnot(hit) != null, "shown annotations are pickable again");
			Toggle(false);
			SetAnnotTool("rect");
			Check(_annotationsVisible && _annotTool == "rect", "starting a new markup restores visibility");
			AnnotPointerPressed((80, 520));
			Toggle(false);
			Check(_annotationsVisible && TglAnnotationVisibility.IsChecked == true && _polyPts.Count == 1, "unfinished drawing preserved");
			AnnotPointerPressed((180, 640));
			Check(Pointer(), "complete interrupted rectangle");
			Toggle(false);
			Check(await SaveCurrentPdfAsync() && await OpenPdfAsync(_doc.FilePath, forceReload: true), "save while hidden and reopen");
			Toggle(true);
			Check(ids.All(id => AnnotsHere.Any(a => a.Id == id)), "all original annotations survive hidden save");
			foreach (var (tool, id) in edited)
			{
				var box = AnnotsHere.Single(a => a.Id == id);
				Check(box.Text == rewritten, tool + " only the rewritten text survives reopening");
				Check(box.TextBoxMinHeightFollowsFont && box.TextBoxMinHeight == 21, tool + " font tracking survives reopening");
				SelectAnnot(box);
				Check(box.TextVerticalAlignment == 1 && _propTextVerticalAlignment!.SelectedIndex == 1,
					tool + " vertical centering survives editing and reopening");
				ChangeTextFormat(size: 20);
				Check(box.TextBoxMinHeight == 30 && _propTextMinHeight!.Value == 30 && box.TextBoxHeight > 30,
					tool + " resizing text updates its minimum and fits both lines");
				ChangeTextLayout(minHeight: 42);
				Check(!box.TextBoxMinHeightFollowsFont && box.TextBoxMinHeight == 42, tool + " explicit height overrides default");
				await _s.Undo.UndoAsync();
				Check(box.TextBoxMinHeightFollowsFont && box.TextBoxMinHeight == 30, tool + " undo restores font tracking");
				ChangeTextLayout(minHeight: 42);
				ChangeTextFormat(size: 10);
				Check(!box.TextBoxMinHeightFollowsFont && box.TextBoxHeight == 42, tool + " manual frame resists font changes");
				double spare = box.TextBoxHeight - TextAnnotationGeometry.ContentHeight(box);
				Check(spare > 0 && Math.Abs(TextAnnotationGeometry.VerticalOffset(box) - spare / 2) < 0.001,
					tool + " spare height is shared equally above and below");
				ChangeTextLayout(vertical: 2);
				Check(Math.Abs(TextAnnotationGeometry.VerticalOffset(box) - spare) < 0.001,
					tool + " explicit bottom alignment overrides the default");
				await _s.Undo.UndoAsync();
				Check(box.TextVerticalAlignment == 1, tool + " undo restores centered alignment");
				ChangeTextLayout(minHeight: 0);
				ChangeTextFormat(size: 14);
				Check(!box.TextBoxMinHeightFollowsFont && box.TextBoxMinHeight == 0 && box.TextBoxHeight == box.TextContentHeight,
					tool + " zero keeps content-only sizing");
			}
			var single = AnnotsHere.Single(a => a.Text == "switch");
			SelectAnnot(single);
			Check(single.TextBoxMinHeight == 21 && single.TextBoxHeight >= 21, "single line respects the default minimum");
			Check(single.TextBoxHeight > single.TextContentHeight && single.TextVerticalAlignment == 1 &&
				Math.Abs(2 * TextAnnotationGeometry.VerticalOffset(single) + TextAnnotationGeometry.ContentHeight(single) - single.TextBoxHeight) < 0.001,
				"single line is centered in the default frame");
			var drag = BeginTextFrameResize(single);
			ResizeTextFrame(drag, 5, 0, 24);
			Check(!single.TextBoxMinHeightFollowsFont && single.TextBoxMinHeight == drag.Height + 24, "vertical drag overrides tracking");
			drag.Before.Apply(single);
			ResizeTextFrame(drag, 3, 40, 0);
			Check(single.TextBoxMinHeightFollowsFont && single.TextBoxMinHeight == 21, "horizontal drag keeps tracking");
			drag.Before.Apply(single);
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, checks }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, checks, Error = ex.ToString() }));
			Environment.Exit(1);
		}
	}
}
