using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

internal static class TextLineInterop
{
	internal static bool IsCandidate(nint annotation) =>
		PdfiumNative.FPDFAnnot_GetSubtype(annotation) is (PdfiumNative.FPDF_ANNOT_LINE or PdfiumNative.FPDF_ANNOT_POLYLINE) &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "LineStyle") != 0 && AnnotPdfReader.HasOwnedMetadata(annotation) &&
		AnnotPdfReader.StringValue(annotation, "LineStyleName", 1024).StartsWith("LYPDF ", StringComparison.Ordinal);

	internal static AnnotSpec? ReadRevision(nint annotation, double height, AnnotSpec? previous)
	{
		previous ??= AnnotPdfReader.ReadOwnedAnnotation(annotation);
		if (previous is not { LineStyle: LineStyles.TextLine, TextLine: { } recipe })
			return null;
		if (!Matches(recipe.EditorFontFamily) && (recipe.EditorFontFamily == recipe.Glyph.Family || !Matches(recipe.Glyph.Family)))
			return null;
		return ReadGeometry(annotation, height, recipe, previous);

		bool Matches(string family) => PdfiumNative.FPDFAnnot_MatchesLypdfTextLinePattern(annotation, recipe.Label, family,
			(float)recipe.FontPt, (float)recipe.SpacingPt, recipe.Dashed ? 1 : 0) != 0;
	}

	internal static AnnotSpec? ReadGeometry(nint annotation, double height, TextLinePattern recipe, AnnotSpec? previous = null)
	{
		bool line = PdfiumNative.FPDFAnnot_GetSubtype(annotation) == PdfiumNative.FPDF_ANNOT_LINE;
		List<PdfPoint> vertices;
		if (line)
		{
			if (PdfiumNative.FPDFAnnot_GetLine(annotation, out var a, out var b) == 0) return null;
			vertices = [Point(a), Point(b)];
		}
		else
		{
			ulong count = PdfiumNative.FPDFAnnot_GetVertices(annotation, [], 0);
			if (count is < 2 or > 8192) return null;
			var raw = new PdfiumNative.FS_POINTF[count];
			if (PdfiumNative.FPDFAnnot_GetVertices(annotation, raw, count) != count) return null;
			vertices = raw.Select(Point).ToList();
		}
		if (vertices.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0)
			return null;
		var spec = previous ?? new AnnotSpec();
		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		if (!string.IsNullOrWhiteSpace(id)) spec.Id = id;
		spec.Type = line ? "line" : "polyline";
		spec.Pts = vertices;
		spec.LineStyle = LineStyles.TextLine;
		spec.TextLine = recipe;
		spec.Thickness = style.Width >= 0 ? style.Width : 1;
		spec.Color = style.Stroke == 0 ? 0xff000000 : style.Stroke;
		if (style.StrokeOpacity is >= 0 and <= 1)
			spec.Color = (spec.Color & 0xffffff) | ((uint)Math.Round(style.StrokeOpacity * 255) << 24);
		spec.Locked = (PdfiumNative.FPDFAnnot_GetFlags(annotation) & ExternalPdfAnnotation.LockFlags) != 0;
		spec.Author = AnnotPdfReader.StringValue(annotation, "T", 8192);
		spec.Subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		spec.Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536);
		spec.Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? spec.Created;
		return spec;

		PdfPoint Point(PdfiumNative.FS_POINTF p) => new(p.x, height - p.y);
	}
}
