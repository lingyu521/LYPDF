using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer.Annotations;

public static partial class AnnotPdfWriter
{
	private static void WriteRevisionCloud(nint annotation, AnnotSpec spec, double pageWidth, double pageHeight, int rotation)
	{
		bool polygon = spec.Type == "polygon";
		if (spec.Pts.Count < (polygon ? 3 : 2))
			throw new IOException("The revision cloud is missing its editable outline.");

		var boundary = (polygon ? spec.Pts : spec.Pts.Take(2)).Select(ToPdfPoint).ToArray();
		var outline = RevisionCloudGeometry.Create(spec);
		var baseBoundary = outline == null && spec.CurveSegments is { Count: > 0 }
			? AnnotationCurveGeometry.Sample(spec).Select(ToPdfPoint).ToArray() : boundary;
		float left = (float)baseBoundary.Min(p => p.X);
		float bottom = (float)baseBoundary.Min(p => p.Y);
		float right = (float)baseBoundary.Max(p => p.X);
		float top = (float)baseBoundary.Max(p => p.Y);
		var curves = outline?.Curves.Select(curve => new WaveBezier(ToPdfPoint(curve.Start), ToPdfPoint(curve.Control1),
			ToPdfPoint(curve.Control2), ToPdfPoint(curve.End))).ToArray();
		float width = (float)Math.Max(ViewportZoomMath.DipToPt(0.5), spec.Thickness);
		float inset = (float)((outline?.Protrusion ?? 0.0) + width / 2.0 + 0.01);
		var rect = PdfContentOps.BBox(left - inset, bottom - inset, right + inset, top + inset);

		if (PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) == 0 ||
			PdfiumNative.FPDFAnnot_SetCloudyBorder(annotation, (float)RevisionCloudGeometry.Intensity(spec.CloudIntensity),
				width, inset) == 0)
			throw new IOException("Cannot write the standard PDF revision cloud border.");

		SetColor(annotation, spec.Color, 0, spec.ImportedCloudOutline == null ? (byte)255 : PdfContentOps.A(spec.Color));

		if (polygon)
		{
			var vertices = boundary.Select(p => new PdfiumNative.FS_POINTF { x = (float)p.X, y = (float)p.Y }).ToArray();
			if (PdfiumNative.FPDFAnnot_SetVertices(annotation, vertices, (ulong)vertices.Length) == 0)
				throw new IOException("Cannot write revision cloud vertices.");
			BluebeamCurveInterop.Write(annotation, spec, boundary, ToPdfPoint);
		}
		string basePath = polygon ? CurvedVertexPdfPath(spec, ToPdfPoint)
			: ShapeStrokePdfPath(spec, left, bottom, right, top, spec.Type == "ellipse");
		string strokePath = curves != null ? CloudPdfPath(curves) : basePath;
		string operators = FormattableString.Invariant($"q {PdfContentOps.Rgb(spec.Color)} RG {width:F4} w 1 J 1 j {strokePath} S Q");
		if (spec.ImportedCloudOutline != null)
			SetSharedStrokeAppearance(annotation, spec, operators);
		else if (PdfiumNative.FPDFAnnot_SetAP(annotation, 0, operators) == 0)
			throw new IOException("Cannot write the PDF revision cloud appearance.");

		PdfPoint ToPdfPoint(PdfPoint point)
		{
			var (x, y) = PdfContentOps.PtsToPdfPt(point, pageWidth, pageHeight, rotation);
			return new PdfPoint(x, y);
		}
	}

	private static string CloudPdfPath(IReadOnlyList<WaveBezier> curves)
	{
		var start = curves[0].Start;
		var path = new StringBuilder(FormattableString.Invariant($"{start.X:F4} {start.Y:F4} m "));
		foreach (var curve in curves)
		{
			path.Append(FormattableString.Invariant($"{curve.Control1.X:F4} {curve.Control1.Y:F4} {curve.Control2.X:F4} {curve.Control2.Y:F4} {curve.End.X:F4} {curve.End.Y:F4} c "));
		}
		return path.Append('h').ToString();
	}

}
