using System;
using System.Linq;

namespace PdfViewer.Annotations;

internal static class BluebeamArcInterop
{
	internal static bool IsCandidate(nint annotation) =>
		PdfiumNative.FPDFAnnot_GetSubtype(annotation) == PdfiumNative.FPDF_ANNOT_CIRCLE &&
		AnnotPdfReader.StringValue(annotation, "IT", 64) == "CircleArc";

	internal static AnnotSpec? Read(nint annotation, double pageHeight, AnnotSpec? previous, bool allowHatch = false)
	{
		const int hidden = AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN | AnnotPdfWriter.ANNOT_NOVIEW;
		const int locked = AnnotPdfWriter.ANNOT_READONLY | AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS;
		int flags = PdfiumNative.FPDFAnnot_GetFlags(annotation);
		if ((flags & hidden) != 0 || !double.IsFinite(pageHeight) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "IRT") != 0 ||
			!allowHatch && PdfiumNative.FPDFAnnot_HasKey(annotation, "PatternName") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Measure") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "AS") != 0 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) == 0 ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			style.Stroke == 0 || !float.IsFinite(style.Width) || style.Width is < -1 or > 200 ||
			style.LineStyle is not (0 or (int)PdfMarkupLineStyle.Solid or (int)PdfMarkupLineStyle.Dashed))
			return null;

		float[] start = SharedMarkupFields.ReadNumbers(annotation, "Angle1", 1);
		float[] end = SharedMarkupFields.ReadNumbers(annotation, "Angle2", 1);
		float[] rotation = SharedMarkupFields.ReadNumbers(annotation, "Rotation", 1);
		float[] insets = SharedMarkupFields.ReadNumbers(annotation, "RD", 4);
		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		if (start.Length != 1 || end.Length != 1 || Math.Abs(start[0]) > 720 || Math.Abs(end[0]) > 720 ||
			insets.Length != 4 || insets.Any(value => value is < 0 or > 256) ||
			rotation.Any(value => Math.Abs(value) > 360) || string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl))
			return null;

		// Revu keeps the rectangle of the whole underlying ellipse and insets
		// its path by the saved border padding plus one half of the stroke.
		double width = style.Width > 0 || PdfiumNative.FPDFAnnot_HasKey(annotation, "BS") != 0 ? style.Width : 1;
		double angle = rotation.Length == 0 ? 0 : rotation[0];
		var source = rect;
		if (Math.Abs(angle % 360) > .001 && PdfiumNative.FPDFAnnot_GetLypdfCircleArcFormBox(annotation, out source) == 0)
			return null;
		double left = source.left + insets[0], bottom = source.bottom + insets[1];
		double right = source.right - insets[2], top = source.top - insets[3];
		double rx = (right - left - width) / 2, ry = (top - bottom - width) / 2;
		if (rx <= 0 || ry <= 0)
			return null;
		var center = new PdfPoint((left + right + rect.left + rect.right - source.left - source.right) / 2,
			pageHeight - (bottom + top + rect.bottom + rect.top - source.bottom - source.top) / 2);
		var axisX = AnnotationPlacement.Rotate(new(rx, 0), default, angle);
		var axisY = AnnotationPlacement.Rotate(new(0, -ry), default, angle);
		double startParameter = ToEllipseParameter(start[0], rx, ry);
		double endParameter = ToEllipseParameter(end[0], rx, ry);
		var arc = new AnnotationArc(center, axisX, axisY, startParameter, Positive(endParameter - startParameter),
			IsCircular: Math.Abs(rx - ry) <= Math.Max(rx, ry) * 1E-6);
		if (!AnnotationArcGeometry.IsValid(arc))
			return null;

		float[] dashes = style.LineStyle == (int)PdfMarkupLineStyle.Dashed
			? SharedMarkupFields.ReadNumbers(annotation, "D", 8, "BS") : [];
		if (style.LineStyle == (int)PdfMarkupLineStyle.Dashed &&
			(dashes.Length == 0 || dashes.Any(dash => dash < 0 || dash > 10000) || dashes.All(dash => dash == 0)))
			return null;
		string subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		var spec = new AnnotSpec
		{
			Type = "arc", Id = id, Subject = string.IsNullOrEmpty(subject) ? null : subject,
			Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536),
			Author = AnnotPdfReader.StringValue(annotation, "T", 8192),
			Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch,
			Locked = (flags & locked) != 0,
			Color = PdfContentOps.WithAlpha(style.Stroke, style.StrokeOpacity < 0 ? 1 : style.StrokeOpacity),
			Thickness = width, FillColor = style.Fill, FillOpacity = style.FillOpacity < 0 ? 1 : style.FillOpacity,
			FillStyle = style.Fill == 0 ? FillStyles.None : FillStyles.Solid,
			IsFillHighlight = style.Fill != 0 && SharedMarkupFields.FillHighlight(AnnotPdfReader.StringValue(annotation, "BM", 64)),
			LineStyle = dashes.Length > 0 ? LineStyles.Dash : LineStyles.Solid,
			TrackingIssue = previous?.TrackingIssue,
			GroupId = previous?.GroupId
		};
		AnnotationArcGeometry.Apply(spec, arc);
		return spec;
	}

	internal static double Positive(double angle) => (angle % 360 + 360) % 360;

	// Revu stores the direction of each endpoint from the center, whereas
	// LYPDF evaluates the ellipse with a parametric angle.
	internal static double ToPolarAngle(double parameter, double rx, double ry) =>
		ScaleAngle(parameter, ry, rx);

	private static double ToEllipseParameter(double direction, double rx, double ry) =>
		ScaleAngle(direction, rx, ry);

	private static double ScaleAngle(double angle, double yScale, double xScale)
	{
		double radians = angle * Math.PI / 180;
		return Positive(Math.Atan2(Math.Sin(radians) * yScale, Math.Cos(radians) * xScale) * 180 / Math.PI);
	}
}
