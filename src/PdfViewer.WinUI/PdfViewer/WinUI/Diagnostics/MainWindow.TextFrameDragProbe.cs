using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyTextFrameDragAsync(AnnotSpec text)
	{
		SetAnnotTool(null);
		SetCursorMode(CursorMode.Select);
		SelectAnnot(text);
		await RegionWaitAsync(() => double.IsFinite(ToDip(text.Pts[0]).X), "ready for text frame handle input");
		var before = TextFrameSize.Capture(text);
		string content = text.Text!;
		double fontSize = text.FontSize;
		var glyphs = text.TextOutline!.SelectMany(p => p).ToArray();
		double naturalWidth = TextAnnotationGeometry.ContentWidth(text);
		double naturalHeight = TextAnnotationGeometry.ContentHeight(text);

		var handles = GetHandlePoints(text);
		RegionCheck(ReferenceEquals(TextFrameCursor(ToDip(handles[3])), TextFrameHorizontalCursor) &&
			ReferenceEquals(TextFrameCursor(ToDip(handles[1])), TextFrameVerticalCursor) &&
			ReferenceEquals(TextFrameCursor(ToDip(handles[0])), ContentResizeDown) &&
			ReferenceEquals(TextFrameCursor(ToDip(handles[2])), ContentResizeUp), "screen cursors for the four handle directions");
		RegionCheck(!OpenAnnotationPropertiesAt(ToDip(handles[4])) && _inlineTextEditor == null,
			"a second press at a frame handle is available for resizing");
		SetCursorMode(CursorMode.Hand);
		RegionCheck(TextFrameCursor(ToDip(handles[3])) == null, "hand mode keeps its own cursor");
		SetCursorMode(CursorMode.Select);
		SelectAnnot(text);
		Drag(text, 4, 45, 30);
		UpdatePageCursor(new Windows.Foundation.Point(-30, -30));
		RegionCheck(ReferenceEquals(_pendingCursor, ContentResizeDown) && ReferenceEquals(_pendingBaseCursor, ContentResizeDown),
			"active drag retains its directional cursor outside the page");
		EndGeomDrag();
		var expanded = TextFrameSize.Capture(text);
		RegionCheck(Math.Abs(expanded.MinWidth - naturalWidth - 45) < 0.1 &&
			Math.Abs(expanded.MinHeight - naturalHeight - 30) < 0.1 && text.FontSize == fontSize &&
			text.Text == content && glyphs.SequenceEqual(text.TextOutline!.SelectMany(p => p)),
			"bottom-right drag changes both frame dimensions and preserves the original glyphs");
		RegionCheck(await SaveCurrentPdfAsync(), "save manually resized text frame");
		using (await PdfiumGate.EnterAsync())
		{
			using var pdf = new PdfDocument(_s.FilePath!);
			var reread = AnnotPdfReader.Read(pdf)[_page].Single(a => a.Id == text.Id);
			RegionCheck(Math.Abs(reread.TextBoxMinWidth - expanded.MinWidth) < 0.01 &&
				Math.Abs(reread.TextBoxMinHeight - expanded.MinHeight) < 0.01 &&
				reread.Text == content && reread.FontSize == fontSize, "saved frame size and text round-trip");
		}
		await _undo.UndoAsync();
		RegionCheck(TextFrameSize.Capture(text) == before, "undo restores the previous size and both explicit minimums");
		await _undo.RedoAsync();
		RegionCheck(TextFrameSize.Capture(text) == expanded, "redo restores the resized frame");

		Drag(text, 7, 1000, 0);
		RegionCheck(Math.Abs(TextAnnotationGeometry.FrameWidth(text) - naturalWidth) < 0.1 &&
			text.TextBoxMinWidth == 0 && Math.Abs(text.TextBoxMinHeight - expanded.MinHeight) < 0.01,
			"left-edge drag clamps at natural width without changing the manual height");
		CancelGeomDrag();
		RegionCheck(TextFrameSize.Capture(text) == expanded, "cancel restores manual dimensions and both corners");

		var rotated = new AnnotSpec
		{
			Type = "text", Text = "Rotation", FontFamily = "Arial", FontSize = 18, TextFrame = true,
			Rotation = 90, Pts = [new PdfPoint(220, 90), new PdfPoint(230, 100)]
		};
		RegionCheck(RegenerateText(rotated), "build rotated text for handle test");
		AnnotsHere.Add(rotated);
		SelectAnnot(rotated);
		var rotatedHandles = GetHandlePoints(rotated);
		RegionCheck(ReferenceEquals(TextFrameCursor(ToDip(rotatedHandles[3])), TextFrameVerticalCursor) &&
			ReferenceEquals(TextFrameCursor(ToDip(rotatedHandles[0])), ContentResizeUp),
			"cursor direction follows the rotated frame on screen");
		var fixedCorner = rotated.Pts[1];
		double width = TextAnnotationGeometry.FrameWidth(rotated), height = TextAnnotationGeometry.FrameHeight(rotated);
		Drag(rotated, 0, -20, -12);
		RegionCheck(TextFrameSideLength(rotated.Pts[1], fixedCorner) < 0.1 &&
			Math.Abs(TextAnnotationGeometry.FrameWidth(rotated) - width - 20) < 0.1 &&
			Math.Abs(TextAnnotationGeometry.FrameHeight(rotated) - height - 12) < 0.1,
			"rotated top-left drag uses local axes and preserves the opposite corner");
		var frame = TextAnnotationGeometry.Frame(rotated);
		RegionCheck(HitTestOne(rotated, (frame[0].X + frame[2].X) / 2, (frame[0].Y + frame[2].Y) / 2),
			"resized rotated frame remains selectable");
		CancelGeomDrag();
		var body = ToDip(new PdfPoint((rotated.Pts[0].X + rotated.Pts[1].X) / 2, (rotated.Pts[0].Y + rotated.Pts[1].Y) / 2));
		RegionCheck(OpenAnnotationPropertiesAt(body) && _inlineTextEditor != null &&
			TextFrameCursor(ToDip(rotated.Pts[0])) == null, "double-clicking the text body enters inline editing with no resize cursor");
		SetInlineText("");
		FinishInlineText();
		rotated.Locked = true;
		RegionCheck(HitTestHandle(ToDip(rotated.Pts[0])) == -1 && TextFrameCursor(ToDip(rotated.Pts[0])) == null,
			"locked frame has no resize handles or cursor");
		AnnotsHere.Remove(rotated);
		SelectAnnot(text);
		await _undo.UndoAsync();
		RegionCheck(TextFrameSize.Capture(text) == before, "restore fixture after exercising handles");
		RegionCheck(await SaveCurrentPdfAsync(), "save the restored test fixture");
		File.WriteAllText(Path.Combine(Path.GetDirectoryName(_s.FilePath!)!, "text-frame-drag.json"),
			JsonSerializer.Serialize(new { Passed = true, NaturalWidth = naturalWidth, NaturalHeight = naturalHeight,
				ManualWidth = expanded.MinWidth, ManualHeight = expanded.MinHeight, PreservedGlyphPoints = glyphs.Length,
				RotatedAngle = rotated.Rotation, UndoRedo = true, Cancel = true, Locked = true,
				DirectionalCursors = true, DragCursorRetained = true, DoublePressOnHandle = true }));

		void Drag(AnnotSpec target, int handle, double localX, double localY)
		{
			SelectAnnot(target);
			var start = GetHandlePoints(target)[handle];
			var end = AnnotationPlacement.Rotate(start.Offset(localX, localY), start, target.Rotation);
			RegionCheck(HitTestHandle(ToDip(start)) == handle && TryBeginGeomDrag(ToDip(start)) &&
				_geomDrag == GeomDrag.Resize && _geomHandle == handle, $"pointer picks text frame handle {handle}");
			RegionCheck(UpdateGeomDrag(ToDip(end)), "update active text frame drag through the pointer handler");
		}
	}
}
