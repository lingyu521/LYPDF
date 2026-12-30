using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PdfViewer.Annotations;

internal static class BluebeamShapeInterop
{
	private const int MaxVertices = 8192;
	private const uint MaxCloudAppearanceBytes = 262144;
	private const string Number = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)";
	private const string Operand = Number + @"\s+";
	private static readonly Regex CloudPath = new(
		@"\A\s*q?\s*(?:/[A-Za-z0-9_.-]+\s+gs\s+)?(?:" + Operand + @"){3}RG\s+" + Operand + @"w\s+" +
		@"(?:[0-2]\s+[Jj]\s+){0,2}(?<path>(?:" + Operand + @"){2}m\s+(?:(?:" + Operand + @"){6}c\s*)+)\s*" +
		@"(?:h\s+)?[Ss]\s*Q?\s*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	internal static bool IsCandidate(nint annotation)
	{
		int subtype = PdfiumNative.FPDFAnnot_GetSubtype(annotation);
		return subtype == PdfiumNative.FPDF_ANNOT_POLYLINE ||
			(subtype == PdfiumNative.FPDF_ANNOT_POLYGON && PdfiumNative.FPDFAnnot_HasKey(annotation, "Curves") != 0) ||
			(subtype is PdfiumNative.FPDF_ANNOT_SQUARE or PdfiumNative.FPDF_ANNOT_CIRCLE or PdfiumNative.FPDF_ANNOT_POLYGON &&
				PdfiumNative.FPDFAnnot_HasKey(annotation, "BE") != 0);
	}

	// After Revu regenerates an imported solid fill it leaves PV_Spec intact.
	// Admit only known Revu paths. Complex appearances must stay in the native pass.
	internal static bool IsRevisedFillCandidate(nint annotation) =>
		PdfiumNative.FPDFAnnot_GetSubtype(annotation) is (PdfiumNative.FPDF_ANNOT_SQUARE or
			PdfiumNative.FPDF_ANNOT_CIRCLE or PdfiumNative.FPDF_ANNOT_POLYGON) &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "IC") != 0 &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "PatternName") == 0;

	internal static bool IsRevuFillAppearance(string mode, string appearance) => mode switch
	{
		"Multiply" => appearance.Trim() == "/R0 gs /MWFOForm Do",
		"" or "Normal" => ExternalMarkupColors.ParsePath(appearance, hasFill: true)?.CanChangeFill == true,
		_ => false
	};

	internal static AnnotSpec? ReadRevisedFill(nint annotation, double pageHeight, AnnotSpec? previous)
	{
		if (!IsRevisedFillCandidate(annotation) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "GroupNesting") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "OC") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Image") != 0 ||
			!RevuMarkupInterop.IsUnrotated(annotation, "Rotation") || !RevuMarkupInterop.IsUnrotated(annotation, "Rotate") ||
			ExternalMarkupColors.ReadNormalAppearance(annotation) is not { } appearance ||
			!IsRevuFillAppearance(AnnotPdfReader.StringValue(annotation, "BM", 64), appearance))
			return null;
		previous ??= AnnotPdfReader.ReadOwnedAnnotation(annotation);
		if (previous is not { Type: "rect" or "ellipse" or "polygon", Measurement: null, PageMeasurementScale: null,
			Draft: null, GroupId: null, ParentId: null, Rotation: 0, ExternalPattern: null, FillStyle: FillStyles.Solid or FillStyles.None } ||
			previous.Id.Length != 16 || !previous.Id.All(c => c is >= 'A' and <= 'Z'))
			return null;
		var current = Read(annotation, pageHeight, previous, allowBasic: true);
		return current is { Locked: false, FillStyle: FillStyles.Solid } && current.Type == previous.Type ? current : null;
	}

	internal static AnnotSpec? Read(nint annotation, double pageHeight, AnnotSpec? previous = null, bool allowBasic = false, bool inGroup = false)
	{
		const int hidden = AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN | AnnotPdfWriter.ANNOT_NOVIEW;
		const int locked = AnnotPdfWriter.ANNOT_READONLY | AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS;
		int flags = PdfiumNative.FPDFAnnot_GetFlags(annotation);
		if ((flags & hidden) != 0 || previous?.Measurement != null || previous?.HasCallout == true ||
			previous?.LineStyle == LineStyles.Wavy || !double.IsFinite(pageHeight) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Measure") != 0 ||
			(!inGroup && PdfiumNative.FPDFAnnot_HasKey(annotation, "IRT") != 0) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "ITEx") != 0 || AnnotPdfReader.IsCloudPart(annotation) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "PatternName") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "AS") != 0 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			!float.IsFinite(style.Width) || style.Width is < -1 or > 200 ||
			style.Stroke == 0 || !float.IsFinite(style.StrokeOpacity) || style.StrokeOpacity is < -1 or > 1)
			return null;

		string subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		string intent = AnnotPdfReader.StringValue(annotation, "IT", 128);
		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		if (string.IsNullOrWhiteSpace(id) || subject is "Cloud+" || id.Any(char.IsControl))
			return null;

		int subtype = PdfiumNative.FPDFAnnot_GetSubtype(annotation);
		bool cloud = PdfiumNative.FPDFAnnot_GetCloudyBorderIntensity(annotation, out float cloudIntensity) != 0;
		bool polyline = subtype == PdfiumNative.FPDF_ANNOT_POLYLINE;
		// Revu patterns carry an independent vector appearance and component definitions.
		if (polyline && PdfiumNative.FPDFAnnot_HasKey(annotation, "LineStyle") != 0)
			return null;
		bool curvedPolygon = subtype == PdfiumNative.FPDF_ANNOT_POLYGON && PdfiumNative.FPDFAnnot_HasKey(annotation, "Curves") != 0;
		bool basic = allowBasic && !polyline && !cloud && !curvedPolygon &&
			intent is "" or "Square" or "Circle" or "Polygon" &&
			PdfiumNative.FPDFAnnot_HasKey(annotation, "BE") == 0;
		if ((!polyline && !cloud && !curvedPolygon && !basic) ||
			(cloud && (polyline || style.Fill != 0 || intent is not ("" or "PolygonCloud" or "SquareCloud" or "CircleCloud"))) ||
			(curvedPolygon && !cloud && intent is not ("" or "Polygon")) ||
			(polyline && intent is not ("" or "Polyline" or "PolyLine")))
			return null;
		string? type = subtype switch
		{
			PdfiumNative.FPDF_ANNOT_POLYLINE => "polyline",
			PdfiumNative.FPDF_ANNOT_POLYGON => "polygon",
			PdfiumNative.FPDF_ANNOT_SQUARE => "rect",
			PdfiumNative.FPDF_ANNOT_CIRCLE => "ellipse",
			_ => null
		};
		if (type == null)
			return null;
		List<PdfPoint>? points = type is "polyline" or "polygon"
			? ReadVertices(annotation, pageHeight, polyline ? 2 : 3)
			: ReadCloudRect(annotation, pageHeight);
		if (points == null)
			return null;

		var spec = new AnnotSpec
		{
			Id = id,
			Type = type,
			Pts = points,
			Subject = string.IsNullOrEmpty(subject) ? null : subject,
			Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536),
			Author = AnnotPdfReader.StringValue(annotation, "T", 8192),
			Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch,
			Locked = (flags & locked) != 0,
			Color = PdfContentOps.WithAlpha(style.Stroke, style.StrokeOpacity < 0 ? 1 : style.StrokeOpacity),
			Thickness = style.Width < 0 || style.LineStyle == 0 ? 1 : style.Width,
			FillColor = (curvedPolygon || basic) && !cloud ? style.Fill : 0,
			FillStyle = (curvedPolygon || basic) && !cloud && style.Fill != 0 ? FillStyles.Solid : FillStyles.None,
			FillOpacity = style.FillOpacity >= 0 ? Math.Clamp(style.FillOpacity, 0, 1) : 1,
			IsFillHighlight = (curvedPolygon || basic) && !cloud && style.Fill != 0 &&
				SharedMarkupFields.FillHighlight(AnnotPdfReader.StringValue(annotation, "BM", 64)),
			TrackingIssue = previous?.TrackingIssue,
			GroupId = previous?.GroupId
		};
		if (!BluebeamCurveInterop.Read(annotation, spec, pageHeight))
			return null;
		if (cloud)
		{
			if (ReadCloudOutline(annotation, points, pageHeight, cloudIntensity, spec.Thickness) is not { } outline)
				return null;
			spec.LineStyle = LineStyles.RevisionCloud;
			spec.CloudIntensity = cloudIntensity;
			spec.HasOutlineOnlyCloudAppearance = true;
			spec.ImportedCloudOutline = outline;
			return spec;
		}

		if (style.LineStyle is not ((int)PdfMarkupLineStyle.Solid or (int)PdfMarkupLineStyle.Dashed) &&
			(style.LineStyle != (int)PdfMarkupLineStyle.Unknown || PdfiumNative.FPDFAnnot_HasKey(annotation, "BS") != 0))
			return null;
		float[] dashes = style.LineStyle == (int)PdfMarkupLineStyle.Dashed
			? SharedMarkupFields.ReadNumbers(annotation, "D", 8, "BS") : [];
		if (style.LineStyle == (int)PdfMarkupLineStyle.Dashed && (dashes.Length == 0 ||
			dashes.Any(dash => !float.IsFinite(dash) || dash < 0 || dash > 10000) || dashes.All(dash => dash == 0)))
			return null;
		if (basic)
		{
			spec.LineStyle = ClosestDashStyle(dashes);
			return spec;
		}
		var endings = SharedMarkupFields.ReadLineEndings(annotation);
		if (endings.Length != 0 && endings.Length != 2 ||
			endings.Length == 0 && PdfiumNative.FPDFAnnot_HasKey(annotation, "LE") != 0)
			return null;
		float[] scales = SharedMarkupFields.ReadNumbers(annotation, "LES", 2);
		if (scales.Length != 0 && (scales.Length != 2 || scales.Any(scale => !float.IsFinite(scale) || scale < 0 || scale > 100)))
			return null;
		var start = ReadEnding(endings.ElementAtOrDefault(0), scales.ElementAtOrDefault(0), style.Fill);
		var end = ReadEnding(endings.ElementAtOrDefault(1), scales.ElementAtOrDefault(1), style.Fill);
		if (start == null || end == null)
			return null;
		spec.LineStyle = ClosestDashStyle(dashes);
		spec.ArrowTail = start.Style;
		spec.Arrow = end.Style;
		spec.ImportedPolylineStroke = new(spec.LineStyle, dashes, start, end, style.Stroke);
		return spec;
	}

	private static List<PdfPoint>? ReadVertices(nint annotation, double pageHeight, int minimum)
	{
		ulong count = PdfiumNative.FPDFAnnot_GetVertices(annotation, [], 0);
		if (count < (ulong)minimum || count > MaxVertices)
			return null;
		var vertices = new PdfiumNative.FS_POINTF[(int)count];
		if (PdfiumNative.FPDFAnnot_GetVertices(annotation, vertices, count) != count ||
			vertices.Any(point => !float.IsFinite(point.x) || !float.IsFinite(point.y) || Math.Abs(point.x) > 1E8 || Math.Abs(point.y) > 1E8))
			return null;
		var points = vertices.Select(point => new PdfPoint(point.x, pageHeight - point.y)).ToList();
		return points.Distinct().Take(minimum).Count() == minimum ? points : null;
	}

	private static List<PdfPoint>? ReadCloudRect(nint annotation, double height)
	{
		if (PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) == 0)
			return null;
		float[] insets = SharedMarkupFields.ReadNumbers(annotation, "RD", 4);
		if (insets.Length != 4 || insets.Any(value => !float.IsFinite(value) || value < 0))
			return null;
		double left = Math.Min(rect.left, rect.right) + insets[0];
		double top = height - Math.Max(rect.top, rect.bottom) + insets[1];
		double right = Math.Max(rect.left, rect.right) - insets[2];
		double bottom = height - Math.Min(rect.top, rect.bottom) - insets[3];
		return right > left && bottom > top ? [new(left, top), new(right, bottom)] : null;
	}

	private static PolylineEnding? ReadEnding(PdfMarkupLineEnding ending, double scale, uint fill)
	{
		var style = ending switch
		{
			PdfMarkupLineEnding.None => ArrowStyles.None,
			PdfMarkupLineEnding.OpenArrow => ArrowStyles.Hollow,
			PdfMarkupLineEnding.ClosedArrow => fill == 0 ? ArrowStyles.Hollow : ArrowStyles.Filled45,
			PdfMarkupLineEnding.Circle => fill == 0 ? ArrowStyles.HollowCircle : ArrowStyles.FilledCircle,
			_ => (ArrowStyles)(-1)
		};
		return (int)style < 0 ? null : new(style, ending.ToString(), scale, fill);
	}

	internal static LineStyles ClosestDashStyle(float[] pattern) => pattern.Length switch
	{
		0 => LineStyles.Solid,
		4 => pattern[0] + pattern[1] >= 14 ? LineStyles.LongDashDot : LineStyles.DashDot,
		6 or 8 => LineStyles.LongDashDotDot,
		_ => LineStyles.Dash
	};

	internal static CloudOutlineTemplate? ReadCloudOutline(nint annotation, List<PdfPoint> points, double pageHeight,
		double intensity, double width)
	{
		uint bytes = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, 0, 0);
		if (bytes is <= 2 or > MaxCloudAppearanceBytes || (bytes & 1) != 0 ||
			PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) == 0)
			return null;
		nint buffer = Marshal.AllocHGlobal((int)bytes);
		string? appearance;
		try
		{
			appearance = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, buffer, bytes) == bytes
				? Marshal.PtrToStringUni(buffer, (int)bytes / 2 - 1) : null;
		}
		finally { Marshal.FreeHGlobal(buffer); }
		if (appearance == null)
			return null;
		var match = CloudPath.Match(appearance);
		if (!match.Success)
			return null;
		var path = match.Groups["path"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		const int operands = 7;
		if ((path.Length - 3) % operands != 0 || path.Length > 3 + 1200 * operands ||
			!ReadPoint(path, 0, out var start))
			return null;
		var curves = new List<WaveBezier>();
		for (int index = 3; index < path.Length; index += operands)
		{
			if (!ReadPoint(path, index, out var first) || !ReadPoint(path, index + 2, out var second) ||
				!ReadPoint(path, index + 4, out var end))
				return null;
			curves.Add(new(start, first, second, end));
			start = end;
		}
		if (curves.Count == 0 || MeasurementGeometry.Distance(start, curves[0].Start) > .1)
			return null;
		double margin = Math.Max(0, new[]
		{
			points.Min(point => point.X) - Math.Min(rect.left, rect.right),
			Math.Max(rect.left, rect.right) - points.Max(point => point.X),
			points.Min(point => point.Y) - (pageHeight - Math.Max(rect.top, rect.bottom)),
			pageHeight - Math.Min(rect.top, rect.bottom) - points.Max(point => point.Y)
		}.Max() - width / 2);
		return new(points.ToArray(), curves.ToArray(), intensity, width, margin);

		bool ReadPoint(string[] tokens, int index, out PdfPoint result)
		{
			result = default;
			if (!double.TryParse(tokens[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
				!double.TryParse(tokens[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
				!double.IsFinite(x) || !double.IsFinite(y) ||
				x < Math.Min(rect.left, rect.right) - 24 || x > Math.Max(rect.left, rect.right) + 24 ||
				y < Math.Min(rect.bottom, rect.top) - 24 || y > Math.Max(rect.bottom, rect.top) + 24)
				return false;
			result = new(x, pageHeight - y);
			return true;
		}
	}
}
