// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using static PdfViewer.PdfiumNative;

namespace PdfViewer.Annotations;

// Revu's /Rect encloses the appearance. It is neither the text baseline nor
// the centre line of the border. Reuse the parsed geometry of simple labels
// from this snapshot only. Never attach borrowed annotation objects to a page.
public static class RevuGroupFlattening
{
	// Retained annotations paint above all page content. If an underlying native
	// path is excluded by a filter, keep the affected label group editable too.
	internal static void ProtectLabels(PdfDocument doc, IReadOnlyList<ExternalPdfAnnotation> external,
		Dictionary<(int, int), FlattenPath> paths, List<FlattenItem> items, CancellationToken token)
	{
		var labels = items.Select((item, i) => (item, i))
			.Where(e => e.item.Kind == "revu" && e.item.Protection == FlattenProtection.None)
			.SelectMany(e => RevuLabelUnderlays.Members(e.item).Select(m => (e.item.Page, m.Id, e.i)))
			.ToLookup(e => e.Page);
		if (labels.Count == 0) return;
		// Locked external groups stay native, including every unlocked sibling.
		// Keep these bounds out of the vector path importer.
		var parents = external.Where(a => a.GroupParentIndex >= 0)
			.Select(a => (a.Page, a.GroupParentIndex)).ToHashSet();
		foreach (var group in external.Where(a => IsLabelUnderlay(a, parents)).GroupBy(a => a.Page))
		{
			token.ThrowIfCancellationRequested();
			if (!labels.Contains(group.Key)) continue;
			var lookup = labels[group.Key].ToDictionary(e => e.Id, e => e.i, StringComparer.Ordinal);
			var page = FPDF_LoadPageMetadata(doc.DocPtr, group.Key);
			if (page == 0) throw new IOException("Cannot verify label stacking.");
			try
			{
				var lower = new List<(int Index, FS_RECTF Bounds)>();
				foreach (var a in group)
				{
					var handle = FPDFPage_GetAnnot(page, a.Index);
					if (handle == 0) throw new IOException("Cannot verify underlying annotation.");
					try { if (FPDFAnnot_GetRect(handle, out var box) != 0) lower.Add((a.Index, box)); }
					finally { FPDFPage_CloseAnnot(handle); }
				}
				foreach (var (index, name) in doc.GetAnnotationAppearanceUsage(group.Key, page).DirectMarkups)
				{
					if (name == null) continue;
					var handle = FPDFPage_GetAnnot(page, index);
					if (handle == 0) throw new IOException("Cannot verify original label.");
					try
					{
						if (!lookup.TryGetValue(AnnotPdfReader.StringValue(handle, "NM"), out int row) ||
							FPDFAnnot_GetRect(handle, out var r) == 0) continue;
						var item = items[row];
						var required = item.Underlays.ToHashSet(StringComparer.Ordinal);
						foreach (var (slot, b) in lower)
						{
							if (slot >= index || b.right <= r.left || b.left >= r.right ||
								b.bottom >= r.top || b.top <= r.bottom) continue;
							if (!paths.TryGetValue((group.Key, slot), out var path))
							{
								item = item with { Protection = FlattenProtection.Stacking };
								break;
							}
							required.Add(path.Id);
						}
						items[row] = item with { Underlays = [.. required.Order(StringComparer.Ordinal)] };
					}
					finally { FPDFPage_CloseAnnot(handle); }
				}
			}
			finally { FPDF_ClosePage(page); }
		}
	}

	internal static bool IsLabelUnderlay(ExternalPdfAnnotation a, ISet<(int Page, int Index)> parents) =>
		!a.IsReply && (FlattenPath.IsUnderlay(a) || a.IsImageMarkup || a.Subtype == FPDF_ANNOT_STAMP ||
			(a.Subtype is FPDF_ANNOT_CIRCLE or FPDF_ANNOT_FREETEXT &&
				(a.GroupParentIndex >= 0 || parents.Contains((a.Page, a.Index)))));

