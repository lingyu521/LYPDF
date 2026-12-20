using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace PdfViewer.Annotations;

public static partial class AnnotPdfWriter
{
	private static void WriteFreeText(nint page, nint annotation, AnnotSpec spec, double width, double height,
		int rotation, bool combineCloudAppearance)
	{
		if (spec.Pts.Count == 0)
			return;
		var frame = TextAnnotationGeometry.Frame(spec);
		var cloudShape = spec.HasCallout && spec.Callout == AnnotationCallout.Cloud
			? AnnotationCalloutGeometry.CloudShape(spec) : null;
		var cloud = cloudShape == null ? null : RevisionCloudGeometry.Create(cloudShape);
		bool separateCloud = cloudShape != null && !combineCloudAppearance;
		var leaders = AnnotationCalloutGeometry.Leaders(spec, cloud, frame).ToArray();
		var arrows = leaders.Select(path => AnnotationCalloutGeometry.Arrow(spec, path)).ToArray();
		// ISO FreeText has one /CL. Keep all branches in the appearance and editable PV_Spec.
		var leader = leaders.FirstOrDefault() ?? [];
		var glyphOrigin = TextAnnotationGeometry.GlyphOrigin(spec);
		var glyphs = spec.TextOutline?.Select(contour => contour.Select(p =>
			new PdfPoint(glyphOrigin.X + p.X * spec.FontSize, glyphOrigin.Y + p.Y * spec.FontSize)).ToArray()).ToArray() ?? [];
		double strokeWidth = spec.HasCallout && double.IsFinite(spec.Thickness) && spec.Thickness > 0
			? spec.Thickness : Math.Max(0.5, spec.Thickness);
		double margin = spec.TextFrame || spec.HasCallout ? strokeWidth / 2 : 0;
		if (spec.HasCallout)
			margin += 0.5 + Math.Max(!separateCloud ? cloud?.Protrusion ?? 0 : 0,
				spec.LineStyle == LineStyles.Wavy ? Math.Max(2, strokeWidth * 1.5) : 0);
		if (cloudShape != null && !separateCloud)
			margin += Math.Max(0, cloudShape.Thickness - strokeWidth) / 2;
		var cloudCorners = cloudShape == null ? [] : AnnotationCalloutGeometry.CloudCorners(spec);
		var cloudBoundary = cloud == null && cloudShape is { CurveSegments.Count: > 0 }
			? AnnotationCurveGeometry.Sample(cloudShape) : cloudCorners;
		var layout = FreeTextLayout.Create(spec, frame.Select(ToPdf).ToArray(), margin,
			leaders.SelectMany(path => path).Concat(arrows.SelectMany(path => path)).Concat(glyphs.SelectMany(contour => contour))
				.Concat(separateCloud ? [] : cloudBoundary).Select(ToPdf));
		var bounds = layout.Bounds;
		if (PdfiumNative.FPDFAnnot_SetRect(annotation, ref bounds) == 0)
			throw new IOException("Cannot write the PDF text annotation bounds.");
		WriteFreeTextProperties(annotation, spec, strokeWidth);

		var ops = new StringBuilder();
		var imported = AnnotationCalloutGeometry.UsesSharedLanding(spec) && spec.LineStyle == LineStyles.Solid
			? spec.ImportedCallout : null;
		if (imported != null && leaders.Length > 0)
		{
			// Preserve one shared stem and a separate subpath for each additional tip.
			var path = Path(leaders[0], false) + string.Concat(leaders.Skip(1).Select(line => Path(line[1..], false)));
			Stroke(path, spec.EffectiveCalloutStrokeColor, styled: true, leaderStyle: imported);
		}
		else
			foreach (var path in leaders)
				Stroke(DrawPath(path, false), spec.EffectiveCalloutStrokeColor, styled: true);
		if (cloudShape != null && !separateCloud)
			Stroke(CloudPath(), cloudShape.Color, styled: false, widthOverride: cloudShape.Thickness);
		foreach (var arrow in arrows)
		{
			if (arrow.Count == 0) continue;
			if (spec.Arrow is ArrowStyles.Hollow or ArrowStyles.HollowCircle)
				Stroke(Path(arrow, spec.Arrow == ArrowStyles.HollowCircle), spec.EffectiveCalloutStrokeColor, styled: false, leaderStyle: imported);
			else
				Fill(Path(arrow, true), spec.EffectiveCalloutStrokeColor);
		}
		AppendFreeTextBackground(ops, spec, width, height, rotation);
		if (spec.HasCallout && spec.TextFrame)
			Stroke(DrawPath(frame, true), spec.EffectiveTextFrameColor, styled: true);
		if (glyphs.Length != 0)
			Fill(string.Concat(glyphs.Select(contour => Path(contour, true))), spec.Color);
		else if (spec.RasterBgra != null && spec.RasterW > 0 && spec.RasterH > 0)
			ops.Append(InlineImage(spec.RasterBgra, spec.RasterW, spec.RasterH, bounds.left, bounds.bottom,
				spec.RasterW * 72f / 96f, spec.RasterH * 72f / 96f, rotation));
		else if (spec.HasCallout && !string.IsNullOrWhiteSpace(spec.Text))
			throw new IOException("Cannot generate the callout text appearance.");
		if (!spec.HasCallout)
			AppendFreeTextFrame(ops, spec, width, height, rotation);
		SetFreeTextAppearance(annotation, spec, layout.Wrap(ops.Length == 0 ? "q Q" : ops.ToString()));

		// PDF /CL starts at the target and ends on the text frame. Its bend
		// and final segment use the same geometry as the saved appearance.
		PdfiumNative.FS_POINTF[] standardLeader = leader.Length == 0 ? [] :
			leader.Reverse().Select(p =>
			{
				var point = ToPdf(p);
				return new PdfiumNative.FS_POINTF { x = (float)point.X, y = (float)point.Y };
			}).ToArray();
		string ending = leader.Length == 0 ? "None" : spec.Arrow == ArrowStyles.Hollow ? "OpenArrow" : LineEndingName(spec.Arrow, IsFilledEnding(spec.Arrow));
		var insets = layout.Insets;
		if (PdfiumNative.FPDFAnnot_SetLypdfFreeTextLayout(annotation, in insets, Math.Clamp(spec.TextAlignment, 0, 2),
			standardLeader, (nuint)standardLeader.Length, ending,
			leader.Length == 0 || spec.Arrow == ArrowStyles.None ? 0 : (float?)spec.CalloutArrowScale ?? RevuArrowScale(spec.Arrow, strokeWidth),
			layout.Rotation, layout.FormBox, layout.FormMatrix) == 0)
			throw new IOException("Cannot write the PDF text annotation layout.");

		if (separateCloud)
			WriteCloudPart(page, annotation, spec, cloudShape!, cloud, cloudCorners.Select(ToPdf).ToArray(),
				cloudBoundary.Select(ToPdf).ToArray(), ToPdf, CloudPath());

		PdfPoint ToPdf(PdfPoint point)
		{
			var (x, y) = PdfContentOps.PtsToPdfPt(point, width, height, rotation);
			return new(x, y);
		}
		string CloudPath() => cloud == null
			? cloudShape is { CurveSegments.Count: > 0 } ? CurvedVertexPdfPath(cloudShape, ToPdf) : Path(cloudCorners, true)
			: CloudPdfPath(cloud.Curves.Select(curve =>
			new WaveBezier(ToPdf(curve.Start), ToPdf(curve.Control1), ToPdf(curve.Control2), ToPdf(curve.End))).ToArray());
		string Path(IReadOnlyList<PdfPoint> points, bool closed) =>
			AnnotationStrokeGeometry.PdfPath(points.Select(ToPdf).ToArray(), closed);
		string DrawPath(IReadOnlyList<PdfPoint> points, bool closed) =>
			Path(spec.LineStyle == LineStyles.Wavy ? AnnotationStrokeGeometry.Wave(points, closed, strokeWidth) : points, closed);
		void Stroke(string path, uint color, bool styled, double? widthOverride = null, RevuCalloutLayout? leaderStyle = null) => ops.Append(FormattableString.Invariant(
			$"q {PdfContentOps.Rgb(color)} RG {(widthOverride ?? strokeWidth):F4} w {leaderStyle?.Cap ?? 1} J {leaderStyle?.Join ?? 1} j {(styled ? PdfContentOps.DashOp(spec.LineStyle) : "")} {path} S Q "));
		void Fill(string path, uint color) => ops.Append($"q {PdfContentOps.Rgb(color)} rg {path} f Q ");
	}

