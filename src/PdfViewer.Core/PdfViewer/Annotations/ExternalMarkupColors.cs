using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PdfViewer.Annotations;

internal sealed class ExternalMarkupColors(string appearance, Group stroke, Group fill)
{
	private const string Number = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)";
	private const string Operand = Number + @"\s+";
	private const string Rgb = "(?:" + Operand + "){3}";
	private static readonly Regex SimplePath = new(
		@"\A\s*(?<saved>q\s+)?(?:/[A-Za-z0-9_.-]+\s+gs\s+)?(?<stroke>" + Rgb + @")RG\s+" + Operand + @"w\s+" +
		@"(?:\[\s*(?:" + Number + @"\s*)+\]\s+" + Operand + @"d\s+)?" +
		@"(?:(?<fill>" + Rgb + @")rg\s+)?(?:(?:" + Operand + @"){4}re|(?:" + Operand + @"){2}m\s+" +
		@"(?:(?:" + Operand + @"){2}l\s+|(?:" + Operand + @"){6}c\s+)+(?:h\s+)?)\s*" +
		@"(?<paint>S|s|B\*?|b\*?)\s*(?<restored>Q\s*)?\z",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	internal bool CanChangeFill => fill.Success;

	internal static ExternalMarkupColors? Read(nint annotation, ExternalPdfAnnotation item)
	{
		// Edit only a single RGB vector path with a known paint operation. Keep
		// third-party hatches, measurements, transforms and other complex forms intact.
		if (item.IsLocked || item.IsReply || item.StrokeColor == null || item.LineStyle == PdfMarkupLineStyle.Cloudy ||
			item.Subtype is not (PdfiumNative.FPDF_ANNOT_SQUARE or PdfiumNative.FPDF_ANNOT_CIRCLE or
				PdfiumNative.FPDF_ANNOT_LINE or PdfiumNative.FPDF_ANNOT_POLYLINE or PdfiumNative.FPDF_ANNOT_POLYGON) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Measure") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "AS") != 0 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2)
			return null;
		return ReadNormalAppearance(annotation) is { } appearance ? ParsePath(appearance, item.FillColor.HasValue) : null;
	}

	internal static string? ReadNormalAppearance(nint annotation)
	{
		uint length = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, 0, 0);
		if (length is <= 2 or > 32768 || length % 2 != 0)
			return null;
		nint buffer = Marshal.AllocHGlobal((int)length);
		string appearance;
		try
		{
			if (PdfiumNative.FPDFAnnot_GetAP(annotation, 0, buffer, length) != length)
				return null;
			appearance = Marshal.PtrToStringUni(buffer, (int)length / 2 - 1)!;
		}
		finally { Marshal.FreeHGlobal(buffer); }
		return appearance;
	}

	internal static ExternalMarkupColors? ParsePath(string appearance, bool hasFill)
	{
		var match = SimplePath.Match(appearance);
		if (!match.Success || match.Groups["saved"].Success != match.Groups["restored"].Success)
			return null;
		bool paintedFill = match.Groups["paint"].Value[0] is 'B' or 'b';
		var fill = match.Groups["fill"];
		if (paintedFill != fill.Success || (paintedFill && !hasFill))
			return null;
		return new(appearance, match.Groups["stroke"], fill);
	}

	internal bool Write(nint annotation, uint? strokeColor, uint? fillColor)
	{
		if (fillColor.HasValue && !CanChangeFill)
			return false;
		string updated = appearance;
		if (fillColor is uint newFill)
			updated = ReplaceRgb(updated, fill, newFill);
		if (strokeColor is uint newStroke)
			updated = ReplaceRgb(updated, stroke, newStroke);
		return PdfiumNative.FPDFAnnot_SetLypdfMarkupColors(annotation, updated, strokeColor ?? 0, fillColor ?? 0) != 0;
	}

	private static string ReplaceRgb(string value, Group oldColor, uint color) => string.Concat(
		value.AsSpan(0, oldColor.Index), (PdfContentOps.Rgb(color) + " ").AsSpan(),
		value.AsSpan(oldColor.Index + oldColor.Length));
}
