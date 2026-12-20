// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using static PdfViewer.PdfiumNative;

namespace PdfViewer.Annotations;

// /CL gives the actual bend, even when it falls inside the frame. /CLEx supplies
// tips, not a side for each branch. Only share the bend when the paths confirm it.
// Arrow dimensions are relative to /LES so resizing and editing still work.
public sealed record RevuCalloutLayout(double Depth, double HalfWidth, int Cap, int Join)
{
	internal bool Valid => Depth is > 0 and <= 128 && HalfWidth is > 0 and <= 128 &&
		Cap is >= 0 and <= 2 && Join is >= 0 and <= 2;

	internal static RevuCalloutLayout? Read(nint annotation, AnnotSpec spec, PdfPoint port, double pageHeight)
	{
		if (spec.Callout != AnnotationCallout.Arrow || spec.Arrow != ArrowStyles.Hollow ||
			spec.CalloutArrowScale is not (> 0 and <= 128) || !spec.HasCallout ||
			FPDFAnnot_GetObjectCount(annotation) < spec.ExtraLeaderCount + 2) return null;
		var path = FPDFAnnot_GetObject(annotation, 0);
		var points = ReadPath(path, 3 + spec.ExtraLeaderCount * 2, pageHeight);
		if (points == null || !Same(points[0], port) || !Same(points[1], spec.Pts[2]) ||
			!Same(points[2], spec.Pts[3])) return null;
		int cap = FPDFPageObj_GetLineCap(path), join = FPDFPageObj_GetLineJoin(path);
		RevuCalloutLayout? layout = null;
		for (int i = 0; i <= spec.ExtraLeaderCount; i++)
		{
			int end = 2 + 2 * i;
			if (!Same(points[end - 1], spec.Pts[2]) || !Same(points[end], spec.Pts[3 + i])) return null;
			var arrow = FPDFAnnot_GetObject(annotation, i + 1);
			var wings = ReadPath(arrow, 3, pageHeight);
			if (wings == null || !Same(wings[1], points[end]) || FPDFPageObj_GetLineCap(arrow) != cap ||
				FPDFPageObj_GetLineJoin(arrow) != join) return null;
			double scale = spec.CalloutArrowScale.Value;
			var midpoint = new PdfPoint((wings[0].X + wings[2].X) / 2, (wings[0].Y + wings[2].Y) / 2);
			layout ??= new(MeasurementGeometry.Distance(midpoint, wings[1]) / scale,
				MeasurementGeometry.Distance(wings[0], wings[2]) / (2 * scale), cap, join);
			if (!layout.Valid) return null;
			var check = layout.OpenArrow([points[end - 1], points[end]], scale);
			if (check.Count != 3 || !(Same(check[0], wings[0]) && Same(check[2], wings[2]) ||
				Same(check[0], wings[2]) && Same(check[2], wings[0]))) return null;
		}
		return layout;
	}

	internal IReadOnlyList<PdfPoint> OpenArrow(IReadOnlyList<PdfPoint> line, double scale) =>
		AnnotationStrokeGeometry.Arrow(line, ArrowStyles.Hollow, scale,
			length: Depth * scale, open: true, halfWidth: HalfWidth * scale);

	private static bool Same(PdfPoint p, PdfPoint q) => MeasurementGeometry.Distance(p, q) <= .02;

	private static PdfPoint[]? ReadPath(nint obj, int count, double height)
	{
		if (obj == 0 || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_PATH ||
			FPDFPath_CountSegments(obj) != count || FPDFPageObj_GetDashCount(obj) != 0 ||
			FPDFPath_GetDrawMode(obj, out int fill, out int stroke) == 0 || fill != 0 || stroke == 0 ||
			FPDFPageObj_GetMatrix(obj, out var m) == 0) return null;
		var points = new PdfPoint[count];
		for (int i = 0; i < count; i++)
		{
			var segment = FPDFPath_GetPathSegment(obj, i);
			bool move = i == 0 || (i >= 3 && i % 2 != 0);
			if (segment == 0 || FPDFPathSegment_GetType(segment) != (move ? FPDF_SEGMENT_MOVETO : FPDF_SEGMENT_LINETO) ||
				FPDFPathSegment_GetClose(segment) != 0 || FPDFPathSegment_GetPoint(segment, out float x, out float y) == 0)
				return null;
			points[i] = new(x * m.a + y * m.c + m.e, height - (x * m.b + y * m.d + m.f));
		}
		return points;
	}
}