	private static void WriteCloudPart(nint page, nint parent, AnnotSpec owner, AnnotSpec cloudShape,
		RevisionCloudGeometry.Outline? cloud, PdfPoint[] corners, PdfPoint[] boundary,
		Func<PdfPoint, PdfPoint> toPdf, string path)
	{
		var child = PdfiumNative.FPDFPage_CreateAnnot(page, PdfiumNative.FPDF_ANNOT_POLYGON);
		if (child == 0)
			throw new IOException("Cannot create the PDF cloud outline.");
		try
		{
			double strokeWidth = cloudShape.Thickness;
			float outset = (float)((cloud?.Protrusion ?? 0) + strokeWidth / 2 + 0.5);
			var rect = PdfContentOps.BBox((float)boundary.Min(p => p.X) - outset, (float)boundary.Min(p => p.Y) - outset,
				(float)boundary.Max(p => p.X) + outset, (float)boundary.Max(p => p.Y) + outset);
			var points = corners.Select(p => new PdfiumNative.FS_POINTF { x = (float)p.X, y = (float)p.Y }).ToArray();
			cloudShape.Created = owner.Created;
			cloudShape.Author = owner.Author;
			cloudShape.Subject = owner.Subject ?? "Cloud+";
			cloudShape.Locked = owner.Locked;
			WriteIdentity(child, cloudShape);
			WriteIsoCommonKeys(child, cloudShape);
			SetColor(child, cloudShape.Color, 0);
			if (PdfiumNative.FPDFAnnot_SetRect(child, ref rect) == 0 ||
				PdfiumNative.FPDFAnnot_SetVertices(child, points, (ulong)points.Length) == 0 ||
				PdfiumNative.FPDFAnnot_SetCloudyBorder(child, (float)RevisionCloudGeometry.Intensity(owner.CloudIntensity),
					(float)strokeWidth, 0) == 0)
				throw new IOException("Cannot write the PDF cloud outline.");
			BluebeamCurveInterop.Write(child, cloudShape, corners, toPdf);
			SetAppearance(child, cloudShape, FormattableString.Invariant(
				$"q {PdfContentOps.Rgb(cloudShape.Color)} RG {strokeWidth:F4} w 1 J 1 j {path} S Q"));
			AnnotationAppearanceInterop.RecordAppearance(child, cloudShape);
			if (PdfiumNative.FPDFAnnot_StageLypdfCloudPart(parent, child) == 0)
				throw new IOException("Cannot link the PDF cloud outline to its callout.");
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(child); }
	}

