// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PdfViewer.Annotations;

public static class TextJustification
{
	// All offsets stay in the source UTF-16 text. A soft break ends exactly at the
	// next start, whereas a paragraph mark leaves a gap between the two offsets.
	public static List<(int Start, string Text)> Wrap(string text, double width, Func<int, string, double> measure)
	{
		var lines = new List<(int, string)>();
		int start = 0, previous = 0, lastBreak = 0;
		double used = 0, atBreak = 0;
		for (int i = 0; i < text.Length;)
		{
			if (text[i] is '\r' or '\n' or '\v' or '\u2028' or '\u2029')
			{
				lines.Add((start, text[start..i]));
				i += text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
				start = lastBreak = i;
				used = 0;
				continue;
			}
			int length = StringInfo.GetNextTextElementLength(text.AsSpan(i));
			double advance = measure(i, text.Substring(i, length));
			if (i > start && CanBreak(text[previous], text[i]))
			{
				lastBreak = i;
				atBreak = used;
			}
			if (i > start && !Space(text[i]) && used + advance > width + .01)
			{
				// Keep English words together when possible. An oversized unbroken
				// word still advances by at least one complete grapheme per line.
				int end = lastBreak > start && used - atBreak + advance <= width + .01 ? lastBreak : i;
				lines.Add((start, text[start..end]));
				start = end;
				used = end == i ? 0 : used - atBreak;
			}
			previous = i;
			used += advance;
			i += length;
		}
		lines.Add((start, text[start..]));
		return lines;
	}

	// A hard break separates two paragraphs. Only a paragraph with a previous
	// soft line needs a ragged final line. Keep independent short labels justified.
	public static bool ExpandLine(IReadOnlyList<(int Start, string Text)> lines, int index)
	{
		var line = lines[index];
		bool wrapsAfter = index + 1 < lines.Count && line.Start + line.Text.Length == lines[index + 1].Start;
		bool wrapsBefore = index > 0 && lines[index - 1].Start + lines[index - 1].Text.Length == line.Start;
		return wrapsAfter || !wrapsBefore;
	}

	public static int[] Gaps(string line)
	{
		int[] elements = StringInfo.ParseCombiningCharacters(line);
		int first = 0, last = elements.Length - 1;
		while (first <= last && char.IsWhiteSpace(line[elements[first]])) first++;
		while (last > first && char.IsWhiteSpace(line[elements[last]])) last--;
		if (first >= last) return [];
		var gaps = new List<int>();
		for (int i = first + 1; i <= last; i++)
			if (CanBreak(line[elements[i - 1]], line[elements[i]]))
				gaps.Add(elements[i]);
		if (gaps.Count != 0) return gaps.ToArray();
		// Long Latin tokens have no inter-word spaces. Distribute only between
		// text elements, never inside a surrogate pair, ZWJ sequence or accent.
		return elements[(first + 1)..(last + 1)];
	}

	private static bool Space(char c) => c is ' ' or '\t' or '\u3000';

	private static bool CanBreak(char left, char right)
	{
		if (Space(right)) return false;
		if (Space(left)) return true;
		if (!AnnotationTextRuns.IsCjk(left) && !AnnotationTextRuns.IsCjk(right)) return false;
		return !"（【《〈「『“‘(".Contains(left) && !"。，、；：！？）】》〉」』”’.,;:!?)".Contains(right);
	}
}
