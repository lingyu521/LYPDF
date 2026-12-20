// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using static PdfViewer.PdfiumNative;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;

namespace PdfViewer.Annotations;

// A native annotation can only move below a later label if BOTH are flattened.
// Admit two bounded vector appearances without adopting them for normal editing.
public sealed class FlattenPath
{
	public int Page { get; }
	internal int Slot { get; }
	public bool Precedes(AnnotSpec mark) => Slot < mark.SourceSlot;
	public string Id { get; }
	internal string Kind { get; }
	internal string Author { get; }
	internal string Fingerprint { get; }
	private readonly string _appearance;
	private readonly FS_MATRIX _placement;
	private readonly float _opacity;

	internal FlattenPath(int page, int slot, string id, string kind, string author, string fingerprint,
		string appearance, FS_MATRIX placement, float opacity)
	{
		(Page, Slot, Id, Kind, Author, Fingerprint) = (page, slot, id, kind, author, fingerprint);
		(_appearance, _placement, _opacity) = (appearance, placement, opacity);
	}

	private const string N = @"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)\s+";
	private const string Point = N + N;
	private const string Stroke = N + N + N + @"RG\s+" + N + @"w\s+";
	private const string Circle = Point + @"m\s+(?:(?:" + N + @"){6}c\s+){4}h\s+s";
	private static readonly Regex Line = Pattern(Stroke + @"\[\s+(?:" + N + @")+\]\s+0\s+d\s+" +
		Point + @"m\s+" + Point + @"l\s+S\s+\[\s+\]\s+0\s+d\s+" + Circle + @"\s+" + Circle);
	private static readonly Regex Rectangle = Pattern(@"/BBGS\s+gs\s+" + Stroke + N + N + N + @"rg\s+(?:" + N + @"){4}re\s+B");
	private static readonly Regex Polygon = Pattern(@"/BBGS\s+gs\s+" + Stroke + N + N + N + @"rg\s+" +
		Point + @"m\s+(?:" + Point + @"l\s+){2,}b");