	public static Dictionary<string, int> FindOriginals(PdfDocument doc, int pageIndex, nint page, AnnotSpec[] draw)
	{
		var selected = draw.Where(a => a.Type is "text" or "ellipse" && !a.HasCallout &&
			a.GroupId?.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal) == true)
			.ToDictionary(a => a.Id, a => a.GroupId, StringComparer.Ordinal);
		var result = new Dictionary<string, int>(StringComparer.Ordinal);
		if (selected.Count == 0) return result;
		// DirectMarkups excludes owned replacements, including edits just saved
		// to the private candidate. A group name alone is not provenance.
		foreach (var (index, group) in doc.GetAnnotationAppearanceUsage(pageIndex, page).DirectMarkups)
		{
			if (group == null) continue;
			var annotation = FPDFPage_GetAnnot(page, index);
			if (annotation == 0) continue;
			try
			{
				var id = AnnotPdfReader.StringValue(annotation, "NM");
				if (id != null && selected.TryGetValue(id, out var expected) && group == expected)
					result.Add(id, index);
			}
			finally { FPDFPage_CloseAnnot(annotation); }
		}
		return result;
	}

	// Whitelist a single painted path, optionally followed by one literal text
	// run. Reject clips, inherited graphics states, other operators and stale APs.
	private const string N = @"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)\s+";
	private const string Rgb = "(?:" + N + "){3}";
	private const string Matrix = "(?:" + N + "){6}";
	private static readonly Regex Label = Pattern(@"q\s+" + Matrix + @"cm\s+" + Rgb + @"rg\s+" + Rgb +
		@"RG\s+" + N + @"w\s+(?:" + N + @"){4}re\s+[Bf]\s+BT\s+" + Rgb +
		@"rg\s+/[A-Za-z0-9_.+-]+\s+" + N + @"Tf\s+" + Matrix + @"Tm\s*\((?<body>(?:\\.|[^\\()])*)\)\s*Tj\s+ET\s+Q");
	private static readonly Regex Oval = Pattern(Rgb + @"RG\s+" + N + @"w\s+" + Rgb + @"rg\s+" + N + N +
		@"m\s+(?:" + Matrix + @"c\s+){4}h\s+B");

	private static Regex Pattern(string pattern) => new(@"\A\s*" + pattern + @"\s*\z",
		RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

	internal static bool Matches(string appearance, string? text)
	{
		try
		{
			if (text == null) return Oval.IsMatch(appearance);
			if (text.Length is 0 or > 4096 || text.Any(char.IsControl)) return false;
			var match = Label.Match(appearance);
			return match.Success && RevuTextLayout.MatchesLiteral(match.Groups["body"].ValueSpan, text);
		}
		catch (RegexMatchTimeoutException) { return false; }
	}

	public static bool TryInsert(nint document, nint page, int index, AnnotSpec mark)
	{
		var annotation = FPDFPage_GetAnnot(page, index);
		if (annotation == 0) return false;
		nint frame = 0, glyphs = 0;
		try
		{
			bool label = mark.Type == "text";
			if (label && string.IsNullOrWhiteSpace(mark.Text) ||
				FPDFAnnot_GetRect(annotation, out var rect) == 0 ||
				FPDFAnnot_HasKey(annotation, "CA") != 0 || FPDFAnnot_HasKey(annotation, "BM") != 0 ||
				FPDFAnnot_HasKey(annotation, "OC") != 0 || FPDFAnnot_HasKey(annotation, "AS") != 0 ||
				ExternalMarkupColors.ReadNormalAppearance(annotation) is not { } ap ||
				!Matches(ap, label ? mark.Text : null) || FPDFAnnot_GetObjectCount(annotation) != (label ? 2 : 1))
				return false;
			frame = CopyFrame(FPDFAnnot_GetObject(annotation, 0), rect, label);
			if (frame == 0) return false;
			if (label)
			{
				glyphs = CopyText(document, FPDFAnnot_GetObject(annotation, 1), rect, mark.Text!);
				if (glyphs == 0) return false;
			}

			int first = FPDFPage_CountObjects(page);
			Insert(page, ref frame);
			if (label) Insert(page, ref glyphs);
			PdfLayers.AssignToMarkLayer(document, page, first);
			return true;
		}
		finally
		{
			if (frame != 0) FPDFPageObj_Destroy(frame);
			if (glyphs != 0) FPDFPageObj_Destroy(glyphs);
			FPDFPage_CloseAnnot(annotation);
		}
	}

	private static void Insert(nint page, ref nint obj)
	{
		// Insert takes ownership even on failure. After the first insertion
		// abort the transaction on error; falling back would double-paint.
		nint owned = obj;
		obj = 0;
		if (FPDFPage_InsertObject(page, owned) == 0) throw new IOException("Cannot insert group appearance.");
	}

	private static bool SameBounds(nint obj, FS_RECTF rect, float inset = 0) =>
		FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) != 0 &&
		Math.Abs(l + inset - rect.left) <= .02 && Math.Abs(b + inset - rect.bottom) <= .02 &&
		Math.Abs(r - inset - rect.right) <= .02 && Math.Abs(t - inset - rect.top) <= .02;

	private static bool CopyStyle(nint source, nint copy) =>
		FPDFPageObj_GetMatrix(source, out var m) != 0 && FPDFPageObj_SetMatrix(copy, ref m) != 0 &&
		FPDFPageObj_GetFillColor(source, out uint r, out uint g, out uint b, out uint a) != 0 && a == 255 &&
		FPDFPageObj_SetFillColor(copy, r, g, b, a) != 0;

	private static nint CopyText(nint doc, nint source, FS_RECTF rect, string text)
	{
		if (source == 0 || FPDFPageObj_GetType(source) != FPDF_PAGEOBJ_TEXT ||
			FPDFTextObj_GetTextRenderMode(source) != 0 || FPDFTextObj_GetFontSize(source, out float size) == 0 ||
			!(size > 0 && float.IsFinite(size)) ||
			FPDFPageObj_GetBounds(source, out var l, out var b, out var r, out var t) == 0 ||
			l < rect.left || b < rect.bottom || r > rect.right || t > rect.top || l >= r || b >= t) return 0;
		var font = FPDFTextObj_GetFont(source);
		if (font == 0) return 0;
		var copy = FPDFPageObj_CreateTextObj(doc, font, size);
		if (copy == 0) return 0;
		if (FPDFText_SetText(copy, text) != 0 && CopyStyle(source, copy) &&
			SameBounds(copy, new FS_RECTF { left = l, bottom = b, right = r, top = t })) return copy;
		FPDFPageObj_Destroy(copy);
		return 0;
	}

	private static nint CopyFrame(nint source, FS_RECTF rect, bool label)
	{
		// PDFium's path bounds conservatively expand by a full stroke width.
		// Revu insets the rectangle by half a stroke and the oval by a full one.
		int count = label ? 5 : 13;
		if (source == 0 || FPDFPageObj_GetType(source) != FPDF_PAGEOBJ_PATH ||
			FPDFPath_CountSegments(source) != count || FPDFPath_GetDrawMode(source, out int fill, out int stroke) == 0 ||
			fill != FPDF_FILLMODE_Winding || FPDFPageObj_GetStrokeWidth(source, out float width) == 0 ||
			!SameBounds(source, rect, label && stroke != 0 ? width / 2 : 0)) return 0;
		Span<(float x, float y)> p = stackalloc (float, float)[count];
		for (int i = 0; i < count; i++)
		{
			var seg = FPDFPath_GetPathSegment(source, i);
			int type = i == 0 ? FPDF_SEGMENT_MOVETO : label ? FPDF_SEGMENT_LINETO : FPDF_SEGMENT_BEZIERTO;
			if (seg == 0 || FPDFPathSegment_GetType(seg) != type ||
				FPDFPathSegment_GetPoint(seg, out p[i].x, out p[i].y) == 0) return 0;
		}
		var copy = FPDFPageObj_CreateNewPath(p[0].x, p[0].y);
		if (copy == 0) return 0;
		bool ok = true;
		for (int i = 1; i < count; i += label ? 1 : 3)
			ok &= label ? FPDFPath_LineTo(copy, p[i].x, p[i].y) != 0 :
				FPDFPath_BezierTo(copy, p[i].x, p[i].y, p[i+1].x, p[i+1].y, p[i+2].x, p[i+2].y) != 0;
		if (ok && FPDFPath_Close(copy) != 0 && FPDFPath_SetDrawMode(copy, fill, stroke != 0) != 0 &&
			CopyStyle(source, copy) && (stroke == 0 ||
			FPDFPageObj_GetStrokeColor(source, out uint r, out uint g, out uint b, out uint a) != 0 && a == 255 &&
			FPDFPageObj_SetStrokeColor(copy, r, g, b, a) != 0 && FPDFPageObj_SetStrokeWidth(copy, width) != 0))
			return copy;
		FPDFPageObj_Destroy(copy);
		return 0;
	}
}
