using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PdfViewer.Annotations;

public static partial class AnnotPdfWriter
{
	internal static string TextLineStyleName(TextLinePattern pattern)
	{
		string key = FormattableString.Invariant($"{pattern.Label}|{pattern.Glyph.Family}|{pattern.FontPt:R}|{pattern.SpacingPt:R}|{pattern.Dashed}");
		return "LYPDF " + pattern.Label + " " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8];
	}

	internal static void WriteTextLineAppearance(nint annotation, AnnotSpec spec, double width, double height, int rotation)
	{
		var pattern = spec.TextLine ?? throw new InvalidDataException("Missing text line parameters.");
		var layout = TextLineLayout.Create(AnnotationCurveGeometry.Sample(spec), pattern);
		var glyph = pattern.Glyph;
		double em = pattern.FontPt, half = glyph.Height * em / 2;
		var corners = layout.Labels.SelectMany(label => new[] { label.Map(0, -half), label.Map(glyph.Width * em, -half),
			label.Map(0, half), label.Map(glyph.Width * em, half) }).Select(Project);
		var bounds = StrokeBounds(spec, width, height, rotation, corners);
		if (PdfiumNative.FPDFAnnot_SetRect(annotation, ref bounds) == 0)
			throw new IOException("Cannot set text line bounds.");
		string rgb = PdfContentOps.Rgb(spec.Color);
		var ops = new StringBuilder($"q {rgb} RG {rgb} rg {Number(spec.Thickness)} w 0 J 1 j ");
		foreach (var stroke in layout.Strokes)
			ops.Append(Pair(Project(stroke.Start))).Append(" m ").Append(Pair(Project(stroke.End))).Append(" l ");
		ops.Append("S ");
		foreach (var label in layout.Labels)
		{
			var origin = Project(label.Origin);
			var u = Project(label.Map(em, 0));
			var v = Project(label.Map(0, em));
			ops.Append($"q {Number(u.X-origin.X)} {Number(u.Y-origin.Y)} {Number(v.X-origin.X)} {Number(v.Y-origin.Y)} {Pair(origin)} cm /LYGlyph Do Q ");
		}
		ops.Append("Q ").Append(ArrowPdfPath(spec, width, height, rotation));
		SetSharedStrokeAppearance(annotation, spec, ops.ToString());
		var outline = new StringBuilder();
		foreach (var contour in glyph.Contours)
		{
			outline.Append(Pair(contour[0])).Append(" m ");
			for (int i = 1; i < contour.Count; i++) outline.Append(Pair(contour[i])).Append(" l ");
			outline.Append("h ");
		}
		outline.Append("f*");
		if (PdfiumNative.FPDFAnnot_SetLypdfTextLinePattern(annotation, pattern.Label, pattern.EditorFontFamily, (float)em,
				(float)pattern.SpacingPt, pattern.Dashed ? 1 : 0, outline.ToString(), (float)glyph.Width, (float)glyph.Height) == 0 ||
			PdfiumNative.FPDFAnnot_SetStringValue(annotation, "LineStyleName", TextLineStyleName(pattern)) == 0)
			throw new IOException("Cannot embed text line artwork and editable components.");

		PdfPoint Project(PdfPoint p)
		{
			var (x,y) = PdfContentOps.PtsToPdfPt(p, width, height, rotation);
			return new(x,y);
		}
		static string Pair(PdfPoint p) => Number(p.X) + " " + Number(p.Y);
		static string Number(double x) => x.ToString("0.######", CultureInfo.InvariantCulture);
	}
}
