using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer.Annotations;

public static partial class AnnotPdfWriter
{
	private static void WriteArc(nint annotation, AnnotSpec spec, double pageWidth, double pageHeight, int rotation)
	{
		if (!AnnotationArcGeometry.IsValid(spec.Arc))
			throw new IOException("The annotation has no valid ellipse arc.");
		var arc = AnnotationArcGeometry.Transform(spec.Arc!, point => ToPdfPoint(point, pageWidth, pageHeight, rotation));
		var x = arc.AxisX;
		var y = arc.AxisY;
		double rx = Math.Sqrt(x.X * x.X + x.Y * x.Y), ry = Math.Sqrt(y.X * y.X + y.Y * y.Y);
		// Revu uses the oriented ellipse frame for corner and rotation handles, including for a circle.
		double orientation = BluebeamArcInterop.Positive(Math.Atan2(x.Y, x.X) * 180 / Math.PI);
		double handedness = Math.Sign(x.X * y.Y - x.Y * y.X);
		double start = handedness * arc.StartAngle;
		double sweep = handedness * arc.SweepAngle;
		if (sweep < 0)
			start += sweep;
		start = BluebeamArcInterop.Positive(start);
		double startDirection = BluebeamArcInterop.ToPolarAngle(start, rx, ry);
		double endDirection = BluebeamArcInterop.ToPolarAngle(start + Math.Abs(sweep), rx, ry);
		double strokeWidth = Math.Max(0, spec.Thickness);
		const float inset = .5f;
		double pad = inset + strokeWidth / 2;
		var formBox = PdfContentOps.BBox((float)(arc.Center.X - rx - pad), (float)(arc.Center.Y - ry - pad),
			(float)(arc.Center.X + rx + pad), (float)(arc.Center.Y + ry + pad));
		var rect = formBox;
		PdfiumNative.FS_MATRIX? formMatrix = null;
		if (orientation != 0)
		{
			double rad = orientation * Math.PI / 180;
			double cosine = Math.Cos(rad), sine = Math.Sin(rad);
			double halfWidth = Math.Abs(cosine) * (rx + pad) + Math.Abs(sine) * (ry + pad);
			double halfHeight = Math.Abs(sine) * (rx + pad) + Math.Abs(cosine) * (ry + pad);
			rect = PdfContentOps.BBox((float)(arc.Center.X - halfWidth), (float)(arc.Center.Y - halfHeight),
				(float)(arc.Center.X + halfWidth), (float)(arc.Center.Y + halfHeight));
			formMatrix = new()
			{
				a = (float)cosine, b = (float)sine, c = (float)-sine, d = (float)cosine,
				e = (float)(halfWidth - (cosine * arc.Center.X - sine * arc.Center.Y)),
				f = (float)(halfHeight - (sine * arc.Center.X + cosine * arc.Center.Y))
			};
		}
		if (PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) == 0 ||
			PdfiumNative.FPDFAnnot_SetLypdfCircleArc(annotation, (float)startDirection, (float)endDirection,
				(float)BluebeamArcInterop.Positive(-orientation), inset) == 0)
			throw new IOException("Cannot write the editable circle arc.");
		SetColor(annotation, spec.Color, 0, PdfContentOps.A(spec.Color));
		var canonical = new AnnotationArc(arc.Center, new(rx, 0), new(0, ry), start, Math.Abs(sweep), arc.IsCircular);
		string path = BezierPdfPath(AnnotationArcGeometry.Cubics(canonical), closed: false);
		string fill = "";
		if (spec.HasFillContent)
		{
			path += FormattableString.Invariant($"{arc.Center.X:F4} {arc.Center.Y:F4} l h ");
			SetColor(annotation, spec.FillColor, 1);
			double fillOpacity = Math.Clamp(spec.FillOpacity, 0, 1) * PdfContentOps.A(spec.FillColor) / 255;
			if (fillOpacity > 0)
				fill = FormattableString.Invariant($"q {fillOpacity:F4} ca {PdfContentOps.Rgb(spec.FillColor)} rg {path}f Q ");
		}
		string stroke = FormattableString.Invariant(
			$"q {PdfContentOps.Rgb(spec.Color)} RG {strokeWidth:F4} w 1 J 1 j {PdfContentOps.DashOp(spec.LineStyle)} {path}S Q");
		if (spec.HasFillContent && (spec.ExternalPattern != null || spec.FillStyle is not (FillStyles.None or FillStyles.Solid)) &&
			spec.EffectiveHatchPattern is { } pattern)
		{
			string cell = HatchPatternOps.RenderCellOps(pattern, spec.HatchColor, spec.FillColor, spec.EffectiveFillScale,
				spec.FillLineWidth, spec.FillDotSize);
			string appearance = $"q /GS1 gs /Pattern cs /P1 scn {path}f Q {stroke}";
			if (PdfiumNative.FPDFAnnot_SetAPPattern(annotation, 0, appearance, cell,
				(float)(pattern.TileW * spec.EffectiveFillScale), (float)(pattern.TileH * spec.EffectiveFillScale),
				spec.IsFillHighlight ? "Multiply" : "Normal", (float)Math.Clamp(spec.FillOpacity, 0, 1), "",
				PdfContentOps.R(spec.HatchColor) / 255f, PdfContentOps.G(spec.HatchColor) / 255f,
				PdfContentOps.B(spec.HatchColor) / 255f, PdfContentOps.R(spec.Color) / 255f,
				PdfContentOps.G(spec.Color) / 255f, PdfContentOps.B(spec.Color) / 255f) == 0)
				throw new IOException("Cannot write the arc PDF hatch appearance.");
		}
		else
			SetSharedStrokeAppearance(annotation, spec, fill + stroke);
		if (formMatrix is { } matrix && PdfiumNative.FPDFAnnot_SetLypdfCircleArcForm(annotation, formBox, matrix) == 0)
			throw new IOException("Cannot write the rotated arc PDF appearance transform.");
	}

	private static PdfPoint ToPdfPoint(PdfPoint point, double width, double height, int rotation)
	{
		var (x, y) = PdfContentOps.PtsToPdfPt(point, width, height, rotation);
		return new(x, y);
	}

	private static string BezierPdfPath(IReadOnlyList<WaveBezier> curves, bool closed)
	{
		if (curves.Count == 0)
			return "";
		var path = new StringBuilder(FormattableString.Invariant($"{curves[0].Start.X:F4} {curves[0].Start.Y:F4} m "));
		foreach (var curve in curves)
			path.Append(FormattableString.Invariant($"{curve.Control1.X:F4} {curve.Control1.Y:F4} {curve.Control2.X:F4} {curve.Control2.Y:F4} {curve.End.X:F4} {curve.End.Y:F4} c "));
		if (closed)
			path.Append("h ");
		return path.ToString();
	}

	private static string CurvedVertexPdfPath(AnnotSpec spec, Func<PdfPoint, PdfPoint> toPdf)
	{
		var vertices = AnnotationCurveGeometry.Vertices(spec);
		bool closed = AnnotationCurveGeometry.Closed(spec);
		if (vertices.Count == 0)
			return "";
		var start = toPdf(vertices[0]);
		var path = new StringBuilder(FormattableString.Invariant($"{start.X:F4} {start.Y:F4} m "));
		var edges = spec.CurveSegments?.ToDictionary(segment => segment.Edge) ?? new();
		int count = vertices.Count - (closed ? 0 : 1);
		for (int edge = 0; edge < count; edge++)
		{
			var end = toPdf(vertices[(edge + 1) % vertices.Count]);
			if (edges.TryGetValue(edge, out var curve))
			{
				var c1 = toPdf(curve.Control1);
				var c2 = toPdf(curve.Control2);
				path.Append(FormattableString.Invariant($"{c1.X:F4} {c1.Y:F4} {c2.X:F4} {c2.Y:F4} {end.X:F4} {end.Y:F4} c "));
			}
			else if (!closed || edge != count - 1)
			{
				path.Append(FormattableString.Invariant($"{end.X:F4} {end.Y:F4} l "));
			}
		}
		if (closed)
			path.Append("h ");
		return path.ToString();
	}
}