	private static void WriteFreeTextProperties(nint annotation, AnnotSpec spec, double strokeWidth)
	{
		uint outline = spec.TextFrame ? spec.EffectiveTextFrameColor :
			spec.HasCallout ? spec.EffectiveCalloutStrokeColor : spec.Color;
		double alpha = FreeTextBackgroundAlpha(spec);
		if (alpha > 0)
			SetColor(annotation, spec.FillColor, 0);
		float[] dashes = spec.HasCallout ? PdfContentOps.DashLengths(spec.LineStyle).ToArray() : [];
		var size = spec.Draft != null && double.IsFinite(spec.FontSize) && spec.FontSize is >= .01 and <= 28800
			? spec.FontSize : FontSize(spec.FontSize);
		string horizontal = Math.Clamp(spec.TextAlignment, 0, 2) switch { 1 => "center", 2 => "right", _ => "left" };
		string vertical = Math.Clamp(spec.TextVerticalAlignment, 0, 2) switch { 1 => "middle", 2 => "bottom", _ => "top" };
		// Draft labels already fit their measured frame. Revu reflows /RC on a group move.
		int margin = spec.Draft != null && !string.IsNullOrWhiteSpace(spec.GroupId) ? 0 : 2;
		double lineScale = spec.WrapText || (spec.Draft != null && spec.TextWrapLineScale == 1) ? spec.TextWrapLineScale : 1.4;
		string css = FormattableString.Invariant($"font: {FontFamily(spec.FontFamily)} {size:0.###}pt; text-align:{horizontal}; text-valign:{vertical}; margin:{margin}pt; line-height:{size * lineScale:0.###}pt; color:#{spec.Color & 0xffffff:X6}");
		string defaultAppearance = FormattableString.Invariant($"{PdfContentOps.Rgb(outline)} rg /Helv {size:0.###} Tf");
		if (PdfiumNative.FPDFAnnot_SetLypdfMarkupBorder(annotation, spec.TextFrame ? (float)strokeWidth : 0,
				dashes, (nuint)dashes.Length, alpha > 0 ? (float)alpha : -1) == 0 ||
			PdfiumNative.FPDFAnnot_SetStringValue(annotation, "Contents", spec.Text ?? "") == 0 ||
			PdfiumNative.FPDFAnnot_SetStringValue(annotation, "DA", defaultAppearance) == 0 ||
			PdfiumNative.FPDFAnnot_SetStringValue(annotation, "DS", css) == 0 ||
			PdfiumNative.FPDFAnnot_SetStringValue(annotation, "RC", RichFreeText(spec, css, horizontal)) == 0)
			throw new IOException("Cannot write editable PDF text properties.");
	}

