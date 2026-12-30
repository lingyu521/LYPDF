// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Dict = System.Collections.Generic.Dictionary<string, string>;
using Native = PdfViewer.PdfiumNative;

namespace PdfViewer;

public sealed partial class WatermarkReview
{
	private readonly record struct TextBlockSpan(int Start, int End, int First, int Count, bool Artifact = false);
	private sealed record TextBlockProof(TextBlockSpan Span, string Font, Native.FS_RECTF? Clip);
	private sealed class TextScanLimit : Exception { }

	// A page is the unit of native validation. Keep all show ordinals, including body
	// text, so a split or missing object cannot silently shift another block's range.
	private List<Candidate> ExtraTexts(int page, string text, Dict resources, ScanTextReader scans, bool manual,
		CancellationToken token, out string? issue)
	{
		token.ThrowIfCancellationRequested();
		issue = null;
		if (!text.Contains("BT", StringComparison.Ordinal) ||
			!(text.Contains("Tj", StringComparison.Ordinal) || text.Contains("TJ", StringComparison.Ordinal) ||
				text.Contains('\'') || text.Contains('"'))) return [];
		if (text.Length > 524288) { issue = "limit"; return []; }
		issue = "unsupported";
		try
		{
			var blocks = new List<TextBlockSpan>();
			string? skipped = null;
			int shows = LocateTextBlocks(text, blocks, token, ref skipped);
			if (shows < 0) return [];
			if (blocks.Count == 0) { issue = skipped; return []; }
			var fonts = Child(resources, "Font");
			if (fonts.Count == 0) return [];
			var states = Child(resources, "ExtGState");
			var proofs = new List<TextBlockProof>();
			foreach (var block in blocks)
			{
				token.ThrowIfCancellationRequested();
				if (block.Count > 8 || block.End - block.Start > 16384)
				{
					skipped = "limit";
					continue;
				}
				var proof = ProveTextBlock(text, block, fonts, states);
				if (proof != null) proofs.Add(proof);
				else skipped ??= "mixed";
			}
			if (proofs.Count == 0) { issue = skipped; return []; }

			nint nativePage = scans.Document.OpenPage(page);
			if (nativePage == 0) return [];
			try
			{
				int objects = Native.FPDFPage_CountObjects(nativePage);
				if (objects > 2048) throw new TextScanLimit();
				if (objects < shows) return [];
				var handles = new nint[shows];
				// Resolve each image once, including its order relative to the text.
				// Text behind a scan is not a removable visible watermark.
				var images = new List<(int Before, MarkBox Bounds)>();
				int index = 0;
				for (int i = 0; i < objects; i++)
				{
					if ((i & 63) == 0) token.ThrowIfCancellationRequested();
					nint obj = Native.FPDFPage_GetObject(nativePage, i);
					if (obj == 0) return [];
					switch (Native.FPDFPageObj_GetType(obj))
					{
						case Native.FPDF_PAGEOBJ_TEXT:
							if (index == shows) return [];
							handles[index++] = obj;
							break;
						case Native.FPDF_PAGEOBJ_IMAGE when index > 0:
							if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0) return [];
							var box = Box(page, Matrix3x2.Identity, l, b, r, t);
							if (!box.Valid) return [];
							images.Add((index, box));
							break;
					}
				}
				if (index != shows) return [];
				var decoded = ReadBlockText(nativePage, handles, proofs, token);
				if (decoded == null) return [];
				// PDFium can suppress the second copy of coincident text in the
				// text page. Reject both copies even if only one decoded.
				var boxes = new Dictionary<(float, float, float, float), nint>();
				foreach (nint obj in handles)
				{
					if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0) return [];
					var rect = (l, b, r, t);
					if (boxes.TryAdd(rect, obj)) continue;
					decoded.Remove(boxes[rect]);
					decoded.Remove(obj);
				}
				var found = new List<Candidate>();
				foreach (var proof in proofs)
				{
					token.ThrowIfCancellationRequested();
					var hit = TextCandidate(page, text, proof, handles, decoded, manual, ref skipped);
					if (hit == null) continue;
					if (images.Exists(img => img.Before >= proof.Span.First + proof.Span.Count &&
						img.Bounds.Intersection(hit.Entry.Item.Bounds) > 0))
					{
						skipped ??= "mixed";
						continue;
					}
					found.Add(hit);
				}
				SeparateTextPositions(found, token, ref skipped);
				issue = skipped;
				return found;
			}
			finally { Native.FPDF_ClosePage(nativePage); }
		}
		catch (TextScanLimit) { issue = "limit"; return []; }
		catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or
			OverflowException or FormatException or RegexMatchTimeoutException) { return []; }
	}

	private static int LocateTextBlocks(string text, List<TextBlockSpan> blocks, CancellationToken token, ref string? skipped)
	{
		var op = new Operators(text);
		int steps = 0, depth = 0, marked = 0, shows = 0, start = -1, first = 0, compatibility = 0;
		bool inText = false, path = false, clean = true;
		int tagDepth = -1, tagStart = -1, tagFirst = 0;
		// Some exporters add an outer save/restore around many independent
		// invocations. Keep its children only if it is a pure container. Any
		// direct state change or paint invalidates the tentative partition.
		var scopes = new (int Start, int First, int From, bool Container, int Marks, int Compatibility)[33];
		TextBlockSpan? tail = null;
		while (op.Next())
		{
			if ((++steps & 127) == 0) token.ThrowIfCancellationRequested();
			if (steps > 32768) throw new TextScanLimit();
			if (tail.HasValue) { skipped ??= "mixed"; tail = null; }
			if (depth > 0 && op.Op is not ("q" or "Q" or "BMC" or "BDC" or "EMC"))
				scopes[depth].Container = false;
			switch (op.Op)
			{
				case "q":
					if (inText || path || op.Count != 0) return -1;
					if (++depth > 32) throw new TextScanLimit();
					bool eligible = marked == 0 && clean && compatibility == 0 && (depth == 1 || scopes[depth - 1].Start >= 0);
					scopes[depth] = (eligible ? op.Start : -1, shows, blocks.Count, true, marked, compatibility);
					break;
				case "Q":
					if (inText || path || op.Count != 0 || depth == 0) return -1;
					var scope = scopes[depth--];
					if (scope.Marks != marked || scope.Compatibility != compatibility) return -1;
					if (!scope.Container && scope.Start >= 0 && shows > scope.First)
					{
						blocks.RemoveRange(scope.From, blocks.Count - scope.From);
						if (marked == 0) blocks.Add(new(scope.Start, op.End, scope.First, shows - scope.First));
					}
					break;
				case "BT":
					if (inText || path || op.Count != 0) return -1;
					if (depth == 0 && marked == 0 && clean && compatibility == 0) { start = op.Start; first = shows; }
					inText = true;
					break;
				case "ET":
					if (!inText || op.Count != 0) return -1;
					inText = false;
					if (depth == 0 && marked == 0)
					{
						// Bare BT/ET can leak text state. Only a final one may be removed.
						if (start >= 0 && shows > first)
							tail = new(start, op.End, first, shows - first);
						start = -1;
					}
					break;
				case "Tj": case "TJ": case "'": case "\"":
					if (!inText) return -1;
					if (++shows > 512) throw new TextScanLimit();
					if (!clean || marked > 0 && tagDepth < 0) skipped ??= "unsupported";
					break;
				case "BMC": case "BDC":
					if (marked == 0 && !inText && !path && clean && compatibility == 0 && (depth == 0 || scopes[depth].Start >= 0) &&
						op.Op == "BDC" && op.Count == 2 && op.Arg(0) == "/Artifact" &&
						op.Arg(1) is { Length: <= 256 } props && props.StartsWith("<<", StringComparison.Ordinal))
					{
						var tag = PdfPageInheritance.SnapshotReader.ParseDictionary(props);
						if (tag.GetValueOrDefault("Subtype") == "/Watermark" &&
							(tag.Count == 1 || tag.Count == 2 && tag.GetValueOrDefault("Type") == "/Pagination"))
						{
							tagDepth = depth;
							tagStart = op.Start;
							tagFirst = shows;
						}
					}
					if (++marked > 32) throw new TextScanLimit();
					break;
				case "EMC":
					if (--marked < 0) return -1;
					if (marked == 0 && tagDepth >= 0)
					{
						if (depth != tagDepth || inText || path || op.Count != 0) return -1;
						if (shows > tagFirst) blocks.Add(new(tagStart, op.End, tagFirst, shows - tagFirst, true));
						tagDepth = -1;
					}
					break;
				case "BX": case "EX":
					// Unknown compatibility commands may be ignored by the renderer.
					// Count real text shows but never offer their enclosing block.
					if (inText || path || op.Count != 0) return -1;
					compatibility += op.Op == "BX" ? 1 : -1;
					if (compatibility < 0) return -1;
					if (compatibility > 32) throw new TextScanLimit();
					skipped = "unsupported";
					break;
				case "m": case "l": case "re": case "h": case "c": case "v": case "y":
					if (inText) return -1;
					path = true;
					break;
				case "W": case "W*":
					if (!path) return -1;
					if (depth == 0) clean = false;
					break;
				case "S": case "s": case "n": case "f": case "F": case "f*":
				case "B": case "B*": case "b": case "b*":
					if (inText) return -1;
					path = false;
					break;
				case "cm":
					if (depth == 0 && !(op.Count == 6 && op.N(0) == 1 && op.N(1) == 0 && op.N(2) == 0 &&
						op.N(3) == 1 && op.N(4) == 0 && op.N(5) == 0)) clean = false;
					break;
				case "gs": case "Tr": case "cs": case "sc": case "scn":
					if (depth == 0) clean = false;
					break;
				case "Tf": case "Tm": case "T*": case "Tc": case "Tw": case "Tz": case "Ts":
				case "Td": case "TD": case "TL": case "Do": case "sh": case "g": case "G":
				case "rg": case "RG": case "k": case "K": case "CS": case "SC": case "SCN":
				case "w": case "J": case "j": case "M": case "d": case "i": case "ri": break;
				default: if (compatibility == 0) return -1; break;
			}
		}
		if (depth != 0 || marked != 0 || compatibility != 0 || inText || path) return -1;
		if (tail.HasValue) blocks.Add(tail.Value);
		return shows;
	}

	private TextBlockProof? ProveTextBlock(string text, TextBlockSpan span, Dict fonts, Dict states)
	{
		var op = new Operators(text[span.Start..span.End]);
		// A tag authorizes no additional drawing. Its entire payload must be a
		// single balanced save/restore with exactly the same text-only grammar.
		if (span.Artifact && (!op.Next() || op.Op != "BDC" || !op.Next() || op.Op != "q" || op.Count != 0))
			return null;
		bool inside = false, transformed = false, closedPaint = false;
		int depth = span.Artifact ? 1 : 0, paint = 0, steps = 0;
		string? font = null, family = null;
		Native.FS_RECTF? clip = null;
		while (op.Next())
		{
			if (++steps > 128) throw new TextScanLimit();
			if (span.Artifact && depth == 0)
			{
				if (op.Op != "EMC" || op.End != span.End - span.Start) return null;
				break;
			}
			switch (op.Op)
			{
				// Do not merge independently saved siblings into a multiline
				// label when an enclosing state made them unsafe to partition.
				case "q" when !inside && paint == 0 && op.Count == 0 && ++depth <= 4: break;
				case "Q" when !inside && op.Count == 0 && --depth >= 0:
					closedPaint |= paint > 0;
					break;
				case "BT" when !inside && op.Count == 0: inside = true; font = null; break;
				case "ET" when inside && op.Count == 0: inside = false; break;
				case "re" when !inside && !transformed && paint == 0 && clip == null && Numeric(op, 4):
					if (op.N(2) <= 0 || op.N(3) <= 0) return null;
					clip = new Native.FS_RECTF { left = op.N(0), bottom = op.N(1),
						right = op.N(0) + op.N(2), top = op.N(1) + op.N(3) };
					if (!op.Next() || op.Op is not ("W" or "W*") || op.Count != 0 ||
						!op.Next() || op.Op != "n" || op.Count != 0) return null;
					break;
				case "cm" when !inside && Numeric(op, 6):
				case "Tm" when inside && Numeric(op, 6):
					if (Math.Abs(op.N(0) * op.N(3) - op.N(1) * op.N(2)) < .00001) return null;
					transformed = true;
					break;
				case "gs" when op.Count == 1:
					var gs = Child(states, Name(op.Arg(0)));
					if (gs.Count == 0 || gs.Keys.Any(k => k is not ("Type" or "ca" or "CA" or "BM" or "SMask")) ||
						Value(gs, "Type") is not ("" or "/ExtGState") || Value(gs, "BM") is not ("" or "/Normal") ||
						Value(gs, "SMask") is not ("" or "/None") ||
						gs.ContainsKey("ca") && Number(Value(gs, "ca")) is <= 0 or > 1) return null;
					break;
				case "Tf" when inside && op.Count == 2 && op.N(1) > 0:
					var face = Child(fonts, Name(op.Arg(0)));
					if (Value(face, "Subtype") is not ("/Type0" or "/TrueType" or "/Type1" or "/MMType1")) return null;
					font = Name(Value(face, "BaseFont"));
					if (font.Length is 0 or > 180) return null;
					if (font.Length > 7 && font[6] == '+') font = font[7..];
					break;
				case "Tj" or "TJ" when inside && !closedPaint && font != null && op.Count == 1:
					if (family != null && family != font || !ValidShow(op)) return null;
					family = font;
					paint++;
					break;
				case "Tr" when inside && op.Count == 1 && op.N(0) == 0:
				case "T*" when inside && op.Count == 0:
				case "Td" or "TD" when inside && Numeric(op, 2):
				case "TL" or "Ts" or "Tc" or "Tw" when inside && Numeric(op, 1):
				case "Tz" when inside && Numeric(op, 1) && op.N(0) is >= 50 and <= 200:
				case "g" or "G" when Color(op, 1):
				case "rg" or "RG" when Color(op, 3):
				case "k" or "K" when Color(op, 4): break;
				default: return null; // No mixed graphics, inline images, tags, clipping text or unknown operations.
			}
		}
		return !inside && depth == 0 && paint == span.Count && family != null ? new(span, family, clip) : null;

		static bool Numeric(Operators op, int n)
		{
			if (op.Count != n) return false;
			for (int i = 0; i < n; i++) if (Math.Abs(op.N(i)) > 1000000) return false;
			return true;
		}
		static bool Color(Operators op, int n)
		{
			if (!Numeric(op, n)) return false;
			for (int i = 0; i < n; i++) if (op.N(i) is < 0 or > 1) return false;
			return true;
		}
		bool ValidShow(Operators show)
		{
			static bool Literal(string s) => s.Length is > 2 and <= 2048 && (s[0] == '(' || s[0] == '<' && s[1] != '<');
			string value = show.Arg(0);
			if (show.Op == "Tj") return Literal(value);
			if (!value.StartsWith('[') || value.Length > 4096) return false;
			int pieces = 0, values = 0;
			foreach (var part in reader.ArrayItems(value))
			{
				if (++values > 128) return false;
				if (Literal(part)) pieces++;
				else if (!float.TryParse(part, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
					CultureInfo.InvariantCulture, out var offset) || !float.IsFinite(offset) || Math.Abs(offset) > 750) return false;
			}
			return pieces > 0;
		}
	}


	// Query the text page once. PDFium may insert line breaks or spacing between
	// objects. These have no drawing instruction and must not become part of a rule.
	private static Dictionary<nint, StringBuilder>? ReadBlockText(nint page, nint[] handles, List<TextBlockProof> blocks,
		CancellationToken token)
	{
		var lines = new Dictionary<nint, StringBuilder>();
		foreach (var block in blocks)
			for (int i = 0; i < block.Span.Count; i++)
				if (!lines.TryAdd(handles[block.Span.First + i], new StringBuilder())) return null;
		nint tp = Native.FPDFText_LoadPage(page);
		if (tp == 0) return null;
		try
		{
			int count = Native.FPDFText_CountChars(tp);
			if (count > 16384) throw new TextScanLimit();
			if (count <= 0) return null;
			for (int i = 0; i < count; i++)
			{
				if ((i & 127) == 0) token.ThrowIfCancellationRequested();
				var obj = Native.FPDFText_GetTextObject(tp, i);
				if (!lines.TryGetValue(obj, out var run)) continue;
				int generated = Native.FPDFText_IsGenerated(tp, i);
				if (generated == 1) continue;
				uint c = Native.FPDFText_GetUnicode(tp, i);
				if (generated != 0 || run.Length >= 128 || Native.FPDFText_HasUnicodeMapError(tp, i) != 0 || c > 0x10ffff ||
					!Rune.TryCreate((int)c, out var rune) || rune.Value == 0xfffd ||
					Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
						UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse)
				{
					lines.Remove(obj);
					continue;
				}
				if (rune.IsBmp) run.Append((char)c);
				else run.Append(rune.ToString());
			}
			return lines;
		}
		finally { Native.FPDFText_ClosePage(tp); }
	}

	private Candidate? TextCandidate(int page, string text, TextBlockProof proof, nint[] handles,
		Dictionary<nint, StringBuilder> decoded, bool manual, ref string? skipped)
	{
		var block = proof.Span;
		var paper = geometry[page].Box;
		MarkBox bounds = default;
		var rows = new List<string>();
		var row = new StringBuilder();
		double points = 0, angle = 0;
		uint alpha = 0, color = 0;
		bool gray = false, colorAccent = false;
		Vector2 last = default, axis = default;
		double lastWidth = 0;
		for (int i = 0; i < block.Count; i++)
		{
			nint obj = handles[block.First + i];
			if (!decoded.TryGetValue(obj, out var content) || content.Length == 0 ||
				Native.FPDFPageObj_CountMarks(obj) != (block.Artifact ? 1 : 0))
			{
				skipped ??= "unsupported";
				return null;
			}
			if (Native.FPDFTextObj_GetTextRenderMode(obj) != 0 ||
				Native.FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) == 0 || a is < 12 or > 255 ||
				Math.Min(r, Math.Min(g, b)) > 245 ||
				Native.FPDFTextObj_GetFontSize(obj, out var size) == 0 || Native.FPDFPageObj_GetMatrix(obj, out var m) == 0 ||
				Native.FPDFPageObj_GetBounds(obj, out var left, out var bottom, out var right, out var top) == 0 ||
				!(left >= paper.Left && right <= paper.Right && bottom >= paper.Bottom && top <= paper.Top &&
					left < right && bottom < top) ||
				proof.Clip is { } clip && (left < clip.left || right > clip.right || bottom < clip.bottom || top > clip.top))
				return null;

			var along = new Vector2(m.a, m.b);
			var down = new Vector2(m.c, m.d);
			var origin = new Vector2(m.e, m.f);
			double scale = down.Length(), height = size * scale;
			if (height is < 5 or > 300 || !double.IsFinite(height + origin.X + origin.Y) ||
				!(along.Length() > 0 && m.a * m.d - m.b * m.c > 0) ||
				Math.Abs(Vector2.Dot(Vector2.Normalize(along), Vector2.Normalize(down))) > .06) return null;
			var direction = Vector2.Normalize(along);
			var rgb = (r << 16) | (g << 8) | b;
			if (i == 0)
			{
				axis = direction;
				angle = Math.Atan2(axis.Y, axis.X) * 180 / Math.PI;
				points = height;
				alpha = a;
				color = rgb;
				uint spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
				gray = spread <= 12 && r is >= 58 and <= 240;
				colorAccent = spread >= 80;
			}
			else
			{
				if (Vector2.Dot(direction, axis) < .999 || a != alpha || color != rgb ||
					height / points is < .65 or > 1.3) return null;
				var delta = origin - last;
				double dx = Vector2.Dot(delta, axis);
				double dy = Math.Abs(delta.X * axis.Y - delta.Y * axis.X);
				if (dy <= points * .35)
				{
					if (dx < 0 || Math.Abs(dx - lastWidth) > points * 2.25) return null;
					if (dx > lastWidth + .35 * points) row.Append(' ');
				}
				else
				{
					if (dy < .65 * points || dy > 2.5 * points || Math.Abs(dx) > 7 * points || rows.Count >= 3)
						return null;
					rows.Add(row.ToString().Trim());
					row.Clear();
				}
			}
			row.Append(content);
			if (row.Length > 128) return null;
			last = origin;
			lastWidth = Math.Abs(axis.X) * (right - left) + Math.Abs(axis.Y) * (top - bottom);
			bounds = bounds.Union(Box(page, Matrix3x2.Identity, left, bottom, right, top));
		}
		rows.Add(row.ToString().Trim());
		if (!bounds.Valid || bounds.Area > .32 || bounds.Width > .94 || bounds.Height > .94 || rows.Any(s => s.Length == 0))
			return null;
		string label = string.Join(" ", rows);
		double cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
		bool center = Math.Abs(cx - .5) <= .31 && Math.Abs(cy - .5) <= .31;
		bool diagonal = Math.Abs(axis.X * axis.Y) > .15;
		bool side = Math.Min(Math.Min(bounds.Right, 1 - bounds.X), Math.Min(bounds.Bottom, 1 - bounds.Y)) <= .12;
		string? stem = TextIdentity(label, rows, center, diagonal, gray, alpha, points, manual, side && colorAccent);
		if (stem == null)
		{
			if (rows.Count > 1 && WatermarkWords.IsMatch(label.ToUpperInvariant())) skipped ??= "mixed";
			return null;
		}

		int rotation = (int)Math.Round(angle) - geometry[page].Rotation * 90;
		string family = HashBytes(Encoding.UTF8.GetBytes(FormattableString.Invariant(
			$"{proof.Font.Length}:{proof.Font}:{color}:{geometry[page].Rotation}:{stem}")));
		// Ordinary variants may vary a date or distribution number. Tiles may not:
		// preserve every line and its exact case, without the absolute translation.
		string tile = "";
		string purpose = StripLabelSuffix(label.ToUpperInvariant(), out _);
		if (WatermarkWords.IsMatch(purpose) && TilePurpose.IsMatch(purpose) &&
			(block.Artifact || diagonal || alpha <= 213 || gray && points >= 12))
			tile = HashBytes(Encoding.UTF8.GetBytes(FormattableString.Invariant(
				$"{family}:{angle:F3}:{points:F3}:{alpha}:{string.Join('\n', rows)}")));
		string shape = FormattableString.Invariant($"text:{family}:{points:F3}:{page & 1}:{tile}");
		string key = HashBytes(Encoding.UTF8.GetBytes(FormattableString.Invariant(
			$"{family}:{label}:{bounds.X:F5}:{bounds.Y:F5}:{bounds.Width:F5}:{bounds.Height:F5}:{alpha}:{points:F3}:{Digest(text[block.Start..block.End])}")));
		var rule = new MarkRule(MarkKind.MarginText, key, shape, bounds, bounds.Width / bounds.Height,
			alpha / 255d, rotation, (double)block.Start / text.Length, false, 0, false);
		var item = new MarkItem($"{page}:c:{block.Start}:{block.End}", page, bounds, MarkKind.MarginText,
			MarkEvidence.MarginText, MarkConfidence.Possible, true, rule, null, label);
		return new(new(item, block.Start, block.End, -1, [], false), "");
	}

	// Keep identifiers in the body significant. Only a delimited trailing date or
	// serial can vary, and only once the remaining text independently qualifies.
	private const RegexOptions LabelOptions = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
	private static readonly Regex DateSuffix = new(
		@"(?:^|[\s/|_.-])(?:DATE\s*[:：]?\s*)?(?:19|20)[0-9]{2}[-./年](?:0?[1-9]|1[012])[-./月](?:0?[1-9]|[12][0-9]|3[01])日?$", LabelOptions);
	private static readonly Regex SerialSuffix = new(
		@"(?:^|[\s/|_-])(?:(NO\.?|ID|SET|SERIAL|DISTRIBUTION|编号|流水号|#|№)\s*[:：#-]?\s*)?[0-9]{1,10}$", LabelOptions);
	private static readonly Regex WatermarkWords = new(
		@"\b(?:WATERMARK|DRAFT|SAMPLE|VOID|DEMO|PREVIEW|FOR REVIEW|REVIEW ONLY|OVERPRINT|COPY|INTERNAL|PRIVATE|CONFIDENTIAL|UNCONTROLLED|DO NOT DISTRIBUTE|NOT FOR CONSTRUCTION)\b|^REVIEW$|水印|草稿|样本|样稿|样张|机密|保密|副本|禁止外传|严禁外传|内部使用|内部资料|仅供(?:参考|审阅|审核|交流|学习|预览|内部)", LabelOptions);
	private static readonly Regex EngineeringWords = new(
		@"\b(?:PAGE|SHEET|SCALE|PROJECT|DRAWING|DWG|DESIGN|TITLE|REVISION|REV|PLAN|SECTION|ELEVATION|DETAIL|DIMENSION|GRID|NOTE[S]?|LEGEND|PIPE|DIA|AXIS|MM|CM|ROOM|LEVEL|STRUCTURAL|ENGINEERING|AUTHOR|COPYRIGHT|INDEX|FLOOR|FIGURE|RETAIN|APPROVED|CHECKED|CONTRACT)\b|图号|图名|图纸|图签|项目|设计|工程|施工|平面|立面|剖面|详图|标高|轴线|尺寸|节点|坐标|比例|编制|审核人|审图|签字|版权|页码|第.{1,6}页|说明|单位|图例|梁|柱|洞口|墙|钢筋|建筑|结构|图集|楼层|专业|版本|校对|[ΦφØ⌀±°×㎡]", LabelOptions);

	private static readonly Regex BodyContext = new(
		@"\b(?:PLEASE|KEEP|THIS|THAT|THESE|THOSE|THE|YOUR|OUR|THEIR|MUST|SHALL|SHOULD|BEFORE|AFTER|ATTACH|PROVIDE|SUBMIT|SEE|FIELD|HATCH|PATTERN|PANEL|MATERIAL|SYMBOL|BLOCK|AREA|CALLOUT|SCHEDULE|EQUIPMENT|DRAWN|CHECK|LOCATION|INSTALLATION|COORDINATE|TYPICAL)\b|填充|材料|符号|设备|做法|编号表|明细表|审查意见|详见|本页|本图|请将|请勿|参见", LabelOptions);
	private static readonly Regex TilePurpose = new(
		@"^(?:(?:REVIEW|DRAFT|SAMPLE|REFERENCE|UNCONTROLLED|INTERNAL|PRIVATE|CONFIDENTIAL|PREVIEW|DEMO|TEST|VOID|DISTRIBUTION|FOR REVIEW|COORDINATION)(?: ONLY| USE ONLY| COPY| WATERMARK)?|COPY|WATERMARK|OVERPRINT|DO NOT DISTRIBUTE|NOT FOR CONSTRUCTION|水印|草稿|样本|样张|样稿|机密|保密|副本|禁止外传|严禁外传|内部使用|内部资料|仅供(?:参考|审阅|审核|交流|学习|预览|内部使用))(?: ONLY)?$", LabelOptions);

	private static string StripLabelSuffix(string value, out string pattern)
	{
		pattern = "";
		for (int i = 0; i < 2 && value.Length > 0; i++)
		{
			var match = DateSuffix.Match(value);
			if (match.Success) pattern = "/date" + pattern;
			else
			{
				match = SerialSuffix.Match(value);
				if (!match.Success) break;
				pattern = "/number:" + match.Groups[1].Value + pattern;
			}
			value = value[..match.Index].TrimEnd(' ', '/', '|', '-', '_');
		}
		return value;
	}

	private static string? TextIdentity(string label, List<string> rows, bool center, bool diagonal, bool gray,
		uint alpha, double points, bool manual, bool coloredMargin)
	{
		if (label.Length is < 2 or > 128 || ProtectedName(label) || label.Contains('@')) return null;
		string upper = label.ToUpperInvariant();
		if (EngineeringWords.IsMatch(upper) || BodyContext.IsMatch(upper)) return null;
		bool styled = gray || diagonal || alpha <= 213 || coloredMargin;
		bool domain = ScanTextReader.SingleDomain(label) != null;
		if (domain)
		{
			// Keep the full address and its text intact, even if its path ends in digits.
			if (rows.Count != 1 || label.Length > 100 || label.Any(char.IsWhiteSpace) && !WatermarkWords.IsMatch(upper) ||
				!styled) return null;
			return label;
		}
		string stem = StripLabelSuffix(upper, out string pattern);
		if (stem.Length is < 2 or > 56 || !stem.Any(char.IsLetter) || stem.Any(char.IsDigit) ||
			stem.Count(char.IsWhiteSpace) > 6 || stem.IndexOfAny([',', ';', '。', '，', '；', ':', '：', '=', '/', '\\']) >= 0 ||
			stem.EndsWith('.') || stem.Contains("编号", StringComparison.Ordinal)) return null;
		bool explicitText = WatermarkWords.IsMatch(stem);
		// An extra line must itself be an indication of purpose, or solely a
		// date/serial. Never let one matching line authorize other prose.
		if (rows.Count > 1 && !WatermarkWords.IsMatch(rows[0].ToUpperInvariant())) return null;
		foreach (string row in rows.Skip(1))
		{
			string part = StripLabelSuffix(row.ToUpperInvariant(), out _);
			if (part.Length > 0 && part is not ("ONLY" or "USE ONLY") && !WatermarkWords.IsMatch(part)) return null;
		}
		if (explicitText)
		{
			if (!styled && !(center && points >= 18)) return null;
		}
		else
		{
			// Short custom marks need stronger visual evidence. A repeated plain
			// heading, or a manual box alone, is never a sufficient signal.
			if (rows.Count != 1 || stem.Length is < 4 or > 36 || !center || points < (manual ? 15 : 18) ||
				!(diagonal && (gray || alpha <= 180) || gray && alpha <= 160)) return null;
		}
		return stem + pattern;
	}

	private static string? TextTileKey(MarkRule? rule)
	{
		if (rule?.Kind != MarkKind.MarginText || !rule.Shape.StartsWith("text:", StringComparison.Ordinal)) return null;
		var parts = rule.Shape.Split(':');
		return parts.Length is 5 or 6 && parts[4].Length == 64 ? parts[4] : null;
	}

	// A left/right pair on one page is not an alternating margin. When two
	// position tolerances overlap, allow only an exact fingerprint match.
	private static void SeparateTextPositions(List<Candidate> hits, CancellationToken token, ref string? skipped)
	{
		if (hits.Count < 2) return;
		var rejected = new HashSet<int>();
		var families = Enumerable.Range(0, hits.Count).GroupBy(i => hits[i].Entry.Item.Rule!.Shape.Split(':')[1]);
		foreach (var family in families)
		{
			if (family.Count() == 1) continue;
			foreach (int i in family)
			{
				token.ThrowIfCancellationRequested();
				var c = hits[i];
				var item = c.Entry.Item;
				var rule = item.Rule!;
				if (family.Count() >= 4 && TextTileKey(rule) == null)
				{
					rejected.Add(i);
					continue;
				}
				var b = item.Bounds;
				bool near = false;
				foreach (int j in family)
				{
					if (i == j) continue;
					var other = hits[j].Entry.Item.Bounds;
					if (b.Intersection(other) >= .95 * Math.Max(b.Area, other.Area)) rejected.Add(i);
					if (Math.Abs(b.X + b.Width / 2 - other.X - other.Width / 2) <= .07 &&
						Math.Abs(b.Y + b.Height / 2 - other.Y - other.Height / 2) <= .07) near = true;
				}
				rule = rule with { Shape = rule.Shape + (near ? ":exact" : ":fixed") };
				hits[i] = c with { Entry = c.Entry with { Item = item with { Rule = rule } } };
			}
		}
		if (rejected.Count == 0) return;
		skipped ??= "mixed";
		int pos = 0;
		hits.RemoveAll(_ => rejected.Contains(pos++));
	}

	private static bool SimilarText(MarkRule a, MarkRule b)
	{
		if (a.Kind != MarkKind.MarginText || b.Kind != MarkKind.MarginText ||
			!a.Shape.StartsWith("text:", StringComparison.Ordinal) || !b.Shape.StartsWith("text:", StringComparison.Ordinal) ||
			!a.Bounds.Valid || !b.Bounds.Valid || Math.Abs(a.Opacity - b.Opacity) > .12 ||
			Math.Abs(Math.IEEERemainder((double)a.Rotation - b.Rotation, 360)) > 3) return false;
		string[] x = a.Shape.Split(':'), y = b.Shape.Split(':');
		if (x.Length is < 4 or > 6 || y.Length is < 4 or > 6 || x[1] != y[1] || x[1].Length != 64 ||
			x.Length == 6 && x[5] != "fixed" || y.Length == 6 && y[5] != "fixed" ||
			!double.TryParse(x[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double sa) ||
			!double.TryParse(y[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double sb) ||
			!(sa > 0 && sb > 0 && Math.Max(sa, sb) <= Math.Min(sa, sb) * 1.15)) return false;
		var p = a.Bounds;
		var q = b.Bounds;
		if (Math.Abs(p.Y + p.Height / 2 - q.Y - q.Height / 2) > .035 ||
			Math.Abs(p.Width - q.Width) > .02 + .25 * Math.Min(p.Width, q.Width) ||
			Math.Abs(p.Height - q.Height) > .02 + .25 * Math.Min(p.Height, q.Height)) return false;
		double px = p.X + p.Width / 2, qx = q.X + q.Width / 2;
		return Math.Abs(px - qx) <= .035 || x.Length < 6 && y.Length < 6 &&
			((x[3], y[3]) is ("0", "1") or ("1", "0")) &&
			Math.Min(px, qx) < .33 && Math.Max(px, qx) > .67 && Math.Abs(px + qx - 1) <= .045;
	}
}
