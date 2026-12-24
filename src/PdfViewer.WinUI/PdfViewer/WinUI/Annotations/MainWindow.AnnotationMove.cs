using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record AnnotationVisualScene(
		TabSession Session, PdfDocument Document, int Page, int Version, double Zoom, List<AnnotSpec> Annotations)
	{
		public Dictionary<AnnotSpec, UIElement[]> Objects { get; } = new();
		public UIElement[] GroupSelection { get; set; } = [];
		public ContinuousAnnotationViewport? Viewport { get; set; }
	}

	private sealed record AnnotationMoveMember(AnnotSpec Spec, AnnotationGrouping.Geometry Original);

	private sealed class AnnotationMove(
		TabSession session, PdfDocument document, int page, int version, List<AnnotSpec> annotations,
		AnnotationMoveMember[] members)
	{
		public TabSession Session { get; } = session;
		public PdfDocument Document { get; } = document;
		public int Page { get; } = page;
		public int Version { get; } = version;
		public List<AnnotSpec> Annotations { get; } = annotations;
		public AnnotationMoveMember[] Members { get; } = members;
		public PdfPoint Delta { get; set; }
		public bool HasPreview { get; set; }
		public TranslateTransform Offset { get; } = new();
		public List<(UIElement Element, Transform? Transform)> Translated { get; } = new();
		public List<(UIElement Element, Visibility Visibility)> Hidden { get; } = new();
		public List<UIElement> Temporary { get; } = new();
	}

	private AnnotationVisualScene? _annotationVisualScene;
	private AnnotationMove? _annotationMove;
	private uint? _annotationMovePointer;

	private AnnotationVisualScene? BeginAnnotationVisualRebuild()
	{
		if (_annotationMove is { } move && !AnnotationMoveIsCurrent(move))
			FinishAnnotationMove(commit: false);
		ClearAnnotationVisualLayer();
		if (_doc is not { IsDisposed: false } doc)
			return null;
		return _annotationVisualScene = new(_s, doc, _page, doc.ContentVersion, _zoom, AnnotsHere);
	}

	private void ClearAnnotationVisualLayer()
	{
		if (_annotationMove is { } move)
			ClearAnnotationMovePreview(move);
		var outgoing = _annotationVisualScene;
		_annotationVisualScene = null;
		AnnotLayer.Children.Clear();
		// XAML can keep removed visuals alive for several frames. Detach only
		// retired images, using the captured elements, never a WinRT tree walk.
		if (outgoing != null)
			foreach (var elements in outgoing.Objects.Values)
				DetachAnnotationImages(elements);
	}

	private static void DetachAnnotationImages(UIElement[] elements)
	{
		foreach (var element in elements)
			if (element is Image image)
				image.Source = null;
	}

	private bool AnnotationSceneMatchesPage(AnnotationVisualScene scene) =>
		scene.Session == _s && scene.Document == _doc && !scene.Document.IsDisposed &&
		scene.Version == scene.Document.ContentVersion && scene.Page == _page &&
		ReferenceEquals(scene.Annotations, AnnotsHere) && scene.Objects.Count == scene.Annotations.Count;

	private bool AnnotationSceneIsCurrent(AnnotationVisualScene scene) =>
		AnnotationSceneMatchesPage(scene) && scene.Zoom == _zoom &&
		scene.Viewport?.Deferred.Count is not > 0;

	// Keep managed references from creation through tagging and scene registration.
	// Reading newly added children back via WinRT GetAt can fail under sustained tab churn.
	private List<UIElement>? _appendedAnnotationElements;

	private void AppendAnnotationElement(UIElement element) => AppendAnnotationElement(AnnotLayer, element);

	private void AppendAnnotationElement(Canvas layer, UIElement element)
	{
		layer.Children.Add(element);
		if (ReferenceEquals(layer, AnnotLayer))
			_appendedAnnotationElements?.Add(element);
	}

	private UIElement[] CaptureAnnotationElements(Action<List<UIElement>> draw)
	{
		var previous = _appendedAnnotationElements;
		var elements = new List<UIElement>(4);
		_appendedAnnotationElements = elements;
		try
		{
			draw(elements);
			return elements.ToArray();
		}
		finally
		{
			_appendedAnnotationElements = previous;
		}
	}

	private UIElement[] MoveAppendedAnnotationElements(int start, int destination, UIElement[] added)
	{
		if (start != destination)
		{
			var children = AnnotLayer.Children;
			for (int index = added.Length - 1; index >= 0; index--)
				children.RemoveAt(start + index);
			for (int index = 0; index < added.Length; index++)
				children.Insert(destination + index, added[index]);
		}
		return added;
	}

	private bool TryRefreshAnnotationVisuals(IEnumerable<AnnotSpec> changed)
	{
		if (_annotationVisualScene is not { } scene || !AnnotationSceneIsCurrent(scene) ||
			_annotDragging || _inlineTextSpec != null || _polyPts.Count != 0)
			return false;

		var children = AnnotLayer.Children;
		var targets = changed.Distinct().ToArray();
		foreach (var target in targets)
		{
			if (!scene.Objects.TryGetValue(target, out var old))
				return false;
			if (old.Length > 0)
			{
				int first = children.IndexOf(old[0]);
				if (first < 0 || first + old.Length > children.Count)
					return false;
				for (int index = 1; index < old.Length; index++)
					if (children.IndexOf(old[index]) != first + index)
						return false;
			}
		}

		foreach (var target in targets)
		{
			var old = scene.Objects[target];
			int destination = old.Length > 0 ? children.IndexOf(old[0]) : AnnotationInsertionIndex(scene, target);
			foreach (var element in old)
				RemoveMultiplyFragment(target, element);
			for (int index = old.Length - 1; index >= 0; index--)
				children.RemoveAt(destination + index);
			DetachAnnotationImages(old);
			int start = children.Count;
			scene.Objects[target] = MoveAppendedAnnotationElements(start, destination, DrawSpec(target));
		}

		foreach (var element in scene.GroupSelection)
			children.Remove(element);
		int firstGroup = children.Count;
		int beforeSnap = _drawingSnapVisual is { } marker ? children.IndexOf(marker) : -1;
		var selection = CaptureAnnotationElements(_ => DrawAnnotationGroupSelection());
		scene.GroupSelection = MoveAppendedAnnotationElements(firstGroup, beforeSnap >= 0 ? beforeSnap : firstGroup, selection);
		return true;
	}

	private int AnnotationInsertionIndex(AnnotationVisualScene scene, AnnotSpec target)
	{
		var children = AnnotLayer.Children;
		for (int i = scene.Annotations.IndexOf(target) + 1; i < scene.Annotations.Count; i++)
			if (scene.Objects.TryGetValue(scene.Annotations[i], out var next) && next is [var first, ..] &&
				children.IndexOf(first) is >= 0 and var index)
				return index;
		if (scene.GroupSelection is [var group, ..] && children.IndexOf(group) is >= 0 and var groupIndex)
			return groupIndex;
		if (_drawingSnapVisual is { } snap && children.IndexOf(snap) is >= 0 and var snapIndex)
			return snapIndex;
		return children.Count;
	}

	private bool BeginAnnotationMove()
	{
		if (_doc is not { IsDisposed: false } doc || !double.IsFinite(_geomDownPage.X) || !double.IsFinite(_geomDownPage.Y))
			return false;
		var selected = GetSelectedAnnotationSet();
		if (selected.Count == 0 || selected.Any(a => a.Locked))
			return false;
		_annotationMove = new(_s, doc, _page, doc.ContentVersion, AnnotsHere,
			selected.Select(a => new AnnotationMoveMember(a, AnnotationGrouping.Geometry.Capture(a))).ToArray());
		return true;
	}

	private bool AnnotationMoveIsCurrent(AnnotationMove move) =>
		move.Session == _s && move.Document == _doc && !move.Document.IsDisposed &&
		move.Version == move.Document.ContentVersion && move.Page == _page &&
		ReferenceEquals(move.Annotations, AnnotsHere);

	private void UpdateAnnotationMove(Point contentPoint, bool preview)
	{
		if (_annotationMove is not { } move || !AnnotationMoveIsCurrent(move))
		{
			CancelGeomDrag();
			return;
		}
		if (!_geomMoved && Dist(contentPoint, _geomDownPt) < 2)
			return;
		var page = ToPagePt(contentPoint);
		if (!double.IsFinite(page.X) || !double.IsFinite(page.Y))
			return;
		_geomMoved = true;
		move.Delta = new(page.X - _geomDownPage.X, page.Y - _geomDownPage.Y);
		if (!preview)
			return;
		if (!move.HasPreview)
		{
			if (_annotationVisualScene is { } scene && AnnotationSceneIsCurrent(scene))
				BindAnnotationMovePreview(move, scene);
			else
				RebuildAnnotLayer(refreshPanels: false);
		}
		SetAnnotationMoveOffset(move);
	}

	private void RestoreAnnotationMovePreview(AnnotationVisualScene? scene)
	{
		if (scene != null && _geomDrag == GeomDrag.Move && _geomMoved &&
			_annotationMove is { } move && AnnotationMoveIsCurrent(move))
			BindAnnotationMovePreview(move, scene);
	}

	private void BindAnnotationMovePreview(AnnotationMove move, AnnotationVisualScene scene)
	{
		var children = AnnotLayer.Children;
		var originalSelection = _selSpec;
		var multiplyKey = _multiplyPresentedKey;
		var multiplyBounds = _multiplyPresentedBounds;
		int multiplyFragments = _multiplyFragmentCount;
		long multiplyPixels = _multiplyPixelCount;
		int firstGhost = children.Count;
		var ghosts = new List<UIElement>();
		try
		{
			_selSpec = null;
			foreach (var member in move.Members)
				ghosts.AddRange(DrawSpec(member.Spec));
		}
		finally
		{
			_selSpec = originalSelection;
			_multiplyPresentedKey = multiplyKey;
			_multiplyPresentedBounds = multiplyBounds;
			_multiplyFragmentCount = multiplyFragments;
			_multiplyPixelCount = multiplyPixels;
		}
		foreach (var ghost in MoveAppendedAnnotationElements(firstGhost, 0, ghosts.ToArray()))
		{
			if (ghost is FrameworkElement ghostElement)
			{
				ghostElement.Tag = "hl-band:ghost";
				ghostElement.Opacity = 0.3;
			}
			move.Temporary.Add(ghost);
		}

		foreach (var member in move.Members)
		{
			var spec = member.Spec;
			if (!scene.Objects.TryGetValue(spec, out var elements))
				continue;
			foreach (var element in elements)
			{
				// A Multiply bitmap already contains pixels from the paper at the old location.
				if (IsAnnotationMultiplyFragment(spec, element))
				{
					move.Hidden.Add((element, element.Visibility));
					element.Visibility = Visibility.Collapsed;
				}
				else
					TranslateAnnotationElement(move, element);
			}
			if (spec.IsFillHighlight && spec.HasFillContent)
				AddAnnotationMoveTint(move, spec, elements);
			else if (elements.Length == 0 && spec.Pts.Count > 0 && spec.Type != "polygon")
			{
				// Viewport-cropped images can start outside the visible area of a selected group.
				var (x0, y0, x1, y1) = AnnotBoundsPt(spec);
				var outline = CreateAnnotationSelectionFrame(x0, y0, x1, y1);
				Canvas.SetLeft(outline, ViewportZoomMath.PtToDip(x0));
				Canvas.SetTop(outline, ViewportZoomMath.PtToDip(y0));
				children.Add(outline);
				move.Temporary.Add(outline);
				TranslateAnnotationElement(move, outline);
			}
		}
		if (!AnnotationGroupEditActive)
			foreach (var element in scene.GroupSelection)
				TranslateAnnotationElement(move, element);
		move.HasPreview = true;
		SetAnnotationMoveOffset(move);
	}

	private static bool IsAnnotationMultiplyFragment(AnnotSpec spec, UIElement element) =>
		spec.IsFillHighlight && (spec.Type is "rect" or "ellipse" or "polygon") &&
		element is Image { RenderTransform: MatrixTransform };

	private void RemoveMultiplyFragment(AnnotSpec spec, UIElement element)
	{
		// The model may already have highlighter mode switched off. Inspect the old visual.
		if (spec.Type is ("rect" or "ellipse" or "polygon") && element is Image
			{ RenderTransform: MatrixTransform, Source: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap bitmap })
		{
			_multiplyFragmentCount = Math.Max(0, _multiplyFragmentCount - 1);
			_multiplyPixelCount = Math.Max(0, _multiplyPixelCount - (long)bitmap.PixelWidth * bitmap.PixelHeight);
		}
	}

	private void AddAnnotationMoveTint(AnnotationMove move, AnnotSpec spec, UIElement[] elements)
	{
		Shape shape;
		if (spec.Type == "polygon")
		{
			var polygon = new Polygon();
			foreach (var point in spec.Pts)
				polygon.Points.Add(new(ViewportZoomMath.PtToDip(point.X), ViewportZoomMath.PtToDip(point.Y)));
			shape = polygon;
		}
		else if (spec.Type is "rect" or "ellipse" && spec.Pts.Count >= 2)
		{
			shape = spec.Type == "rect" ? new Rectangle() : new Ellipse();
			var (x0, y0, x1, y1) = AnnotBoundsPt(spec);
			shape.Width = ViewportZoomMath.PtToDip(x1 - x0);
			shape.Height = ViewportZoomMath.PtToDip(y1 - y0);
			Canvas.SetLeft(shape, ViewportZoomMath.PtToDip(x0));
			Canvas.SetTop(shape, ViewportZoomMath.PtToDip(y0));
		}
		else
			return;

		uint fill = PdfContentOps.A(spec.FillColor) > 0 ? spec.FillColor : spec.HatchColor;
		shape.Fill = new SolidColorBrush(ToColor(fill));
		shape.Opacity = Math.Clamp(spec.FillOpacity, 0, 1);
		shape.IsHitTestVisible = false;
		var children = AnnotLayer.Children;
		int at = elements.Length > 0 ? children.IndexOf(elements[0]) : -1;
		children.Insert(at >= 0 ? at : children.Count, shape);
		move.Temporary.Add(shape);
		TranslateAnnotationElement(move, shape);
	}

	private static void TranslateAnnotationElement(AnnotationMove move, UIElement element)
	{
		var original = element.RenderTransform;
		move.Translated.Add((element, original));
		element.RenderTransform = original == null
			? move.Offset
			: new TransformGroup { Children = { original, move.Offset } };
	}

	private static void SetAnnotationMoveOffset(AnnotationMove move)
	{
		move.Offset.X = ViewportZoomMath.PtToDip(move.Delta.X);
		move.Offset.Y = ViewportZoomMath.PtToDip(move.Delta.Y);
	}

	private void ClearAnnotationMovePreview(AnnotationMove move)
	{
		foreach (var (element, original) in move.Translated)
			element.RenderTransform = original;
		foreach (var (element, visibility) in move.Hidden)
			element.Visibility = visibility;
		foreach (var element in move.Temporary)
			if (AnnotLayer.Children.Remove(element) && element is Image image)
				image.Source = null;
		move.Translated.Clear();
		move.Hidden.Clear();
		move.Temporary.Clear();
		move.HasPreview = false;
	}

	private void FinishAnnotationMove(bool commit)
	{
		var move = _annotationMove;
		_annotationMove = null;
		_annotationMovePointer = null;
		_geomDrag = GeomDrag.None;
		_geomMoved = false;
		_geomHandle = _geomVertex = -1;
		if (move == null)
			return;

		ClearAnnotationMovePreview(move);
		PdfPoint delta = move.Delta;
		if (!commit || !AnnotationMoveIsCurrent(move) || (delta.X == 0 && delta.Y == 0) ||
			move.Members.Any(member => member.Spec.Locked || !move.Annotations.Contains(member.Spec)))
			return;

		var before = move.Members.ToDictionary(member => member.Spec.Id, member => member.Original, StringComparer.Ordinal);
		var session = move.Session;
		int page = move.Page;
		string command = UiText.L("移动所选批注");
		session.Undo.Push(new LambdaCommand(command,
			_ => ApplyAnnotationMove(session, page, before, delta),
			_ => ApplyAnnotationMove(session, page, before, default)));
		ApplyAnnotationMove(session, page, before, delta);
		TxtStatus.Text = UiText.LF($"{command}（可撤销）");
	}

	private void ApplyAnnotationMove(TabSession session, int page,
		IReadOnlyDictionary<string, AnnotationGrouping.Geometry> previous, PdfPoint delta)
	{
		if (!session.AnnotsByPage.TryGetValue(page, out var annotations))
			return;

		var changed = new List<AnnotSpec>(previous.Count);
		foreach (var annot in annotations)
			if (previous.TryGetValue(annot.Id, out var geometry))
			{
				geometry.Apply(annot, delta.X, delta.Y);
				changed.Add(annot);
			}
		if (changed.Count == 0 || session != _s)
			return;

		if (page == _page)
		{
			InvalidateAnnotationControlSnap();
			if (!TryRefreshAnnotationVisuals(changed))
				RebuildAnnotLayer(refreshPanels: false);
			if (_propInited && _selSpec is { } selected && changed.Contains(selected))
				UpdateGeometry(selected);
			if (changed.Any(annot => annot.Measurement != null))
			{
				RefreshAnnoPanelList();
			}
		}
		RefreshMovedAnnotationThumbnail(session, page);
	}

	private void RefreshMovedAnnotationThumbnail(TabSession session, int page)
	{
		if (session.Doc == _thumbSourceDoc && _thumbs is { } thumbs && (uint)page < (uint)thumbs.Count)
		{
			// Reject any earlier render of this page and let the normal thumbnail queue redraw it.
			_thumbGen++;
			var thumb = thumbs[page];
			thumb.RenderVersion = -1;
			thumb.Preview = null;
			_thumbnailRenderAnnotationState.Remove(thumb);
			QueueVisibleThumbRender();
		}
	}
}
