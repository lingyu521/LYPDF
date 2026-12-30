using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PdfViewer.Annotations;

internal static class StandardLineInterop
{
	private const uint MaxAppearanceBytes = 2048;
	private const double CoordinateTolerance = .006;
	private const string Number = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)";
	private const string EmptyDash = @"\[\s*\]\s*" + Number + @"\s+d";
	private static readonly Regex SimpleStroke = new(
		@"\A\s*(?<saved>q\s+)?(?:(?<r>" + Number + @")\s+(?<g>" + Number + @")\s+(?<b>" + Number +
		@")\s+RG|(?<gray>" + Number + @")\s+G)\s+(?:(?:" + Number + @"\s+){3}rg\s+)?(?<width>" + Number + @")\s+w\s+" +
		@"(?:0\s+J\s+)?(?:[012]\s+j\s+)?(?:\[\s*(?<dashes>(?:" + Number + @"(?:\s+" + Number + @"){0,7})?)\s*\]\s*" +
		@"(?<phase>" + Number + @")\s+d\s+)?(?<x0>" + Number + @")\s+(?<y0>" + Number + @")\s+m\s+" +
		@"(?<x1>" + Number + @")\s+(?<y1>" + Number + @")\s+l\s+S(?:\s*" + EmptyDash +
		@")?(?:\s+(?<restored>Q))?\s*\z",
		RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
	private static readonly PolylineEnding NoEnding = new(ArrowStyles.None, "None", 0, 0);
	private static readonly string[] UnsupportedKeys =
	[
		"Measure", "IT", "ITEx", "IRT", "RT", "Popup",
		"AS", "BE", "OC", "RC", "BM", "ca", "IC", "Rotate", "Rotation",
		"Cap", "CP", "CO", "LL", "LLE", "LLO", "LES", "PatternName"
	];

	internal static bool IsCandidate(nint annotation) =>
		PdfiumNative.FPDFAnnot_GetSubtype(annotation) == PdfiumNative.FPDF_ANNOT_LINE &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "LineStyle") == 0 &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "LineStyleName") == 0;

	internal static AnnotSpec? Read(nint annotation, double pageHeight, AnnotSpec? previous, bool allowRevu = false, bool inGroup = false)
	{
		// Admit flat-ended opaque lines with standard stroke parameters and keep
		// private patterns and other appearance-dependent features native.
		if (!double.IsFinite(pageHeight) || PdfiumNative.FPDFAnnot_GetFlags(annotation) != AnnotPdfWriter.ANNOT_PRINT ||
			UnsupportedKeys.Any(key => !(allowRevu && key == "IC") && !(inGroup && key is "IRT" or "RT") &&
				PdfiumNative.FPDFAnnot_HasKey(annotation, key) != 0) ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetLine(annotation, out var start, out var end) == 0 ||
			PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) == 0 ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			style.LineStyle is not ((int)PdfMarkupLineStyle.Solid or (int)PdfMarkupLineStyle.Dashed or (int)PdfMarkupLineStyle.Unknown) ||
			style.Stroke == 0 || style.StrokeOpacity is not (-1 or 1))
			return null;

		var endings = SharedMarkupFields.ReadLineEndings(annotation);
		if (PdfiumNative.FPDFAnnot_HasKey(annotation, "LE") != 0 &&
			(endings.Length != 2 || endings.Any(ending => ending != PdfMarkupLineEnding.None)))
			return null;
		if (PdfiumNative.FPDFAnnot_HasKey(annotation, "SlopeType") != 0 &&
			SharedMarkupFields.ReadNumbers(annotation, "SlopeType", 1) is not [0])
			return null;

		bool dashed = style.LineStyle == (int)PdfMarkupLineStyle.Dashed;
		float[] dashes = dashed ? SharedMarkupFields.ReadNumbers(annotation, "D", 8, "BS") : [];
		if (dashed && (dashes.Length == 0 || dashes.Any(value => !float.IsFinite(value) || value is < 0 or > 10000) ||
			dashes.All(value => value == 0)))
			return null;
		double width = style.Width < 0 ? 1 : style.Width;
		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		if (!double.IsFinite(width) || width is <= 0 or > 200 || string.IsNullOrWhiteSpace(id) ||
			id.Any(char.IsControl) || !HasPlausibleBounds(start, end, rect) ||
			!MatchesAppearance(annotation, start, end, width, style.Stroke, dashes))
			return null;

		LineStyles lineStyle = BluebeamShapeInterop.ClosestDashStyle(dashes);
		string subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		return new AnnotSpec
		{
			Type = "line",
			Id = id,
			Pts = [new(start.x, pageHeight - start.y), new(end.x, pageHeight - end.y)],
			Color = style.Stroke,
			Thickness = width,
			LineStyle = lineStyle,
			ImportedPolylineStroke = dashed ? new PolylineStroke(lineStyle, dashes, NoEnding, NoEnding, style.Stroke) : null,
			UseFlatLineCaps = true,
			Subject = string.IsNullOrEmpty(subject) ? null : subject,
			Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536),
			Author = AnnotPdfReader.StringValue(annotation, "T", 8192),
			Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch,
			TrackingIssue = previous?.TrackingIssue,
			GroupId = previous?.GroupId
		};
	}

	private static bool HasPlausibleBounds(PdfiumNative.FS_POINTF start, PdfiumNative.FS_POINTF end, PdfiumNative.FS_RECTF rect) =>
		Math.Abs(start.x) <= 1e8f && Math.Abs(start.y) <= 1e8f && Math.Abs(end.x) <= 1e8f && Math.Abs(end.y) <= 1e8f &&
		(start.x != end.x || start.y != end.y) &&
		float.IsFinite(rect.left) && float.IsFinite(rect.right) && float.IsFinite(rect.bottom) && float.IsFinite(rect.top) &&
		rect.left <= Math.Min(start.x, end.x) && rect.right >= Math.Max(start.x, end.x) &&
		rect.bottom <= Math.Min(start.y, end.y) && rect.top >= Math.Max(start.y, end.y) &&
		rect.right > rect.left && rect.top > rect.bottom;

	private static bool MatchesAppearance(nint annotation, PdfiumNative.FS_POINTF start, PdfiumNative.FS_POINTF end,
		double width, uint color, float[] dashes)
	{
		uint size = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, 0, 0);
		if (size is <= 2 or > MaxAppearanceBytes || (size & 1) != 0)
			return false;
		nint buffer = Marshal.AllocHGlobal((int)size);
		string appearance;
		try
		{
			if (PdfiumNative.FPDFAnnot_GetAP(annotation, 0, buffer, size) != size)
				return false;
			appearance = Marshal.PtrToStringUni(buffer, (int)size / 2 - 1)!;
		}
		finally { Marshal.FreeHGlobal(buffer); }

		Match match;
		try { match = SimpleStroke.Match(appearance); }
		catch (RegexMatchTimeoutException) { return false; }
		if (!match.Success || match.Groups["saved"].Success != match.Groups["restored"].Success ||
			!(Math.Abs(ReadNumber("width") - width) <= CoordinateTolerance) ||
			!MatchesDashes())
			return false;
		int gray = ColorByte("gray");
		if (match.Groups["gray"].Success
			? gray != PdfContentOps.R(color) || gray != PdfContentOps.G(color) || gray != PdfContentOps.B(color)
			: ColorByte("r") != PdfContentOps.R(color) || ColorByte("g") != PdfContentOps.G(color) ||
				ColorByte("b") != PdfContentOps.B(color))
			return false;
		return (MatchesPoint(start, "x0", "y0") && MatchesPoint(end, "x1", "y1")) ||
			(dashes.Length == 0 && MatchesPoint(end, "x0", "y0") && MatchesPoint(start, "x1", "y1"));

		double ReadNumber(string name) => double.TryParse(match.Groups[name].ValueSpan, NumberStyles.Float,
			CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
		bool MatchesDashes()
		{
			if (!match.Groups["phase"].Success)
				return dashes.Length == 0;
			if (ReadNumber("phase") != 0)
				return false;
			int index = 0;
			foreach (string token in match.Groups["dashes"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
			{
				if (index >= dashes.Length ||
					!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float length) ||
					length != dashes[index++])
					return false;
			}
			return index == dashes.Length;
		}
		int ColorByte(string name)
		{
			double value = ReadNumber(name);
			return value is >= 0 and <= 1 ? (int)Math.Round(value * 255, MidpointRounding.AwayFromZero) : -1;
		}
		bool MatchesPoint(PdfiumNative.FS_POINTF point, string x, string y) =>
			Math.Abs(ReadNumber(x) - point.x) <= CoordinateTolerance && Math.Abs(ReadNumber(y) - point.y) <= CoordinateTolerance;
	}
}
