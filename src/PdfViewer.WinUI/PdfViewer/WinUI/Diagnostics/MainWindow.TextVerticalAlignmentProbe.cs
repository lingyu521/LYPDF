using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Polygon = Microsoft.UI.Xaml.Shapes.Polygon;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record AlignmentInkSample(double FrameWidth, double FrameHeight, double FrameTop,
		double InkTop, double InkBottom, double TopGap, double BottomGap, double FrameLeft, double InkLeft, double InkRight);

	private async Task RunTextVerticalAlignmentProbeAsync(string directory)
	{
		string resultPath = Path.Combine(directory, "text-vertical-alignment.json");
		string target = Path.Combine(directory, $"text-vertical-{Guid.NewGuid():N}.pdf");
		AlignmentInkSample[] automatic = new AlignmentInkSample[3];
		AlignmentInkSample[] manual = new AlignmentInkSample[3];
		AlignmentInkSample[] screenAutomatic = new AlignmentInkSample[3];
		AlignmentInkSample[] screenManual = new AlignmentInkSample[3];
		double[] screenY = new double[3];
		double[] editorY = new double[3];
		double[] editingFrameY = new double[3];
		double[] editorX = new double[3];
		double[] editingFrameX = new double[3];
		try
		{
			await Task.Run(() => PdfBlankDocument.WriteNew(target, 400, 400, 1));
			RegionCheck(await OpenPdfAsync(target), "open an isolated blank alignment fixture");
			await WaitForTextProbeLayoutAsync();
			await CheckEditingInkAsync(directory);
			await CheckPointerCaretAsync(directory);
			const string singleLine = "FRAME";
			AnnotSpec text = new()
			{
				Type = "text", Text = singleLine, FontFamily = "Arial", FontSize = 20, Color = 0xFF000000,
				TextFrame = true, TextFrameColor = 0xFFFF0000, Thickness = 1.5,
				Pts = [new PdfPoint(90, 170), new PdfPoint(200, 210)]
			};
			RegionCheck(RegenerateText(text), "build text appearance");
			CommitSpec(text);
			SelectAnnot(text);
			RegionCheck(Equals(PropTextAlignment.Header, UiText.L("水平对齐")), "horizontal alignment label");
			double naturalHeight = TextAnnotationGeometry.FrameHeight(text);
			double naturalWidth = text.TextBoxWidth!.Value;
			for (int alignment = 0; alignment < 3; alignment++)
			{
				SelectAnnot(text);
				_propTextVerticalAlignment!.SelectedIndex = alignment;
				RegionCheck(text.TextVerticalAlignment == alignment && text.TextBoxMinHeight == 0 &&
					_propTextMinHeight!.Value == 0 && Math.Abs(TextAnnotationGeometry.FrameHeight(text) - naturalHeight) < 0.01 &&
					Math.Abs(text.TextBoxWidth!.Value - naturalWidth) < 0.01, "automatic frame keeps its natural dimensions for every alignment");
				screenAutomatic[alignment] = await MeasureWinUiTextInkAsync(text);
				automatic[alignment] = await SaveAndMeasureAsync(text, alignment);
				RegionCheck(Math.Abs(automatic[alignment].FrameHeight - automatic[0].FrameHeight) <= 1 &&
					Math.Abs(automatic[alignment].FrameWidth - automatic[0].FrameWidth) <= 1 &&
					Math.Abs(automatic[alignment].InkTop - automatic[0].InkTop) <= 0.75,
					"saved automatic frame keeps its dimensions and leaves the glyphs in place");
			}

			var savedContours = text.TextOutline;
			var savedRuns = text.TextRuns;
			int undoDepth = _undo.UndoCount;
			bool wasDirty = _undo.IsDirty;
			double viewX = Scroller.HorizontalOffset, viewY = Scroller.VerticalOffset;
			BeginInlineText(text);
			InlineTextLayer.UpdateLayout();
			_inlineTextEditor!.Document.Selection.SetRange(1, 1);
			_inlineTextEditor.StartBringIntoView();
			await Task.Delay(100);
			FinishInlineText();
			RegionCheck(ReferenceEquals(text.TextOutline, savedContours) && ReferenceEquals(text.TextRuns, savedRuns) &&
				_undo.UndoCount == undoDepth && _undo.IsDirty == wasDirty,
				"entering, moving the caret and leaving preserves the original appearance and undo history");
			RegionCheck(Math.Abs(Scroller.HorizontalOffset - viewX) <= 1 && Math.Abs(Scroller.VerticalOffset - viewY) <= 1,
				"focusing the annotation does not pan the document viewport");
			BeginInlineText(text);
			RegionCheck(_inlineTextEditor != null, "open the editor on the chosen annotation");
			double editorHeight = _inlineTextEditor!.Height;
			double editorWidth = _inlineTextEditor.Width;
			_inlineTextEditor.Document.GetRange(singleLine.Length, singleLine.Length).SetText(Microsoft.UI.Text.TextSetOptions.None, "\r");
			ResizeInlineText();
			RegionCheck(_inlineTextEditor.Height > editorHeight + 5 && Math.Abs(_inlineTextEditor.Width - editorWidth) < 1,
				"an explicit empty last line increases frame height without changing width");
			_inlineTextEditor.Document.GetRange(singleLine.Length, singleLine.Length + 1).SetText(Microsoft.UI.Text.TextSetOptions.None, "");
			ResizeInlineText();
			RegionCheck(Math.Abs(_inlineTextEditor.Height - editorHeight) < 1, "removing an empty last line restores the original height");
			_inlineTextEditor.Document.GetRange(singleLine.Length, singleLine.Length).SetText(Microsoft.UI.Text.TextSetOptions.None, "\rEXTRA WIDE LABEL");
			ResizeInlineText();
			RegionCheck(_inlineTextEditor.Height > editorHeight + 5 && _inlineTextEditor.Width > editorWidth + 5,
				"editor frame grows when the second, wider line is typed");
			_inlineTextEditor.Document.GetRange(singleLine.Length, GetInlineText().Length).SetText(Microsoft.UI.Text.TextSetOptions.None, "");
			ResizeInlineText();
			RegionCheck(Math.Abs(_inlineTextEditor.Height - editorHeight) < 1 && Math.Abs(_inlineTextEditor.Width - editorWidth) < 1,
				"editor frame shrinks when the second line is removed");
			FinishInlineText();
			SelectAnnot(text);
			PropTextSize.Value = 30;
			RegionCheck(TextAnnotationGeometry.FrameHeight(text) > naturalHeight && text.TextBoxWidth > naturalWidth,
				"automatic frame grows with font size");
			PropTextSize.Value = 20;
			RegionCheck(Math.Abs(TextAnnotationGeometry.FrameHeight(text) - naturalHeight) < 0.1 &&
				Math.Abs(text.TextBoxWidth!.Value - naturalWidth) < 0.1, "automatic frame shrinks with font size");

			text.TextBoxMinWidth = 180;
			RegionCheck(RegenerateText(text), "author a frame wider than its text");
			_propTextMinHeight!.Value = 120;
			PdfPoint[] authoredFrame = TextAnnotationGeometry.Frame(text).ToArray();
			for (int alignment = 0; alignment < 3; alignment++)
			{
				SelectAnnot(text);
				PropTextAlignment.SelectedIndex = alignment;
				RegionCheck(text.TextAlignment == alignment && TextAnnotationGeometry.Frame(text).SequenceEqual(authoredFrame),
					"horizontal property moves text inside the existing frame");
				_propTextVerticalAlignment!.SelectedIndex = alignment;
				RegionCheck(text.TextVerticalAlignment == alignment && TextAnnotationGeometry.Frame(text).SequenceEqual(authoredFrame),
					"vertical property moves text inside the existing frame");
				PropTextAlignment.SelectedIndex = (alignment + 1) % 3;
				_propTextVerticalAlignment.SelectedIndex = (alignment + 1) % 3;
				BeginInlineText(text);
				PropTextAlignment.SelectedIndex = alignment;
				_propTextVerticalAlignment.SelectedIndex = alignment;
				RegionCheck(PropTextAlignment.SelectedIndex == alignment && _propTextVerticalAlignment.SelectedIndex == alignment,
					"the property panel shows the current alignment while editing");
				RegionCheck(_inlineTextFrame!.Points.Select(point => new PdfPoint(point.X * 0.75, point.Y * 0.75))
					.Zip(authoredFrame).All(pair => TextFrameSideLength(pair.First, pair.Second) < 0.01),
					"both edit-time alignment changes keep the frame corners fixed");
				RegionCheck(_inlineTextEditor != null && _inlineTextFrame is { Points.Count: 4 }, "inline editor shows the authored frame");
				editorY[alignment] = Canvas.GetTop(_inlineTextEditor!);
				editorX[alignment] = Canvas.GetLeft(_inlineTextEditor!);
				editingFrameY[alignment] = _inlineTextFrame!.Points.Min(point => point.Y);
				editingFrameX[alignment] = _inlineTextFrame.Points.Min(point => point.X);
				FinishInlineText();
				RegionCheck(text.TextAlignment == alignment && text.TextVerticalAlignment == alignment && text.TextBoxMinHeight == 120 &&
					TextAnnotationGeometry.Frame(text).SequenceEqual(authoredFrame), "inline edit commits alignment and preserves both authored dimensions");
				FrameworkElement painted = FindVisibleGlyphHost(text);
				screenY[alignment] = Canvas.GetTop(painted);
				screenManual[alignment] = await MeasureWinUiTextInkAsync(text);
				manual[alignment] = await SaveAndMeasureAsync(text, alignment);
			}
			RegionCheck(MovesForward(screenY) && MovesForward(editorY) && MovesForward(editorX) &&
				editingFrameY.Max() - editingFrameY.Min() <= 0.5 && editingFrameX.Max() - editingFrameX.Min() <= 0.5,
				"visible glyphs and inline editor move within the stationary frame");
			RegionCheck(MovesForward(manual.Select(item => item.InkTop).ToArray()) &&
				MovesForward(manual.Select(item => item.InkLeft).ToArray()) &&
				manual.Max(item => item.FrameTop) - manual.Min(item => item.FrameTop) <= 0.75 &&
				manual.Max(item => item.FrameLeft) - manual.Min(item => item.FrameLeft) <= 0.75,
				"the saved PDF moves glyphs in both axes while preserving the frame");
			RegionCheck(Math.Abs(manual[1].TopGap - manual[1].BottomGap) <= 1.5, "visible text is centered between the actual frame strokes");
			RegionCheck(Math.Abs(manual[2].BottomGap - manual[0].TopGap) <= 1.5, "bottom and top alignment have matching visible edge margins");
			RegionCheck(manual[0].TopGap + 10 < manual[1].TopGap && manual[1].TopGap + 10 < manual[2].TopGap,
				"top, center and bottom are distinct in the authored frame");
			CheckScreenInk(screenAutomatic, automatic, "automatic frame");
			CheckScreenInk(screenManual, manual, "authored frame");

			SelectAnnot(text);
			PropTextAlignment.SelectedIndex = 1;
			await _undo.UndoAsync();
			RegionCheck(text.TextAlignment == 2 && text.TextVerticalAlignment == 2 &&
				TextAnnotationGeometry.Frame(text).SequenceEqual(authoredFrame), "undo restores alignment without moving the frame");
			await _undo.RedoAsync();
			RegionCheck(text.TextAlignment == 1 && text.TextVerticalAlignment == 2 &&
				TextAnnotationGeometry.Frame(text).SequenceEqual(authoredFrame), "redo changes only horizontal alignment");
			await _undo.UndoAsync();

			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(target), "reopen saved PDF in the reader");
			AnnotSpec reopened = AnnotsHere.Single(spec => spec.Id == text.Id);
			SelectAnnot(reopened);
			RegionCheck(PropTextAlignment.SelectedIndex == 2 && _propTextVerticalAlignment!.SelectedIndex == 2 &&
				_propTextMinHeight.Value == 120 && TextAnnotationGeometry.Frame(reopened).SequenceEqual(authoredFrame),
				"reopened properties match saved right/bottom alignment and the stationary frame");
			_propTextMinHeight.Value = 0;
			RegionCheck(Math.Abs(TextAnnotationGeometry.FrameHeight(reopened) - naturalHeight) < 0.1, "clearing minimum height restores natural frame");
			reopened.TextBoxMinWidth = 0;
			reopened.TextAlignment = reopened.TextVerticalAlignment = 0;
			RegionCheck(RegenerateText(reopened), "reset the fixture before testing resize handles");
			await VerifyTextFrameDragAsync(reopened);
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = true, Output = target, Automatic = automatic, Manual = manual, ScreenAutomatic = screenAutomatic, ScreenManual = screenManual, ScreenY = screenY, EditorX = editorX, EditorY = editorY, EditingFrameX = editingFrameX, EditingFrameY = editingFrameY }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), Output = target, Automatic = automatic, Manual = manual, ScreenAutomatic = screenAutomatic, ScreenManual = screenManual, ScreenY = screenY, EditorY = editorY, EditingFrameY = editingFrameY }));
			Environment.Exit(1);
		}

		async Task<AlignmentInkSample> SaveAndMeasureAsync(AnnotSpec expected, int alignment)
		{
			RegionCheck(await SaveCurrentPdfAsync(), "save the actual PDF");
			using var gate = await PdfiumGate.EnterAsync();
			using PdfDocument saved = new(target);
			AnnotSpec reread = AnnotPdfReader.Read(saved)[0].Single(spec => spec.Id == expected.Id);
			RegionCheck(reread.TextAlignment == expected.TextAlignment && reread.TextVerticalAlignment == alignment &&
				TextAnnotationGeometry.Frame(reread).SequenceEqual(TextAnnotationGeometry.Frame(expected)) &&
				reread.TextBoxMinHeight == expected.TextBoxMinHeight &&
				reread.TextFrame && reread.EffectiveTextFrameColor == expected.EffectiveTextFrameColor,
				"saved frame, alignment and authored height round-trip");
			return MeasureFrameAndInk(saved.RenderThumbnail(0, 800));
		}

		static bool MovesForward(double[] positions) =>
			positions[0] + 10 < positions[1] && positions[1] + 10 < positions[2];
	}

	// OpenPdfAsync can finish before fit-to-page is recomputed for the new
	// tab. Compare unedited pixels only at a stable zoom and arranged size.
	private async Task WaitForTextProbeLayoutAsync()
	{
		(double Zoom, double Width, double Height) previous = default;
		int stable = 0;
		await RegionWaitAsync(() =>
		{
			var current = (_zoom, ContentHost.ActualWidth, ContentHost.ActualHeight);
			bool ready = !_s.WaitingForFirstPage && !_anchorPending && !_pendingRender &&
				ContentHost.ActualWidth > 0 && ContentHost.ActualHeight > 0 &&
				Math.Abs(ContentHost.ActualWidth - ContentHost.Width) < 1 &&
				Math.Abs(ContentHost.ActualHeight - ContentHost.Height) < 1;
			stable = ready && current == previous ? stable + 1 : 0;
			previous = current;
			return stable >= 3;
		}, "fit-to-page layout is stable for text comparison");
	}

	private async Task CheckEditingInkAsync(string directory)
	{
		var rows = new System.Collections.Generic.List<object>();
		var cases = new (string Font, string Text, double Size, int Align, double Width, double Height, bool Legacy, bool Dark)[]
		{
			("Arial", "FRAME", 20, 0, 0, 0, false, false),
			("Microsoft YaHei", "房间名称\n楼梯间", 24, 0, 0, 0, false, false),
			("Microsoft YaHei", "房间名称\n楼梯间", 20, 1, 130, 100, false, false),
			("Arial", "FRAME\nOFFICE", 20, 2, 130, 100, false, false),
			("Microsoft YaHei", "原文你好", 16, 0, 72, 125, false, false),
			("Arial", "glyph gyjp", 19, 1, 130, 80, false, true),
			("Microsoft YaHei", "原文你好", 16, 0, 72, 125, true, false),
			("Microsoft YaHei", "原文你好", 16, 1, 155, 125, true, true),
			("Arial", "glyph gyjp", 19, 2, 160, 80, true, true)
		};
		foreach (var item in cases)
		{
			var sample = new AnnotSpec { Type = "text", Text = item.Text, FontFamily = item.Font,
				FontSize = item.Size, Color = 0xFF00BA00, TextAlignment = item.Align, TextVerticalAlignment = item.Align,
				TextBoxMinWidth = item.Width, TextBoxMinHeight = item.Height, TextFrame = true, TextFrameColor = 0xFF3165AA,
				FillColor = item.Dark ? 0xFF1C2531u : 0u, FillOpacity = 1,
				Pts = [new PdfPoint(90, 95), new PdfPoint(220, 195)] };
			RegionCheck(RegenerateText(sample), "create an identifiable green glyph sample");
			// Keep the fixture at the same glyph coordinates used by the previous
			// editor regression. The alignment probe above exercises moving glyphs.
			TextAnnotationGeometry.PlaceFrameAtGlyphOrigin(sample, new PdfPoint(90, 95));
			if (item.Legacy)
			{
				sample.TextContentWidth = null;
				sample.TextContentHeight = null;
			}
			var originalContours = sample.TextOutline;
			int undoDepth = _undo.UndoCount;
			AnnotsHere.Add(sample);
			RebuildAnnotLayer();
			double? lastGlyphOffset = item.Text == "原文你好" ? 3 * ViewportZoomMath.PtToDip(item.Size) * _zoom * RootGrid.XamlRoot.RasterizationScale : null;
			var before = await GreenInkBandsAsync(lastGlyphOffset);
			BeginInlineText(sample);
			var during = await GreenInkBandsAsync(lastGlyphOffset);
			var editor = _inlineTextEditor!;
			if (item.Dark && !item.Legacy)
				await CheckPageBackdropAsync(editor);
			var framePts = _inlineTextFrame!.Points.ToArray();
			var frame = TextAnnotationGeometry.Frame(sample);
			bool frameStable = framePts.Zip(frame).All(pair =>
				Math.Abs(pair.First.X - ViewportZoomMath.PtToDip(pair.Second.X)) <= .25 &&
				Math.Abs(pair.First.Y - ViewportZoomMath.PtToDip(pair.Second.Y)) <= .25);
			var first = editor.Document.GetRange(0, 0);
			string editorText = GetInlineText();
			var positions = Enumerable.Range(0, editorText.Length + 1).Select(i =>
			{
				var r = editor.Document.GetRange(i, i);
				r.GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left, Microsoft.UI.Text.VerticalCharacterAlignment.Baseline,
					Microsoft.UI.Text.PointOptions.ClientCoordinates | Microsoft.UI.Text.PointOptions.AllowOffClient | Microsoft.UI.Text.PointOptions.Start, out var point);
				return new { i, point.X, point.Y, r.CharacterFormat.Name, r.CharacterFormat.Size, stretch = r.CharacterFormat.FontStretch.ToString() };
			}).ToArray();
			first.GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left, Microsoft.UI.Text.VerticalCharacterAlignment.Baseline,
				Microsoft.UI.Text.PointOptions.ClientCoordinates | Microsoft.UI.Text.PointOptions.AllowOffClient | Microsoft.UI.Text.PointOptions.Start, out var baseline);
			FinishInlineText();
			var after = await GreenInkBandsAsync(lastGlyphOffset);
			rows.Add(new { font = sample.FontFamily, size = sample.FontSize, text = sample.Text, item.Legacy, item.Dark, frameStable, before, during, after, editorText, positions,
				family = editor.FontFamily.Source, controlStretch = editor.FontStretch.ToString(), width = editor.Width, height = editor.Height,
				baseline = new { baseline.X, baseline.Y }, zoom = _zoom, dpi = RootGrid.XamlRoot.RasterizationScale });
			File.WriteAllText(Path.Combine(directory, "text-editor-ink.json"), JsonSerializer.Serialize(rows));
			RegionCheck(frameStable && ReferenceEquals(originalContours, sample.TextOutline) && _undo.UndoCount == undoDepth &&
				(!item.Legacy || sample.TextContentWidth == null && sample.TextContentHeight == null),
				"opening and closing retains the original frame, contours and legacy metadata");
			RegionCheck(before.Length == sample.Text.Split('\n').Length && before.Length == during.Length &&
				before.Length == after.Length && before.Zip(after).All(pair => EdgesNear(pair.First, pair.Second, item.Legacy ? 1 : 0)),
				"editing preserves every visible line and restores the saved glyph positions");
			int tolerance = (int)Math.Ceiling(Math.Max(1.0, _zoom * RootGrid.XamlRoot.RasterizationScale) * 2);
			RegionCheck(before.Zip(during).All(pair => EdgesNear(pair.First, pair.Second, tolerance) &&
				Math.Abs(pair.First.LastGlyphWidth - pair.Second.LastGlyphWidth) <= tolerance), "editable glyph edges and last character agree with the reading view");
			AnnotsHere.Remove(sample);
			RebuildAnnotLayer();
		}
		static bool EdgesNear(InkBand a, InkBand b, int tolerance) => Math.Abs(a.Left - b.Left) <= tolerance &&
			Math.Abs(a.Right - b.Right) <= tolerance && Math.Abs(a.Top - b.Top) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance;
	}

	private sealed record InkBand(int Left, int Top, int Right, int Bottom, int LastGlyphWidth = 0);

	private async Task CheckPointerCaretAsync(string directory)
	{
		const string source = "ABCDEFG\n原文你好";
		const int firstInsertion = 3, secondInsertion = 10;
		var sample = new AnnotSpec
		{
			Type = "text", Text = source, FontFamily = "Microsoft YaHei", FontSize = 24,
			TextBoxMinWidth = 190, TextBoxMinHeight = 135, TextFrame = true,
			TextFrameColor = 0xFF3165AA, Color = 0xFF202020,
			Pts = [new PdfPoint(100, 100), new PdfPoint(290, 235)]
		};
		RegionCheck(RegenerateText(sample), "build the manual frame used to exercise caret placement");
		AnnotsHere.Add(sample);
		RebuildAnnotLayer();
		BeginInlineText(sample);
		await SettleEditorAsync();
		// Resolve the real insertion points from WinUI's document layout. Use those
		// visual positions as the inputs to the separate annotation pointer handlers.
		var firstClick = LocateCaret(_inlineTextEditor!, firstInsertion);
		var secondClick = LocateCaret(_inlineTextEditor!, secondInsertion);
		FinishInlineText();
		SelectAnnot(null);
		RootGrid.UpdateLayout();

		RegionCheck(OpenAnnotationPropertiesAt(firstClick), "double-clicking the line opens the annotation editor");
		await SettleEditorAsync();
		var editor = _inlineTextEditor!;
		int openingCaret = editor.Document.Selection.StartPosition;
		RegionCheck(openingCaret == firstInsertion && editor.Document.Selection.EndPosition == firstInsertion,
			$"double-click enters edit at the clicked insertion point (expected {firstInsertion}, actual {openingCaret})");
		RegionCheck(TryPlaceInlineTextCaret(editor, secondClick), "clicking visible characters on the second line places the caret");
		RegionCheck(editor.Document.Selection.StartPosition == secondInsertion && editor.Document.Selection.EndPosition == secondInsertion,
			$"a click matches the second line insertion point (expected {secondInsertion}, actual {editor.Document.Selection.StartPosition})");
		editor.Document.Selection.SetText(Microsoft.UI.Text.TextSetOptions.None, "插");
		string inserted = GetInlineText();
		RegionCheck(inserted == source.Insert(secondInsertion, "插"), "typed text goes where the pointer placed the caret");

		RootGrid.UpdateLayout();
		var corners = TextAnnotationGeometry.Frame(sample);
		double left = corners[0].X, top = corners[0].Y;
		double right = corners[2].X, bottom = corners[2].Y;
		var toContent = SelectionLayer.TransformToVisual(ContentHost);
		var insideBlank = toContent.TransformPoint(new Windows.Foundation.Point(ViewportZoomMath.PtToDip(right - 12),
			ViewportZoomMath.PtToDip(bottom - 14)));
		var outside = toContent.TransformPoint(new Windows.Foundation.Point(ViewportZoomMath.PtToDip(left - 12),
			ViewportZoomMath.PtToDip(top - 14)));
		RegionCheck(InlineTextFrameContains(insideBlank) && !InlineTextFrameContains(outside),
			"the manually enlarged frame receives clicks even in its blank area");
		RegionCheck(TryPlaceInlineTextCaret(editor, insideBlank) && ReferenceEquals(_inlineTextEditor, editor),
			"clicking blank space inside the frame preserves the same editable draft");
		FinishInlineText();
		RegionCheck(sample.Text == inserted, "finishing the edit commits the text at the clicked insertion point");
		File.WriteAllText(Path.Combine(directory, "text-pointer-caret.json"), JsonSerializer.Serialize(new
		{
			Passed = true, OpeningCaret = openingCaret, SecondLineCaret = secondInsertion, Result = inserted, Zoom = _zoom,
			Dpi = RootGrid.XamlRoot.RasterizationScale
		}));
		SelectAnnot(null);
		AnnotsHere.Remove(sample);
		RebuildAnnotLayer();

		async Task SettleEditorAsync()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			RootGrid.UpdateLayout();
			RegionCheck(_inlineTextEditor is { IsLoaded: true }, "the annotation editor is loaded for caret testing");
		}

		Windows.Foundation.Point LocateCaret(RichEditBox editor, int index)
		{
			editor.Document.GetRange(index, index).GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left,
				Microsoft.UI.Text.VerticalCharacterAlignment.Baseline,
				Microsoft.UI.Text.PointOptions.ClientCoordinates | Microsoft.UI.Text.PointOptions.AllowOffClient |
				Microsoft.UI.Text.PointOptions.Start, out var measured);
			RegionCheck(measured.Y > 0, "the editor returned the baseline for the target caret");
			var target = new Windows.Foundation.Point(measured.X + 1, measured.Y - ViewportZoomMath.PtToDip(sample.FontSize) * 0.3);
			return editor.TransformToVisual(ContentHost).TransformPoint(target);
		}
	}

	// A transparent native edit must retain the page beneath it. Test the same physical
	// coordinates and pixel buffer supplied to the EDIT's background brush at the current DPI.
	private async Task CheckPageBackdropAsync(RichEditBox editor)
	{
		RegionCheck(TryGetNativeTextBounds(editor, out _, out var textArea), "editor screen rectangle");
		RegionCheck(TryGetNativeTextBounds(Scroller, out _, out var viewport), "reading viewport screen rectangle");
		var withEditor = await WeTypePageBackdrop.CaptureAsync(Scroller, viewport, textArea);
		RegionCheck(withEditor != null, "capture regular editor on the dark fill");
		var ordinary = CountPixels(withEditor!);
		RegionCheck(ordinary.Count > 16 && ordinary.Dark >= ordinary.Count * 0.55 && ordinary.White <= ordinary.Count * 0.02,
			$"the regular editor must keep the dark fill (dark={ordinary.Dark}, white={ordinary.White}, pixels={ordinary.Count})");
		editor.Opacity = 0;
		try
		{
			var backdrop = await WeTypePageBackdrop.CaptureAsync(Scroller, viewport, textArea);
			RegionCheck(backdrop != null, "capture the page behind the native annotation editor");
			var page = CountPixels(backdrop!);
			RegionCheck(page.Count > 16 && page.Dark >= page.Count * 0.95 && page.Green == 0,
				$"page brush must retain dark fill without frozen text (dark={page.Dark}, green={page.Green}, pixels={page.Count})");
		}
		finally { editor.Opacity = 1; }

		(int Count, int Dark, int Green, int White) CountPixels(WeTypePageBackdrop capture)
		{
			int dark = 0, green = 0, count = 0, white = 0;
			var area = capture.Area;
			for (int y = Math.Max(area.Y, textArea.Y + 2); y < Math.Min(area.Y + area.Height, textArea.Y + textArea.Height - 2); y++)
			for (int x = Math.Max(area.X, textArea.X + 2); x < Math.Min(area.X + area.Width, textArea.X + textArea.Width - 2); x++)
			{
				int i = 4 * ((y - area.Y) * area.Width + x - area.X);
				var pixels = capture.Pixels;
				if (pixels[i + 3] >= 250 && Math.Abs(pixels[i] - 49) < 3 &&
					Math.Abs(pixels[i + 1] - 37) < 3 && Math.Abs(pixels[i + 2] - 28) < 3) dark++;
				if (pixels[i + 1] > 130 && pixels[i + 1] > pixels[i + 2] + 70 && pixels[i + 1] > pixels[i] + 70) green++;
				if (pixels[i + 3] >= 250 && pixels[i] >= 246 && pixels[i + 1] >= 246 && pixels[i + 2] >= 246) white++;
				count++;
			}
			return (count, dark, green, white);
		}
	}

	private async Task<InkBand[]> GreenInkBandsAsync(double? lastGlyphOffset)
	{
		RootGrid.UpdateLayout();
		await Task.Delay(100);
		var bitmap = new RenderTargetBitmap();
		await bitmap.RenderAsync(ContentHost);
		var pixels = (await bitmap.GetPixelsAsync()).ToArray();
		bool IsInk(int offset) => pixels[offset + 3] > 100 && pixels[offset + 1] > 130 &&
			pixels[offset + 1] > pixels[offset] + 70 && pixels[offset + 1] > pixels[offset + 2] + 70;
		var bands = new System.Collections.Generic.List<InkBand>();
		for (int y = 0; y < bitmap.PixelHeight; y++)
		{
			int first = bitmap.PixelWidth, last = -1;
			for (int x = 0; x < bitmap.PixelWidth; x++)
			{
				int p = (y * bitmap.PixelWidth + x) * 4;
				if (IsInk(p))
				{
					first = Math.Min(first, x);
					last = x;
				}
			}
			if (last <= first) continue;
			if (bands.Count == 0 || bands[^1].Bottom < y-1)
				bands.Add(new InkBand(first,y,last,y));
			else
			{
				var b = bands[^1];
				bands[^1] = new InkBand(Math.Min(b.Left,first),b.Top,Math.Max(b.Right,last),y);
			}
		}
		if (lastGlyphOffset is double offset)
			for (int i = 0; i < bands.Count; i++)
			{
				var band = bands[i];
				int left = band.Right + 1;
				for (int x = band.Left + (int)Math.Floor(offset); x <= band.Right && left > band.Right; x++)
					for (int y = band.Top; y <= band.Bottom; y++)
						if (IsInk((y * bitmap.PixelWidth + x) * 4)) { left = x; break; }
				bands[i] = band with { LastGlyphWidth = band.Right - left + 1 };
			}
		return bands.ToArray();
	}

	private static void CheckScreenInk(AlignmentInkSample[] samples, AlignmentInkSample[] saved, string frameKind)
	{
		for (int i = 0; i < samples.Length; i++)
		{
			var display = samples[i];
			var pdf = saved[i];
			RegionCheck(display.TopGap > 0 && display.BottomGap > 0 && pdf.TopGap > 0 && pdf.BottomGap > 0,
				$"{frameKind}, alignment {i}: letter outlines leave visible space inside both borders");
			RegionCheck(Math.Abs(display.InkTop - pdf.InkTop) <= 1.5 && Math.Abs(display.InkBottom - pdf.InkBottom) <= 1.5 &&
				Math.Abs(display.InkLeft - pdf.InkLeft) <= 1.5 && Math.Abs(display.InkRight - pdf.InkRight) <= 1.5 &&
				Math.Abs(display.TopGap - pdf.TopGap) <= 1.5 && Math.Abs(display.BottomGap - pdf.BottomGap) <= 1.5,
				$"{frameKind}, alignment {i}: WinUI and saved PDF glyph coordinates and margins match within 1.5 pt");
		}
		RegionCheck(Math.Abs(samples[1].TopGap - samples[1].BottomGap) <= 1.5,
			frameKind + ": WinUI glyph pixels are centered between visible strokes");
		RegionCheck(Math.Abs(samples[0].TopGap - samples[2].BottomGap) <= 1.5,
			frameKind + ": WinUI bottom margin matches the top margin");
	}

	private FrameworkElement FindVisibleGlyphHost(AnnotSpec spec) =>
		AnnotLayer.Children.OfType<FrameworkElement>().Single(child =>
			child.Name == "TextAnnotationGlyphs" && Equals(child.Tag, "hl-band:" + spec.Id));

	private async Task<AlignmentInkSample> MeasureWinUiTextInkAsync(AnnotSpec spec)
	{
		string tag = "hl-band:" + spec.Id;
		Canvas glyphs = (Canvas)FindVisibleGlyphHost(spec);
		Polygon frame = AnnotLayer.Children.OfType<Polygon>().Single(child => child.Name == "TextBoxFrame" && Equals(child.Tag, tag));
		AnnotLayer.UpdateLayout();
		RegionCheck(glyphs.ActualHeight > 0 && glyphs.ActualWidth > 0, "WinUI has laid out the visible text");
		var image = new RenderTargetBitmap();
		var previousBackground = glyphs.Background;
		int requestedWidth = (int)Math.Round(glyphs.ActualWidth * 3);
		int requestedHeight = (int)Math.Round(glyphs.ActualHeight * 3);
		var topGuide = new Rectangle { Width = 2, Height = 1, Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Cyan) };
		var bottomGuide = new Rectangle { Width = 2, Height = 1, Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Magenta) };
		Canvas.SetTop(bottomGuide, glyphs.ActualHeight - 1);
		byte[] data;
		try
		{
			glyphs.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
			glyphs.Children.Add(topGuide);
			glyphs.Children.Add(bottomGuide);
			await image.RenderAsync(glyphs, requestedWidth, requestedHeight);
			data = (await image.GetPixelsAsync()).ToArray();
		}
		finally
		{
			glyphs.Children.Remove(topGuide);
			glyphs.Children.Remove(bottomGuide);
			glyphs.Background = previousBackground;
		}
		int first = image.PixelHeight, last = -1, firstColumn = image.PixelWidth, lastColumn = -1;
		int topGuideFirst = image.PixelHeight, bottomGuideLast = -1;
		bool whiteSeen = false;
		for (int row = 0; row < image.PixelHeight; row++)
		{
			for (int column = 0; column < image.PixelWidth; column++)
			{
				int i = (row * image.PixelWidth + column) * 4;
				if (data[i + 3] < 200)
					continue;
				if (data[i] > 245 && data[i + 1] > 245 && data[i + 2] > 245)
					whiteSeen = true;
				if (data[i] > 195 && data[i + 1] > 195 && data[i + 2] < 70)
					topGuideFirst = Math.Min(topGuideFirst, row);
				if (data[i] > 195 && data[i + 1] < 70 && data[i + 2] > 195)
					bottomGuideLast = Math.Max(bottomGuideLast, row);
				if (data[i] >= 100 || data[i + 1] >= 100 || data[i + 2] >= 100)
					continue;
				first = Math.Min(first, row);
				last = row;
				firstColumn = Math.Min(firstColumn, column);
				lastColumn = Math.Max(lastColumn, column);
			}
		}
		RegionCheck(whiteSeen && last >= first && topGuideFirst < first && bottomGuideLast > last,
			$"WinUI capture {image.PixelWidth}x{image.PixelHeight}, guides {topGuideFirst}..{bottomGuideLast}, ink {first}..{last}, white {whiteSeen}");
		const double dipToPoint = 72.0 / 96.0;
		double pixelsPerDip = (bottomGuideLast - topGuideFirst + 1) / glyphs.ActualHeight;
		double top = Canvas.GetTop(glyphs) + (first - topGuideFirst) / pixelsPerDip;
		double bottom = Canvas.GetTop(glyphs) + (last + 1 - topGuideFirst) / pixelsPerDip;
		double frameTop = frame.Points.Min(point => point.Y);
		double frameBottom = frame.Points.Max(point => point.Y);
		double frameLeft = frame.Points.Min(point => point.X);
		double frameWidth = frame.Points.Max(point => point.X) - frameLeft;
		double pixelsPerDipX = image.PixelWidth / glyphs.ActualWidth;
		double left = Canvas.GetLeft(glyphs) + firstColumn / pixelsPerDipX;
		double right = Canvas.GetLeft(glyphs) + (lastColumn + 1) / pixelsPerDipX;
		double halfStroke = frame.StrokeThickness / 2;
		return new AlignmentInkSample(frameWidth * dipToPoint, (frameBottom - frameTop) * dipToPoint,
			frameTop * dipToPoint, top * dipToPoint, bottom * dipToPoint,
			(top - frameTop - halfStroke) * dipToPoint, (frameBottom - halfStroke - bottom) * dipToPoint,
			frameLeft * dipToPoint, left * dipToPoint, right * dipToPoint);
	}

	private static AlignmentInkSample MeasureFrameAndInk(RenderedBitmap bitmap)
	{
		int[] framePixelCounts = new int[bitmap.Height];
		int frameLeft = bitmap.Width, frameRight = -1;
		int inkTop = bitmap.Height, inkBottom = -1, inkLeft = bitmap.Width, inkRight = -1;
		for (int y = 0; y < bitmap.Height; y++)
		{
			for (int x = 0; x < bitmap.Width; x++)
			{
				int i = (y * bitmap.Width + x) * 4;
				int blue = bitmap.Pixels[i], green = bitmap.Pixels[i + 1], red = bitmap.Pixels[i + 2];
				if (red >= 190 && green < 100 && blue < 100)
				{
					framePixelCounts[y]++;
					frameLeft = Math.Min(frameLeft, x);
					frameRight = Math.Max(frameRight, x);
				}
				else if (red < 100 && green < 100 && blue < 100)
				{
					inkTop = Math.Min(inkTop, y);
					inkBottom = Math.Max(inkBottom, y);
					inkLeft = Math.Min(inkLeft, x);
					inkRight = Math.Max(inkRight, x);
				}
			}
		}
		int threshold = Math.Max(10, framePixelCounts.Max() / 2);
		int[] frameRows = Enumerable.Range(0, bitmap.Height).Where(y => framePixelCounts[y] >= threshold).ToArray();
		RegionCheck(frameRows.Length >= 2 && inkBottom >= inkTop, "saved appearance contains visible red frame and black glyphs");
		int topInside = frameRows.Last(y => y < inkTop);
		int bottomInside = frameRows.First(y => y > inkBottom);
		double pixelsPerPoint = bitmap.DpiY / 72.0;
		return new AlignmentInkSample((frameRight - frameLeft + 1) / pixelsPerPoint,
			(frameRows[^1] - frameRows[0] + 1) / pixelsPerPoint,
			frameRows[0] / pixelsPerPoint, inkTop / pixelsPerPoint, inkBottom / pixelsPerPoint,
			(inkTop - topInside - 1) / pixelsPerPoint, (bottomInside - inkBottom - 1) / pixelsPerPoint,
			frameLeft / pixelsPerPoint, inkLeft / pixelsPerPoint, (inkRight + 1) / pixelsPerPoint);
	}
}
