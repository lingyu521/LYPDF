using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record ExternalLineMove(TabSession Session, PdfDocument Document, int Version,
		ExternalPdfAnnotation Markup, Point PointerStart, PdfPoint Start, int? EndpointIndex)
	{
		public PdfPoint Delta { get; set; }

		public PdfPoint PreviewVertex(int index)
		{
			var original = ExternalLineVertex(Markup, index);
			return EndpointIndex is null || EndpointIndex == index ? original.Offset(Delta.X, Delta.Y) : original;
		}
	}

	private ExternalLineMove? _externalLineMove;
	private readonly List<Ellipse> _externalLineHandles = new();
	private Polyline? _externalLineGuide;
#if DEBUG
	private Ellipse? _externalLineStartHandle => _externalLineHandles.Count == 2 ? _externalLineHandles[0] : null;
	private Ellipse? _externalLineEndHandle => _externalLineHandles.Count == 2 ? _externalLineHandles[1] : null;
	private bool ExternalLineEndpointEditActive => _externalLineMove?.EndpointIndex is not null;
#endif

	private static int ExternalLineVertexCount(ExternalPdfAnnotation line) =>
		line.PolylineVertices?.Count ?? (line.LineEndpoints.HasValue ? 2 : 0);

	private static PdfPoint ExternalLineVertex(ExternalPdfAnnotation line, int index) =>
		line.PolylineVertices is { } vertices ? vertices[index]
			: index == 0 ? line.LineEndpoints!.Value.Start : line.LineEndpoints!.Value.End;

	private static bool CanEditExternalLineVertices(ExternalPdfAnnotation line) =>
		!line.IsLocked && (line.CanEditLineEndpoints || line.CanEditPolylineVertices) &&
		ExternalLineVertexCount(line) >= 2;

	private static bool ValidExternalLineVertexTarget(ExternalPdfAnnotation line, int index, PdfPoint point) =>
		(index == 0 || !point.Equals(ExternalLineVertex(line, index - 1))) &&
		(index + 1 == ExternalLineVertexCount(line) || !point.Equals(ExternalLineVertex(line, index + 1)));

	private bool TryBeginExternalLineMove(Point point, ExternalPdfAnnotation? previousSelection)
	{
		if (!AnnotationOrderAvailable || _doc is not { CanChangeExternalAnnotationLocks: true } document ||
			_annotTool != null || _contentEditOn || _formatPainterActive || _bookmarkPick != null ||
			_imageLeaderSource != null || AnnotationMultiSelectionDown() || !InContentBox(point))
			return false;

		var (x, y) = ToPagePt(point);
		if (!double.IsFinite(x) || !double.IsFinite(y))
			return false;
		var start = new PdfPoint(x, y);
		var selection = previousSelection ?? ExternalPointerMarkup;
		int? endpoint = _selSpec is null ? ExternalLineEndpointAt(selection, point) : null;
		// The press handler clears the live selection before routing the pointer.
		// Preserve the chosen image even over a crossing annotation or another image.
		bool selectedImage = selection is { IsImageMarkup: true } && HitExternalLine(selection, start);
		var line = endpoint.HasValue || selectedImage ? selection : CursorModeNow == CursorMode.Hand
			? (selection != null && HitExternalLine(selection, start) ? selection : null)
			: document.LoadedExternalAnnotations?.LastOrDefault(mark => HitExternalLine(mark, start));
		if (line == null || (!endpoint.HasValue && !selectedImage &&
			(AnnotationEditControlAt(point) || HitTestAnnot(point) != null)))
			return false;

		SelectAnnot(null);
		ClearEmbeddedImageSelection();
		SetExternalPointerMarkup(document, line);
		_externalLineMove = new(_s, document, document.ContentVersion, line, point, start, endpoint);
		_geomDrag = GeomDrag.ExternalLine;
		return true;
	}

	private int? ExternalLineEndpointAt(ExternalPdfAnnotation? line, Point point)
	{
		if (line == null || line.Page != _page || !CanEditExternalLineVertices(line))
			return null;

		int? nearest = null;
		double tolerance = 10;
		for (int index = 0; index < ExternalLineVertexCount(line); index++)
		{
			double distance = Dist(ToDip(ExternalLineVertex(line, index)), point);
			if (distance < tolerance)
			{
				nearest = index;
				tolerance = distance;
			}
		}
		return nearest;
	}

	private bool HitExternalLine(ExternalPdfAnnotation line, PdfPoint point) =>
		line.Page == _page && !line.IsLocked && line.CanTranslateAsWhole && HitExternalLineGeometry(line, point);

	private bool HitExternalLineGeometry(ExternalPdfAnnotation line, PdfPoint point)
	{
		if (line.IsImageMarkup)
			return point.X >= line.Area.X && point.X <= line.Area.X + line.Area.Width &&
				point.Y >= line.Area.Y && point.Y <= line.Area.Y + line.Area.Height;
		double tolerance = Math.Max(2, 8 / Math.Max(.01, DrawingPixelsPerPoint)) + Math.Max(0, line.LineWidth ?? 0) / 2;
		if (line.PolylineVertices != null)
		{
			// A repeated symbol can sit off the centerline even at high zoom.
			tolerance += line.StyledLineName switch
			{
				"Insulation" => 7.2,
				"Tracks" or "Zig Zag" => 4,
				"Double" or "Road" or "Gas" or "Hot Water" => 3,
				"Fenceline Circle" or "Fenceline Square" => 2,
				_ => 0
			};
		}
		for (int index = 1; index < ExternalLineVertexCount(line); index++)
		{
			var from = ExternalLineVertex(line, index - 1);
			var to = ExternalLineVertex(line, index);
			if (DistToSeg(point.X, point.Y, from, to) <= tolerance)
				return true;
		}
		return false;
	}

	private bool ExternalLineMoveIsCurrent(ExternalLineMove move) =>
		move.Session == _s && move.Document == _doc && !move.Document.IsDisposed &&
		move.Version == move.Document.ContentVersion && move.Markup.Page == _page &&
		ExternalPointerMarkup == move.Markup;

	private void UpdateExternalLineMove(Point point, bool preview)
	{
		if (_externalLineMove is not { } move || !ExternalLineMoveIsCurrent(move))
		{
			ClearExternalLineMove();
			return;
		}
		var previousSnap = _snapIndicator;
		string previousKind = _snapKind;
		move.Delta = default;
		if (Dist(point, move.PointerStart) >= 3)
		{
			var (x, y) = ToPagePt(point);
			if (double.IsFinite(x) && double.IsFinite(y))
			{
				move.Delta = new(x - move.Start.X, y - move.Start.Y);
				if (move.EndpointIndex is int endpoint)
				{
					var anchor = ExternalLineVertex(move.Markup, endpoint);
					var target = ResolveDrawingSnap(anchor.Offset(move.Delta.X, move.Delta.Y), allowGrid: true,
						allowed: candidate => ValidExternalLineVertexTarget(move.Markup, endpoint, candidate));
					move.Delta = new(target.X - anchor.X, target.Y - anchor.Y);
				}
			}
		}
		if (move.EndpointIndex.HasValue && move.Delta.Equals(default(PdfPoint)))
		{
			_snapIndicator = null;
			_snapKind = "";
		}
		if (preview)
		{
			PositionExternalPointerAdornments(move.Markup);
			if (!previousSnap.Equals(_snapIndicator) || previousKind != _snapKind)
			{
				DrawDrawingSnapMarker();
				SyncViewToolbar();
			}
		}
	}

	private async Task<bool> FinishExternalLineMoveAsync(Point? releasePoint, bool showProperties = false)
	{
		if (releasePoint is { } point)
			UpdateExternalLineMove(point, preview: false);
		var move = _externalLineMove;
		bool current = move != null && ExternalLineMoveIsCurrent(move);
		ClearExternalLineMove();
		if (current && showProperties)
			ShowExternalStyledLineProperties();
		if (!current || !AnnotationOrderAvailable || move!.Delta.Equals(default(PdfPoint)))
			return false;

		bool editVertex = move.EndpointIndex.HasValue;
		if (move.EndpointIndex is int editedIndex &&
			!ValidExternalLineVertexTarget(move.Markup, editedIndex, move.PreviewVertex(editedIndex)))
			return false;
		bool applied = await ApplyExternalAnnotationChangeAsync(move.Document, [move.Markup], fromList: false,
			UiText.L(editVertex ? "移动节点" : "移动"), copy =>
			{
				if (move.EndpointIndex is not int index)
					copy.TranslateExternalAnnotation(move.Markup, move.Delta);
				else if (move.Markup.PolylineVertices != null)
					copy.SetExternalAnnotationPolylineVertex(move.Markup, index, move.PreviewVertex(index));
				else
					copy.SetExternalAnnotationLineEndpoints(move.Markup, move.PreviewVertex(0), move.PreviewVertex(1));
			},
			restorePointerSelection: true);
		if (applied && _s == move.Session)
			TxtStatus.Text = UiText.L(editVertex ? "已修改节点（可撤销）" : "已移动所选批注（可撤销）");
		return applied;
	}

	private void ClearExternalLineMove()
	{
		_externalLineMove = null;
		_geomDrag = GeomDrag.None;
		ClearGeometryControlSnap();
		DrawExternalPointerSelection();
	}

	private void AddExternalLineControls(ExternalPdfAnnotation markup)
	{
		if (!CanEditExternalLineVertices(markup))
			return;

		double scale = 1 / Math.Max(1e-6, _zoom);
		var stroke = new SolidColorBrush(Colors.DodgerBlue);
		var fill = new SolidColorBrush(Colors.White);
		_externalLineGuide = new Polyline
		{
			Points = new PointCollection(),
			Stretch = Stretch.None,
			Stroke = stroke,
			StrokeThickness = scale,
			StrokeDashArray = new DoubleCollection { 4, 3 },
			IsHitTestVisible = false,
			Visibility = Visibility.Collapsed,
			Tag = "hl-band:seladorn"
		};
		AnnotLayer.Children.Add(_externalLineGuide);
		for (int index = 0; index < ExternalLineVertexCount(markup); index++)
		{
			var handle = new Ellipse
			{
				Width = 7 * scale,
				Height = 7 * scale,
				Stroke = stroke,
				StrokeThickness = 1.5 * scale,
				Fill = fill,
				IsHitTestVisible = false,
				Tag = "hl-band:seladorn"
			};
			_externalLineHandles.Add(handle);
			AnnotLayer.Children.Add(handle);
		}
	}

	private void RemoveExternalLineControls()
	{
		if (_externalLineGuide is { } guide)
			AnnotLayer.Children.Remove(guide);
		_externalLineGuide = null;
		foreach (var handle in _externalLineHandles)
			AnnotLayer.Children.Remove(handle);
		_externalLineHandles.Clear();
	}

	private readonly SolidColorBrush ImageDragFill = new(Windows.UI.Color.FromArgb(42, 30, 144, 255));

	private void PositionExternalPointerAdornments(ExternalPdfAnnotation markup)
	{
		var move = _externalLineMove is { } active && ExternalLineMoveIsCurrent(active) ? active : null;
		bool endpointPreview = move is { EndpointIndex: not null } edit && !edit.Delta.Equals(default(PdfPoint));
		var delta = move is { EndpointIndex: null } translation ? translation.Delta : default;
		if (_externalPointerFrame is { } frame)
		{
			Canvas.SetLeft(frame, ViewportZoomMath.PtToDip(markup.Area.X + delta.X));
			Canvas.SetTop(frame, ViewportZoomMath.PtToDip(markup.Area.Y + delta.Y));
			frame.Visibility = endpointPreview ? Visibility.Collapsed : Visibility.Visible;
			if (markup.IsImageMarkup)
				frame.Fill = delta.Equals(default(PdfPoint)) ? null : ImageDragFill;
		}

		if (_externalLineGuide is not { } guide || _externalLineHandles.Count != ExternalLineVertexCount(markup))
			return;
		guide.Visibility = endpointPreview ? Visibility.Visible : Visibility.Collapsed;
		guide.Points.Clear();
		for (int index = 0; index < _externalLineHandles.Count; index++)
		{
			var handle = _externalLineHandles[index];
			var vertex = move?.PreviewVertex(index) ?? ExternalLineVertex(markup, index);
			double x = ViewportZoomMath.PtToDip(vertex.X);
			double y = ViewportZoomMath.PtToDip(vertex.Y);
			Canvas.SetLeft(handle, x - handle.Width / 2);
			Canvas.SetTop(handle, y - handle.Height / 2);
			if (endpointPreview)
				guide.Points.Add(new Point(x, y));
		}
	}
}
