using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Annotations;

// Only retain soft line boundaries. /Contents remains authoritative, even if
// an old /AP or a font's glyph mapping disagrees with the editable text.
public sealed record RevuTextLayout(string Signature, int[] Starts)
{
	private const int MaxChars = 8192;
	private const int MaxAppearance = 128 * 1024;
	private static readonly Regex Segment = new(
		@"(?:^|\s)1\s+0\s+0\s+1\s+-?[\d.]+\s+(?<y>-?[\d.]+)\s+Tm\s*\((?<body>(?:\\.|[^\\()])*)\)\s*Tj\b",
		RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
		TimeSpan.FromMilliseconds(100));

	internal static RevuTextLayout? Read(nint annotation, AnnotSpec spec)
	{
		if (!spec.WrapText || spec.Text is not { Length: > 1 and <= MaxChars }) return null;
		uint bytes = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, 0, 0);
		if (bytes is <= 2 or > (MaxAppearance + 1) * 2 || (bytes & 1) != 0) return null;
		nint buffer = Marshal.AllocHGlobal((int)bytes);
		string? appearance;
		try
		{
			appearance = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, buffer, bytes) == bytes
				? Marshal.PtrToStringUni(buffer, (int)bytes / 2 - 1) : null;
		}
		finally { Marshal.FreeHGlobal(buffer); }
		return appearance == null ? null : Parse(spec, appearance);
	}

	internal static RevuTextLayout? Parse(AnnotSpec spec, string appearance)
	{
		if (spec.Text is not { Length: > 1 and <= MaxChars } text || appearance.Length > MaxAppearance)
			return null;
		var bytes = new List<byte>();
		var breaks = new List<int>();
		double? baseline = null;
		try
		{
			foreach (Match m in Segment.Matches(appearance))
			{
				if (!double.TryParse(m.Groups["y"].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture,
					out double y) || !double.IsFinite(y)) return null;
				if (baseline.HasValue && y != baseline) breaks.Add(bytes.Count);
				baseline = y;
				if (!AppendLiteral(m.Groups["body"].ValueSpan, bytes) || bytes.Count > text.Length * 2)
					return null;
			}
		}
		catch (RegexMatchTimeoutException) { return null; }
		if (breaks.Count == 0) return null;

		string flat = text.Replace("\n", "");
		int stride = bytes.Count == flat.Length ? 1 : 2;
		if (stride == 1 && flat.Any(c => c > 127)) return null;
		var encoding = stride == 1 ? Encoding.ASCII : Encoding.BigEndianUnicode;
		if (!bytes.SequenceEqual(encoding.GetBytes(flat))) return null;

		int index = 0, consumed = 0;
		var soft = new List<int>();
		foreach (int offset in breaks)
		{
			if (offset <= consumed || offset >= bytes.Count || offset % stride != 0) return null;
			while (consumed < offset)
				if (text[index++] != '\n') consumed += stride;
			if (text[index] != '\n') soft.Add(index);
		}
		if (soft.Count == 0) return null;
		var layout = new RevuTextLayout(Key(spec), soft.ToArray());
		return layout.Matches(spec) ? layout : null;
	}

	internal static bool MatchesLiteral(ReadOnlySpan<char> body, string text)
	{
		var bytes = new List<byte>();
		if (!AppendLiteral(body, bytes)) return false;
		if (bytes.Count == text.Length)
			return text.All(c => c <= 127) && bytes.SequenceEqual(Encoding.ASCII.GetBytes(text));
		return bytes.Count == text.Length * 2 && bytes.SequenceEqual(Encoding.BigEndianUnicode.GetBytes(text));
	}

	private static bool AppendLiteral(ReadOnlySpan<char> body, List<byte> bytes)
	{
		for (int i = 0; i < body.Length; i++)
		{
			int c = body[i];
			if (c == '\\')
			{
				if (++i == body.Length) return false;
				c = body[i];
				if (c is >= '0' and <= '7')
				{
					c -= '0';
					for (int j = 1; j < 3 && i + 1 < body.Length && body[i + 1] is >= '0' and <= '7'; j++)
						c = c * 8 + body[++i] - '0';
				}
				else c = c switch
				{
					'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f',
					'(' or ')' or '\\' => c, _ => -1
				};
			}
			if (c is < 0 or > 255 || body[i] > 127) return false;
			bytes.Add((byte)c);
		}
		return body.Length > 0;
	}

	private static string Key(AnnotSpec spec) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
		FormattableString.Invariant($"{spec.TextBoxMinWidth:R}|{spec.FontSize:R}|{spec.FontFamily.Length}|{spec.FontFamily}|{spec.Text}"))));

	// Also validate data restored from an untrusted PV_Spec. Never split a grapheme.
	public bool Matches(AnnotSpec spec)
	{
		if (!spec.WrapText || spec.Text is not { Length: > 1 and <= MaxChars } text ||
			string.IsNullOrEmpty(spec.FontFamily) || spec.TextRuns?.Any(r =>
				r.FontFamily != spec.FontFamily || Math.Abs(r.FontSize - spec.FontSize) > .001) == true ||
			Starts is not { Length: > 0 and < MaxChars } || Signature != Key(spec)) return false;
		var boundaries = StringInfo.ParseCombiningCharacters(text);
		int previous = 0;
		foreach (int start in Starts)
		{
			if (start <= previous || start >= text.Length || text[start - 1] == '\n' || text[start] == '\n' ||
				Array.BinarySearch(boundaries, start) < 0) return false;
			previous = start;
		}
		return true;
	}
}
