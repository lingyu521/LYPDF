// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using static PdfViewer.PdfiumNative;

namespace PdfViewer.Annotations;

// A placement hint for the private flatten candidate only. Never import the
// source glyphs: even a correctly placed Revu run can have an empty subset.
public static class RevuCalloutBaseline
{
	private const string Num = @"-?[0-9]+(?:\.[0-9]+)?";
	private const string Font = @"/[A-Za-z0-9_.+-]+\s+";
	private static Regex Pattern(string expression) => new(expression,
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(80));

	private static readonly Regex Header = Pattern(
		@"\A\s*q\s+(?<turn>1 0 0 1|0 1 -1 0|-1 0 0 -1|0 -1 1 0) 0 0 cm\s+" +
		@"(?:(?:[-.0-9]+|rg|RG|w|m|l|S)\s+)*S\s+(?<stroke>" + Num + @")\s+w\s+" +
		@"(?<left>" + Num + @")\s+(?<bottom>" + Num + @")\s+(?<width>" + Num + @")\s+(?<height>" + Num + @")\s+re\s+B\s+BT\s+" +
		@"(?:[-.0-9]+\s+){3}rg\s+" + Font + @"(?<size>" + Num + @")\s+Tf\s+");
	private static readonly Regex Line = Pattern(
		@"1 0 0 1 " + Num + @" (?<y>" + Num + @")\s+Tm\s*\((?<body>(?:\\.|[^\\()])*)\)\s*Tj\s+");
	private static readonly Regex End = Pattern(@"(?:" + Font + Num + @"\s+Tf\s+)?ET\s+Q\s*\z");

	public static double Offset(PdfDocument doc, int pageIndex, nint page, AnnotSpec spec,
		IReadOnlyList<int> starts, double generatedBaseline, IReadOnlyList<List<PdfPoint>> glyphs)
	{
		if (Read(doc, pageIndex, page, spec, starts) is not double first) return 0;
		return Fit(spec, first - generatedBaseline, glyphs);
	}

	// A substitute font can have taller ink. Keep the computed layout if moving
	// the glyphs to the original baseline would cross the inside of either rule.
	internal static double Fit(AnnotSpec spec, double dy, IReadOnlyList<List<PdfPoint>> glyphs)
	{
		if (!double.IsFinite(dy) || Near(dy, 0) || Math.Abs(dy) > spec.FontSize / 3) return 0;
		double inset = spec.Thickness / 2, bottom = TextAnnotationGeometry.FrameHeight(spec) - inset;
		foreach (var poly in glyphs)
			foreach (var p in poly)
				if (!(p.Y + dy >= inset && p.Y + dy <= bottom)) return 0;
		return dy;
	}

	private static double? Read(PdfDocument doc, int pageIndex, nint page, AnnotSpec spec, IReadOnlyList<int> starts)
	{
		if (!spec.HasCallout || spec.SourceSlot < 0 || spec.AmbiguousSourceId ||
			!doc.GetAnnotationAppearanceUsage(pageIndex, page).SharedShapes.ContainsKey(spec.SourceSlot)) return null;
		var annotation = FPDFPage_GetAnnot(page, spec.SourceSlot);
		if (annotation == 0) return null;
		try
		{
			if (!BluebeamCalloutInterop.IsCandidate(annotation) || FPDFAnnot_HasKey(annotation, "PV_Spec") != 0 ||
				AnnotPdfReader.StringValue(annotation, "NM", 512) != spec.Id ||
				ExternalMarkupColors.ReadNormalAppearance(annotation) is not { } ap) return null;
			return Parse(spec, doc.GetMediaBox(pageIndex).Height, starts, ap);
		}
		finally { FPDFPage_CloseAnnot(annotation); }
	}

	private static double Number(Match m, string key) =>
		double.Parse(m.Groups[key].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture);
	private static bool Near(double a, double b) => Math.Abs(a - b) <= .02;

	internal static double? Parse(AnnotSpec spec, double pageHeight, IReadOnlyList<int> starts, string ap)
	{
		if (!spec.WrapText || !spec.TextFrame || spec.TextVerticalAlignment != 0 || spec.Pts.Count < 2 ||
			spec.Text is not { Length: > 0 and <= 8192 } text || starts.Count == 0 || starts[0] != 0 ||
			spec.FontSize is not (> 0 and <= 288) || ap.Length > 16384) return null;
		try
		{
			var head = Header.Match(ap);
			if (!head.Success || !Near(Number(head, "size"), spec.FontSize)) return null;
			// Undo the appearance's quarter-turn in PDF space. Its stroked rectangle
			// is inset half a pen width from the outer /Rect minus /RD frame.
			double x = spec.Pts[0].X, y = pageHeight - spec.Pts[0].Y;
			var (turn, left, top) = head.Groups["turn"].Value switch
			{
				"0 1 -1 0" => (-90, y, -x),
				"-1 0 0 -1" => (-180, -x, -y),
				"0 -1 1 0" => (-270, -y, x),
				_ => (0, x, y)
			};
			double stroke = Number(head, "stroke"), height = Number(head, "height");
			if (spec.Rotation != turn || !Near(stroke, spec.Thickness) ||
				!Near(Number(head, "left") - stroke / 2, left) ||
				!Near(Number(head, "bottom") + height + stroke / 2, top) ||
				!Near(Number(head, "width") + stroke, TextAnnotationGeometry.FrameWidth(spec)) ||
				!Near(height + stroke, TextAnnotationGeometry.FrameHeight(spec))) return null;

			int pos = head.Length;
			double first = 0, advance = spec.FontSize * spec.TextWrapLineScale;
			for (int i = 0; i < starts.Count; i++)
			{
				int start = starts[i], end = i + 1 < starts.Count ? starts[i + 1] : text.Length;
				// A paragraph break at the end produces an empty layout line, but no Tj.
				if (i == starts.Count - 1 && start == text.Length && text[^1] == '\n') break;
				var line = Line.Match(ap, pos);
				if (!line.Success || line.Index != pos || start < 0 || end <= start || end > text.Length) return null;
				if (text[end - 1] == '\n') end--;
				if (!RevuTextLayout.MatchesLiteral(line.Groups["body"].ValueSpan, text[start..end])) return null;
				double baseline = top - Number(line, "y");
				if (i == 0) first = baseline;
				if (!Near(baseline, first + i * advance) || baseline <= 0 || baseline >= height + stroke) return null;
				pos += line.Length;
			}
			var tail = End.Match(ap, pos);
			return tail.Success && tail.Index == pos ? first : null;
		}
		catch (RegexMatchTimeoutException) { return null; }
	}
}