	private static Regex Pattern(string s) => new(@"\A" + s + @"\z", RegexOptions.CultureInvariant |
		RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

	// A cloud's /Rect includes padding around the scallops. Its rectangle alone
	// is not evidence that a label would be obscured by a solid polygon.
	internal static bool IsUnderlay(ExternalPdfAnnotation a) => !a.IsReply &&
		(a.Subtype == FPDF_ANNOT_LINE ||
		 a.Subtype == FPDF_ANNOT_POLYGON && a.LineStyle == PdfMarkupLineStyle.Solid && a.FillColor.HasValue);

	// A retained line dimension can cover the rim of an oval. Its annotation
	// and measurement data must stay intact, even when it has a simple path.
	internal static bool Candidate(ExternalPdfAnnotation a) => IsUnderlay(a) &&
		(a.Subtype != FPDF_ANNOT_LINE || a.LineStyle == PdfMarkupLineStyle.Dashed) && a.Flags == 4 &&
		a.GroupParentIndex < 0 && !a.IsStyledLine && a.Contents.Length == 0;

	internal static Dictionary<(int, int), FlattenPath> Inspect(PdfDocument doc,
		IReadOnlyDictionary<int, List<AnnotSpec>> managed, IReadOnlyList<ExternalPdfAnnotation> external,
		CancellationToken token, Dictionary<(int Page, string Id), FlattenPath>? originals)
	{
		Dictionary<(int, int), FlattenPath> paths = [];
		var candidates = external.Where(Candidate).ToLookup(a => a.Page);
		// Only the commit path may use managed appearances, from the freshly re-read
		// private snapshot. A pending edit has already replaced its original appearance.
		var fills = originals == null ? [] : managed.Where(pair => pair.Value.Any(IsFill)).Select(pair => pair.Key).ToArray();
		const int maxSnapshot = 128 * 1024 * 1024;
		if ((candidates.Count == 0 && fills.Length == 0) || doc.OriginalByteLength > maxSnapshot) return paths;
		static bool IsFill(AnnotSpec s) => s.SourceSlot >= 0 && !s.AmbiguousSourceId && !s.Locked &&
			s.Type is "rect" or "polygon" && s.Measurement == null && s.GroupId == null && s.HasFillContent;
		// FPDFAnnot_GetObject ignores the appearance matrix. Use the existing bounded
		// snapshot reader to verify the actual BBox, matrix and ExtGState as well.
		try
		{
			token.ThrowIfCancellationRequested();
			using var stream = new PdfSnapshotStream();
			if (!PdfiumSave.SaveTo(doc.DocPtr, stream).ok || stream.Length > maxSnapshot) return paths;
			var reader = new Reader(stream.Finish());
			var pages = reader.PageSequence(doc.PageCount, token);
			foreach (int pageIndex in candidates.Select(g => g.Key).Union(fills))
			{
				token.ThrowIfCancellationRequested();
				var group = candidates[pageIndex];
				var (number, generation) = pages[pageIndex];
				var dictionary = reader.Dictionary(new(number, generation));
				if (!dictionary.TryGetValue("Annots", out var array)) continue;
				var refs = reader.ArrayItems(array).ToArray();
				var page = FPDF_LoadPageMetadata(doc.DocPtr, pageIndex);
				if (page == 0) continue;
				try
				{
					if (refs.Length != FPDFPage_GetAnnotCount(page)) continue;
					if (originals != null && managed.TryGetValue(pageIndex, out var specs))
					{
						var direct = doc.GetAnnotationAppearanceUsage(pageIndex, page).DirectMarkups;
						foreach (var spec in specs.Where(IsFill))
						{
							token.ThrowIfCancellationRequested();
							int slot = spec.SourceSlot;
							if (!direct.ContainsKey(slot) || slot >= refs.Length) continue;
							var handle = FPDFPage_GetAnnot(page, slot);
							if (handle == 0) continue;
							try
							{
								if (AnnotPdfReader.StringValue(handle, "NM") != spec.Id) continue;
								if (Read(reader, refs[slot], handle, spec.Id, pageIndex, slot, "", true) is { } path)
									originals.Add((pageIndex, spec.Id), path);
							}
							catch (Exception ex) when (Unsupported(ex)) { /* Use the normal managed writer. */ }
							finally { FPDFPage_CloseAnnot(handle); }
						}
					}
					if (!group.Any()) continue;
					var excluded = new HashSet<int>();
					var names = new HashSet<string>(StringComparer.Ordinal);
					var duplicates = (managed.GetValueOrDefault(pageIndex) ?? []).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
					for (int i = 0; i < refs.Length; ++i)
					{
						if ((i & 255) == 0) token.ThrowIfCancellationRequested();
						var a = FPDFPage_GetAnnot(page, i);
						if (a == 0) { excluded.UnionWith(group.Select(x => x.Index)); break; }
						try
						{
							string id = AnnotPdfReader.StringValue(a, "NM");
							if (!names.Add(id)) duplicates.Add(id);
							if (FPDFAnnot_HasKey(a, "IRT") == 0) continue;
							var parent = FPDFAnnot_GetLinkedAnnot(a, "IRT");
							if (parent == 0) continue;
							try { excluded.Add(FPDFPage_GetAnnotIndex(page, parent)); }
							finally { FPDFPage_CloseAnnot(parent); }
						}
						finally { FPDFPage_CloseAnnot(a); }
					}
					foreach (var candidate in group)
					{
						if (excluded.Contains(candidate.Index)) continue;
						var a = FPDFPage_GetAnnot(page, candidate.Index);
						if (a == 0) continue;
						try
						{
							var id = AnnotPdfReader.StringValue(a, "NM");
							if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl) || duplicates.Contains(id)) continue;
							if (Read(reader, refs[candidate.Index], a, id, pageIndex, candidate.Index,
								AnnotationFlattenPlan.Author(candidate.Author), false) is { } path)
								paths.Add((path.Page, path.Slot), path);
						}
						catch (Exception ex) when (Unsupported(ex)) { /* Keep the external object editable. */ }
						finally { FPDFPage_CloseAnnot(a); }
					}
				}
				finally { FPDF_ClosePage(page); }
			}
		}
		catch (Exception ex) when (Unsupported(ex)) { paths.Clear(); originals?.Clear(); }
		return paths;
	}

	private static bool Unsupported(Exception ex) => ex is IOException or RegexMatchTimeoutException or FormatException or OverflowException;

	private static string? Digest(nint a)
	{
		var buffer = new byte[64];
		return FPDFAnnot_GetLypdfAppearanceDigest(a, buffer, 64) != 0 ? Convert.ToHexString(buffer) : null;
	}

	private static FlattenPath? Read(Reader reader, string reference, nint a, string id, int page, int slot,
		string author, bool managed)
	{
		if (AnnotPdfReader.HasOwnedMetadata(a) || FPDFAnnot_GetRect(a, out var rect) == 0 ||
			ExternalMarkupColors.ReadNormalAppearance(a) is not { } ap || Digest(a) is not { } digest) return null;
		var mark = Reader.ParseDictionary(reader.Resolve(reference));
		if ((!managed && mark.ContainsKey("Popup")) || mark.Keys.Any(k => k is "IRT" or "RT" or "GroupNesting" or "Measure" or "OC" or "AS" or "BM"
			or "CA" or "ca" or "BE" or "Curves" or "IT" or "ITEx" or "PatternName" or "RC" or "A" or "AA" or "Rotate")) return null;
		var normal = Dict(mark, "AP");
		if (normal.Count != 1 || ap.Any(c => c >= 127 || c < 32 && c is not ('\t' or '\n' or '\r' or '\f'))) return null;
		var form = Dict(normal, "N");
		if (form.GetValueOrDefault("Subtype") != "/Form" || form.ContainsKey("Group") || form.ContainsKey("OC") ||
			!TryPlacement(Numbers(form, "BBox"), Numbers(form, "Matrix"), rect, out var placement)) return null;
		int subtype = FPDFAnnot_GetSubtype(a);
		bool line = subtype == FPDF_ANNOT_LINE;
		bool rectangle = managed && subtype == FPDF_ANNOT_SQUARE;
		if (!line && !rectangle && subtype != FPDF_ANNOT_POLYGON) return null;
		float opacity = 1;
		if (line)
		{
			if (SharedMarkupFields.ReadLineEndings(a) is not [PdfMarkupLineEnding.Circle, PdfMarkupLineEnding.Circle])
				return null;
		}
		else
		{
			var state = Dict(Dict(Dict(form, "Resources"), "ExtGState"), "BBGS");
			if (state.Keys.Any(k => k is not ("Type" or "CA" or "ca")) || Value(state, "CA") != 1) return null;
			opacity = Value(state, "ca");
			if (!(opacity > 0 && opacity <= 1)) return null;
		}
		ap = Normalize(ap);
		if (!ValidAppearance(ap, line, rect, rectangle)) return null;
		return new(page, slot, id, line ? "path:line" : rectangle ? "path:rect" : "path:polygon",
			author, digest, ap, placement, opacity);

		Dictionary<string,string> Dict(Dictionary<string,string> source, string key) =>
			Reader.ParseDictionary(reader.Resolve(source.GetValueOrDefault(key) ?? throw new IOException()));
		float[] Numbers(Dictionary<string,string> source, string key) =>
			reader.ArrayItems(source.GetValueOrDefault(key) ?? "[]").Take(7).Select(Parse).ToArray();
		float Value(Dictionary<string,string> state, string key) => Parse(reader.Resolve(state.GetValueOrDefault(key) ?? ""));
	}

	internal static bool TryPlacement(float[] box, float[] matrix, FS_RECTF rect, out FS_MATRIX placement)
	{
		placement = default;
		if (box.Length != 4 || matrix.Length != 6 || !box.All(float.IsFinite) || !matrix.All(float.IsFinite) ||
			!(float.IsFinite(rect.left) && float.IsFinite(rect.bottom) && float.IsFinite(rect.right) && float.IsFinite(rect.top)) ||
			!(box[0] < box[2] && box[1] < box[3]) ||
			Math.Abs(box[0]-rect.left) > .001 || Math.Abs(box[1]-rect.bottom) > .001 ||
			Math.Abs(box[2]-rect.right) > .001 || Math.Abs(box[3]-rect.top) > .001 ||
			matrix[0] is not (1 or -1) || matrix[3] != matrix[0] || matrix[1] != 0 || matrix[2] != 0) return false;
		// Mapping the transformed BBox onto /Rect cancels the form's translation.
		placement.a = placement.d = matrix[0];
		if (matrix[0] < 0) { placement.e = rect.left + rect.right; placement.f = rect.bottom + rect.top; }
		return true;
	}

	private static float Parse(string token) => float.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);

	internal static string Normalize(string text) =>
		string.Join(' ', text.Replace("[", " [ ").Replace("]", " ] ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

	internal static bool ValidAppearance(string text, bool line, FS_RECTF rect, bool rectangle = false)
	{
		if (text.Length > 16384 || !(line ? Line : rectangle ? Rectangle : Polygon).IsMatch(text)) return false;
		var words = text.Split(' ');
		if (words.Length > 1600) return false;
		var width = Parse(words[line ? 4 : 6]);
		if (!(width > 0 && width <= 1000)) return false;
		if (line)
		{
			int end = Array.IndexOf(words, "]");
			if (end - 7 is < 2 or > 16 || (end - 7) % 2 != 0 ||
				words[7..end].Any(w => Parse(w) is <= 0 or > 100000)) return false;
		}
		for (int i = 0; i < words.Length; i++)
		{
			if (words[i] is "RG" or "rg")
			{
				for (int j = i-3; j < i; j++) if (Parse(words[j]) is < 0 or > 1) return false;
			}
			if (words[i] == "re")
			{
				float x = Parse(words[i-4]), y = Parse(words[i-3]), w = Parse(words[i-2]), h = Parse(words[i-1]);
				if (!(w > 0 && h > 0 && x >= rect.left + width/2 && y >= rect.bottom + width/2 &&
					x+w <= rect.right - width/2 && y+h <= rect.top - width/2)) return false;
			}
			if (words[i] is not ("m" or "l" or "c")) continue;
			for (int j = i - (words[i] == "c" ? 6 : 2); j < i; j += 2)
			{
				float x = Parse(words[j]), y = Parse(words[j+1]);
				if (!(x >= rect.left + width/2 && x <= rect.right - width/2 &&
					y >= rect.bottom + width/2 && y <= rect.top - width/2)) return false;
			}
		}
		return true;
	}

	// Rebuild only the paths recognized above. No input PDF instructions or
	// borrowed handles are attached to the output document.
	public void Insert(nint document, nint page)
	{
		var words = _appearance.Split(' ');
		bool line = Kind == "path:line";
		int offset = line ? 0 : 2;
		float width = Number(offset+4);
		int end = line ? Array.IndexOf(words, "]") : -1;
		var dash = line ? words[7..end].Select(Parse).ToArray() : [];
		int first = FPDFPage_CountObjects(page);
		nint path = 0;
		try
		{
			for (int i = 0; i < words.Length; i++)
			{
				switch (words[i])
				{
					case "re":
						path = FPDFPageObj_CreateNewRect(Number(i-4), Number(i-3), Number(i-2), Number(i-1));
						if (path == 0) throw Failed();
						break;
					case "m":
						path = FPDFPageObj_CreateNewPath(Number(i-2), Number(i-1));
						if (path == 0) throw Failed();
						break;
					case "l": Check(FPDFPath_LineTo(path, Number(i-2), Number(i-1))); break;
					case "c": Check(FPDFPath_BezierTo(path, Number(i-6), Number(i-5), Number(i-4), Number(i-3), Number(i-2), Number(i-1))); break;
					case "B": case "b": case "s": case "S":
						if (words[i] is "b" or "s") Check(FPDFPath_Close(path));
						if (words[i] == "S") Check(FPDFPageObj_SetDashArray(path, dash, (nuint)dash.Length, 0));
						Check(FPDFPath_SetDrawMode(path, line ? 0 : FPDF_FILLMODE_Winding, true));
						Check(FPDFPageObj_SetStrokeWidth(path, width));
						Check(FPDFPageObj_SetStrokeColor(path, Color(offset), Color(offset+1), Color(offset+2), 255));
						if (!line) Check(FPDFPageObj_SetFillColor(path, Color(8), Color(9), Color(10), Byte(_opacity)));
						var matrix = _placement;
						Check(FPDFPageObj_SetMatrix(path, ref matrix));
						var owned = path;
						path = 0;
						Check(FPDFPage_InsertObject(page, owned));
						break;
				}
			}
			PdfLayers.AssignToMarkLayer(document, page, first);
		}
		finally { if (path != 0) FPDFPageObj_Destroy(path); }
		float Number(int i) => Parse(words[i]);
		uint Color(int i) => Byte(Number(i));
		static uint Byte(float value) => (uint)Math.Round(value * 255);
		static void Check(int success) { if (success == 0) throw Failed(); }
	}

	private static IOException Failed() => new("Cannot safely flatten the original vector appearance.");

	public static void RemoveDrawn(PdfDocument doc, int index, FlattenPath[] paths)
	{
		if (paths.Any(p => p.Page != index || p.Kind is not ("path:line" or "path:polygon"))) throw Failed();
		var expected = paths.ToDictionary(p => p.Id, StringComparer.Ordinal);
		var page = FPDF_LoadPageMetadata(doc.DocPtr, index);
		if (page == 0) throw Failed();
		try
		{
			for (int i = FPDFPage_GetAnnotCount(page) - 1; i >= 0 && expected.Count > 0; --i)
			{
				var a = FPDFPage_GetAnnot(page, i);
				if (a == 0) throw Failed();
				try
				{
					if (!expected.Remove(AnnotPdfReader.StringValue(a, "NM"), out var path)) continue;
					if (FPDFAnnot_GetFlags(a) != 4 || Digest(a) != path.Fingerprint) throw Failed();
				}
				finally { FPDFPage_CloseAnnot(a); }
				if (FPDFPage_RemoveAnnot(page, i) == 0) throw Failed();
			}
			if (expected.Count != 0) throw Failed();
		}
		finally { FPDF_ClosePage(page); }
		doc.InvalidatePageHandle();
	}
}
