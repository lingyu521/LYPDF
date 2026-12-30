// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private readonly record struct ContentPress(PdfContentObject Object, uint Pointer, Point Origin, PdfPoint Start,
		InputCursor? ResizeCursor, bool OnFrame, bool SecondClick, PdfContentObject? Draft, bool Moved = false)
	{
		public bool Resize => ResizeCursor != null;
	}

	private (PdfContentObject Object, Point Position, long When)? _previousContentClick;

	private void ContentObjectCaptureLost(object sender, PointerRoutedEventArgs e)
	{
		if (_contentEditDrag is not { } press || press.Pointer != e.Pointer.PointerId) return;
		_contentEditDrag = null;
		_previousContentClick = null;
		ResetContentTransform();
		RefreshContentEditGeometry();
	}

	private void ResetContentTransform()
	{
		_contentEditDelta = default;
		_contentEditScale = _contentEditScaleX = _contentEditScaleY = 1;
	}

	private Point ContentResizeHandle(Point opposite, Point corner)
	{
		// Keep the 7 DIP handle out of the centre of very small glyphs.
		if (_contentEditSelected?.Kind != PdfContentKind.Text) return corner;
		double dx = corner.X - opposite.X, dy = corner.Y - opposite.Y;
		return new Point(corner.X + (Math.Abs(dx) < 12 ? Math.CopySign(4, dx) : 0),
			corner.Y + (Math.Abs(dy) < 12 ? Math.CopySign(4, dy) : 0));
	}

	private (PdfContentObject? Object, PdfPoint Point, bool OnFrame, InputCursor? Resize) ContentHit(Point position)
	{
		var (x, y) = ToPagePt(position);
		var point = new PdfPoint(x, y);
		if (!double.IsFinite(x) || !double.IsFinite(y)) return (null, point, false, null);
		var candidates = _contentIndex?.Hit(point, 1 / Math.Max(.01, _zoom * 96 / 72), _contentEditFilter?.SelectedIndex == 1) ?? _contentEditObjects;
		double units = 1 / Math.Max(.01, _zoom * 96 / 72);
		var (picked, frame) = PdfContentInteraction.PickWithFrame(candidates, point,
			units, _contentEditSelected, ContentEditFilterMatches);
		// Invisible or unmappable runs can share a frame with normal text. A
		// restricted run cannot mask a real editable hit on that same frame.
		if (MoveOnly(picked) && !ReferenceEquals(picked, _contentEditSelected))
		{
			var editable = PdfContentInteraction.PickWithFrame(candidates, point, units, _contentEditSelected,
				item => item.CanEditText && ContentEditFilterMatches(item));
			if (editable.Object != null) (picked, frame) = editable;
		}
		if (_contentEditSelected is { } inspected && FixedOriginal(inspected) &&
			picked?.Index == inspected.Index && picked.Kind == inspected.Kind) return (inspected, point, false, null);
		if (_contentTextEditor == null && _contentEditSelected is { } selected && !ProtectedShape(selected) &&
			(picked?.Kind != PdfContentKind.Text || ReferenceEquals(picked, selected)))
		{
			var box = selected.Bounds;
			var opposite = ToDip(new PdfPoint(box.X, box.Y));
			var handle = ContentResizeHandle(opposite,
				ToDip(new PdfPoint(box.X + Math.Max(.5, box.Width), box.Y + Math.Max(.5, box.Height))));
			if (Math.Abs(position.X - handle.X) <= 3.5 && Math.Abs(position.Y - handle.Y) <= 3.5)
				return (selected, point, false, (handle.X - opposite.X) * (handle.Y - opposite.Y) >= 0
					? ContentResizeDown : ContentResizeUp);
		}
		return (picked, point, frame, null);
	}

	private InputCursor ContentObjectCursor(Point position)
	{
		if (_contentEditDrag is { } press)
			return press.ResizeCursor ?? (press.OnFrame || press.Moved || press.Object.Kind != PdfContentKind.Text
				? CurSizeAll : CurIBeam);
		if (_contentTextSelectionAnchor.HasValue || _contentTextIme?.IsActive == true) return CurIBeam;
		var hit = ContentHit(position);
		if (FixedOriginal(hit.Object)) return hit.Object!.CanEditText ? CurIBeam : CurArrow;
		if (hit.Resize != null) return hit.Resize;
		if (hit.OnFrame || MoveOnly(hit.Object)) return CurSizeAll;
		if (_contentTextEditor != null || hit.Object?.Kind == PdfContentKind.Text) return CurIBeam;
		return hit.Object != null ? CurSizeAll : CurArrow;
	}

	private bool TryContentEditPointerPressed(Point contentPoint, PointerRoutedEventArgs e, bool fromEditor = false)
	{
		if (!_contentEditOn) return false;
		if (!ContentEditTargetCurrent() || _contentEditBusy || _contentTextLoading || _contentEditDrag.HasValue)
		{
			ValidateContentEditContext();
			return true;
		}

		var (picked, point, frame, resize) = ContentHit(contentPoint);
		if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return true;
		if (FixedOriginal(picked)) { frame = false; resize = null; }
		if (fromEditor && !frame) return false;
		_lastContentPt = contentPoint;
		var previous = _previousContentClick;
		_previousContentClick = null;
		PdfContentObject? draft = null;
		if (_contentTextEditor is { } editor)
		{
			if (_contentTextIme?.IsActive == true || _contentTextSelectionAnchor.HasValue) return true;
			if (fromEditor) editor.ReleasePointerCapture(e.Pointer);
			if (ContentTextHasChanges())
			{
				if (!frame)
				{
					RunWindowCommand(() => CommitAndSelectContentAsync(picked));
					return true;
				}
				// Keep the editor and original selection alive through capture. An
				// async commit on press would swallow a quick drag or lose its release.
				draft = _contentEditSelected;
			}
			else CancelContentText();
		}

		bool second = !frame && resize == null && picked?.Kind == PdfContentKind.Text && previous is { } click &&
			ReferenceEquals(click.Object, picked) &&
			PdfContentInteraction.IsRepeatClick(click.Object.Index, picked.Index, Environment.TickCount64 - click.When,
				contentPoint.X - click.Position.X, contentPoint.Y - click.Position.Y);

		ResetContentTransform();
		if (draft == null) _contentEditSelected = picked;
		if (picked != null)
		{
			frame |= MoveOnly(picked);
			if (draft == null) Scroller.Focus(FocusState.Programmatic);
			if ((!FixedOriginal(picked) || picked.CanEditText) && ContentHost.CapturePointer(e.Pointer))
				_contentEditDrag = new ContentPress(picked, e.Pointer.PointerId, contentPoint, point, resize, frame, second, draft);
		}
		UpdatePageCursor(contentPoint);
		UpdateContentEditButtons();
		RefreshContentEditGeometry();
		return true;
	}

	private async Task CommitAndSelectContentAsync(PdfContentObject? picked, PdfPoint? move = null)
	{
		var session = _s;
		int page = _page;
		var detail = ReferenceEquals(picked, _contentEditSelected) ? _contentTextDetail : null;
		string? draft = _contentTextEditor?.Text;
		if (!await CompleteContentTextAsync() || session != _s || page != _page || !ContentEditTargetCurrent()) return;
		// Use the new document's object, never a handle/index from the previous revision.
		_contentEditSelected = picked?.Kind != PdfContentKind.Text ? null :
			detail != null && draft != null ? PdfContentInteraction.FindEditedText(_contentEditObjects, detail, draft)
			: PdfContentInteraction.FindMovedText(_contentEditObjects, picked, default);
		Scroller.Focus(FocusState.Programmatic);
		UpdateContentEditButtons();
		RefreshContentEditGeometry();
		if (move is { } delta && _contentEditSelected != null) MoveContentSelection(delta);
	}

	private bool TryContentEditPointerMoved(Point position, PointerRoutedEventArgs e)
	{
		if (!_contentEditOn) return false;
		if (_contentEditDrag is not { } press || press.Pointer != e.Pointer.PointerId ||
			!ContentEditTargetCurrent() || !ReferenceEquals(_contentEditSelected, press.Draft ?? press.Object)) return true;
		if (FixedOriginal(press.Object)) return true;
		if (!press.Moved && !PdfContentInteraction.IsDrag(position.X - press.Origin.X, position.Y - press.Origin.Y))
			return true;
		var (x, y) = ToPagePt(position);
		if (!double.IsFinite(x) || !double.IsFinite(y)) return true;
		_contentEditDrag = press with { Moved = true };
		if (!press.Moved) UpdatePageCursor(position);
		var delta = new PdfPoint(x - press.Start.X, y - press.Start.Y);
		if (press.Resize)
		{
			(_contentEditScaleX, _contentEditScaleY) = PdfContentInteraction.ResizeScale(press.Object.Bounds, delta,
				_contentEditKeepAspect?.IsChecked != false || DrawingShiftDown);
			_contentEditScale = _contentEditScaleX;
		}
		else _contentEditDelta = delta;
		RefreshContentEditGeometry();
		return true;
	}

	private bool TryContentEditPointerReleased(PointerRoutedEventArgs e)
	{
		if (!_contentEditOn) return false;
		if (_contentEditDrag is not { } active || active.Pointer != e.Pointer.PointerId) return true;
		Point position = e.GetCurrentPoint(ContentHost).Position;
		TryContentEditPointerMoved(position, e);
		var press = _contentEditDrag ?? active;
		_contentEditDrag = null;
		UpdateContentEditButtons();
		ContentHost.ReleasePointerCapture(e.Pointer);
		if (!ContentEditTargetCurrent() || !ReferenceEquals(_contentEditSelected, press.Draft ?? press.Object) || _contentEditBusy)
		{
			ResetContentTransform();
			ValidateContentEditContext();
			return true;
		}
		bool move = !press.Resize && PdfContentInteraction.IsDrag(position.X - press.Origin.X, position.Y - press.Origin.Y);
		if (press.Draft != null)
		{
			PdfPoint? delta = press.Moved && move ? _contentEditDelta : null;
			ResetContentTransform();
			RefreshContentEditGeometry();
			if (_contentTextEditor != null)
				RunWindowCommand(() => CommitAndSelectContentAsync(press.Object, delta));
			return true;
		}
		if (FixedOriginal(press.Object) && move) return true;
		if (!press.Moved)
		{
			if (press.SecondClick)
				RunWindowCommand(() => EditContentTextAsync(press.Origin));
			else if (!press.Resize && !press.OnFrame && press.Object.Kind == PdfContentKind.Text)
				_previousContentClick = (press.Object, press.Origin, Environment.TickCount64);
			RefreshContentEditProperties();
			UpdatePageCursor(position);
			return true;
		}

		double sx = _contentEditScaleX, sy = _contentEditScaleY;
		if (press.Resize && (Math.Abs(sx - 1) > .003 || Math.Abs(sy - 1) > .003))
			RunWindowCommand(() => MutateContentObjectAsync(UiText.L("缩放页面对象"),
				(doc, page, obj) => PdfContentEditing.Resize(doc, page, obj, sx, sy)));
		else if (move)
			MoveContentSelection(_contentEditDelta);
		else
		{
			ResetContentTransform();
			RefreshContentEditGeometry();
		}
		return true;
	}

	private void MoveContentSelection(PdfPoint delta)
	{
		_previousContentClick = null;
		RunWindowCommand(() => MutateContentObjectAsync(UiText.L("移动页面对象"),
			(doc, page, obj) => PdfContentEditing.Move(doc, page, obj, delta.X, delta.Y), delta));
	}

	// Called by DocumentKeyboard_PreviewKeyDown after input controls have first refusal.
	private bool TryHandleContentObjectKey(VirtualKey key)
	{
		if (!_contentEditOn || _contentEditSelected?.Kind != PdfContentKind.Text ||
			!ContentEditTargetCurrent() || DocumentKeyboardEditingFocus() ||
			BookmarkModifier(VirtualKey.Control) || BookmarkModifier(VirtualKey.Shift) ||
			BookmarkModifier(VirtualKey.Menu) || BookmarkModifier(VirtualKey.LeftWindows) ||
			BookmarkModifier(VirtualKey.RightWindows)) return false;
		if (key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or
			VirtualKey.F2 or VirtualKey.Enter)) return false;
		if (_contentEditBusy || _contentTextLoading || _contentEditDrag.HasValue) return true;
		if (key is VirtualKey.F2 or VirtualKey.Enter)
		{
			_previousContentClick = null;
			RunWindowCommand(() => EditContentTextAsync());
			return true;
		}

		if (FixedOriginal(_contentEditSelected)) return true;
		// Convert a one-point screen step through the same view transform as dragging.
		double step = _zoom * 96 / 72;
		var screen = new Point(key == VirtualKey.Left ? -step : key == VirtualKey.Right ? step : 0,
			key == VirtualKey.Up ? -step : key == VirtualKey.Down ? step : 0);
		var (x, y) = ToPagePt(default);
		var (x2, y2) = ToPagePt(screen);
		double dx = x2 - x, dy = y2 - y;
		double length = Math.Sqrt(dx * dx + dy * dy);
		if (double.IsFinite(length) && length > 1e-6)
			MoveContentSelection(new PdfPoint(dx / length, dy / length));
		return true;
	}
}