	private static string RichFreeText(AnnotSpec spec, string css, string horizontal)
	{
		XNamespace html = "http://www.w3.org/1999/xhtml";
		XNamespace xfa = "http://www.xfa.org/schema/xfa-data/1.0/";
		var body = new XElement(html + "body", new XAttribute(XNamespace.Xmlns + "xfa", xfa.NamespaceName),
			new XAttribute(xfa + "contentType", "text/html"), new XAttribute(xfa + "spec", "2.2.0"),
			new XAttribute("style", css));
		var runs = spec.TextRuns?.OrderBy(run => run.Start).ToArray() ?? [];
		int offset = 0;
		foreach (string raw in (spec.Text ?? "").Split('\n'))
		{
			string line = raw.TrimEnd('\r');
			var p = new XElement(html + "p", new XAttribute("style", $"text-align:{horizontal}"));
			int next = 0;
			foreach (var run in runs)
			{
				int start = Math.Max(next, Math.Clamp(run.Start - offset, 0, line.Length));
				int end = (int)Math.Clamp((long)run.Start + run.Length - offset, 0, line.Length);
				if (end <= start)
					continue;
				p.Add(XmlText(line[next..start]));
				p.Add(new XElement(html + "span", new XAttribute("style",
					FormattableString.Invariant($"font-family:{FontFamily(run.FontFamily)}; font-size:{FontSize(run.FontSize):0.###}pt")),
					XmlText(line[start..end])));
				next = end;
			}
			p.Add(XmlText(line[next..]));
			body.Add(p);
			offset += raw.Length + 1;
		}
		return "<?xml version=\"1.0\"?>" + body.ToString(SaveOptions.DisableFormatting);
	}

	private static string XmlText(string text) =>
		string.Concat(text.EnumerateRunes().Where(rune => rune.Value >= 32 || rune.Value == 9)
			.Select(rune => rune.Value is 0xfffe or 0xffff ? "\ufffd" : rune.ToString()));

	private static string FontFamily(string? name)
	{
		string safe = name == null ? "" : string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')).Trim();
		return safe.Length == 0 ? "Helvetica" : safe;
	}

	private static double FontSize(double value) => double.IsFinite(value) ? Math.Clamp(value, 4, 288) : 14;

	private sealed record FreeTextLayout(PdfiumNative.FS_RECTF Bounds, PdfiumNative.FS_RECTF Insets,
		float Rotation, PdfiumNative.FS_RECTF[]? FormBox, PdfiumNative.FS_MATRIX[]? FormMatrix, string Inverse)
	{
		internal string Wrap(string operators) => Inverse.Length == 0 ? operators : $"q {Inverse} cm {operators} Q";

		internal static FreeTextLayout Create(AnnotSpec spec, PdfPoint[] frame, double margin, IEnumerable<PdfPoint> other)
		{
			double angle = double.IsFinite(spec.Rotation) ? spec.Rotation % 360 : 0;
			var pivot = frame[0];
			var local = frame.Select(p => AnnotationPlacement.Rotate(p, pivot, angle)).ToArray();
			var frameBox = BoundsOf(local, 0);
			var box = BoundsOf(local.Concat(other.Select(p => AnnotationPlacement.Rotate(p, pivot, angle))), margin);
			var insets = new PdfiumNative.FS_RECTF { left = frameBox.left - box.left, top = box.top - frameBox.top,
				right = box.right - frameBox.right, bottom = frameBox.bottom - box.bottom };
			if (Math.Abs(angle) < 0.0001)
				return new(box, insets, 0, null, null, "");
			double radians = angle * Math.PI / 180;
			double c = Math.Cos(radians), s = Math.Sin(radians);
			var corners = new[] { new PdfPoint(box.left, box.bottom), new PdfPoint(box.left, box.top),
				new PdfPoint(box.right, box.bottom), new PdfPoint(box.right, box.top) };
			var bounds = BoundsOf(corners.Select(p => AnnotationPlacement.Rotate(p, pivot, -angle)), 0);
			var originBox = BoundsOf(corners.Select(p => new PdfPoint(c * p.X + s * p.Y, -s * p.X + c * p.Y)), 0);
			var transform = new PdfiumNative.FS_MATRIX { a = (float)c, b = (float)-s, c = (float)s, d = (float)c,
				e = -originBox.left, f = -originBox.bottom };
			string inverse = FormattableString.Invariant(
				$"{c:F9} {s:F9} {-s:F9} {c:F9} {pivot.X - c * pivot.X + s * pivot.Y:F9} {pivot.Y - s * pivot.X - c * pivot.Y:F9}");
			return new(bounds, insets, (float)((angle + 360) % 360), [box], [transform], inverse);
		}

		private static PdfiumNative.FS_RECTF BoundsOf(IEnumerable<PdfPoint> points, double margin)
		{
			var items = points.ToArray();
			float left = (float)(items.Min(p => p.X) - margin), bottom = (float)(items.Min(p => p.Y) - margin);
			return PdfContentOps.BBox(left, bottom,
				Math.Max(left + 0.01f, (float)(items.Max(p => p.X) + margin)),
				Math.Max(bottom + 0.01f, (float)(items.Max(p => p.Y) + margin)));
		}
	}
}
