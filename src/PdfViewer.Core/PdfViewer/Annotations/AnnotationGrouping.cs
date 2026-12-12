using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class AnnotationGrouping
{
	public sealed record Geometry(List<PdfPoint> Points, List<PdfRect>? Quads, PdfRect StampBox,
		List<List<PdfPoint>>? StampOutline, AnnotationArc? Arc = null, List<AnnotationCurveSegment>? Curves = null,
		CloudOutlineTemplate? CloudOutline = null)
	{
		public static Geometry Capture(AnnotSpec a)
		{
			return new Geometry(a.Pts.ToList(), a.QuadRects?.ToList(), a.StampBox,
				a.StampOutline?.Select((List<PdfPoint> p) => p.ToList()).ToList(), a.Arc, a.CurveSegments?.ToList(),
				a.ImportedCloudOutline);
		}

		public void Apply(AnnotSpec a, double dx = 0.0, double dy = 0.0)
		{
			a.Pts = Points.Select((PdfPoint p) => new PdfPoint(p.X + dx, p.Y + dy)).ToList();
			a.Arc = Arc;
			a.CurveSegments = Curves?.ToList();
			a.ImportedCloudOutline = CloudOutline;
			if (dx != 0 || dy != 0)
				AnnotationCurveGeometry.Transform(a, point => point.Offset(dx, dy));
			a.QuadRects = Quads?.Select((PdfRect r) => new PdfRect(r.X + dx, r.Y + dy, r.Width, r.Height)).ToList();
			a.StampBox = ((a.Type == "stamp") ? new PdfRect(StampBox.X + dx, StampBox.Y + dy, StampBox.Width, StampBox.Height) : StampBox);
			a.StampOutline = StampOutline?.Select((List<PdfPoint> poly) => poly.Select((PdfPoint p) => new PdfPoint(p.X + dx, p.Y + dy)).ToList()).ToList();
		}
	}

	public static List<AnnotSpec> Expand(IReadOnlyList<AnnotSpec> page, IEnumerable<AnnotSpec> selected)
	{
		HashSet<string> selectedIds = selected.Select((AnnotSpec a) => a.Id).ToHashSet(StringComparer.Ordinal);
		HashSet<string> groups = (from a in page
			where selectedIds.Contains(a.Id) && !string.IsNullOrWhiteSpace(a.GroupId)
			select a.GroupId).ToHashSet(StringComparer.Ordinal);
		return page.Where((AnnotSpec a) => a.PageMeasurementScale == null && (selectedIds.Contains(a.Id) || (!string.IsNullOrWhiteSpace(a.GroupId) && groups.Contains(a.GroupId)))).ToList();
	}
}
