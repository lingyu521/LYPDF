using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PdfViewer.Annotations;

// Text runs and RichEdit positions are UTF-16 offsets. A run overrides the
// annotation default only where it actually covers the text.
public static class AnnotationTextRuns
{
	public static TextFormatRun Primary(AnnotSpec spec) =>
		spec.TextRuns?.FirstOrDefault(r => r.Start == 0 && r.Length > 0 && !string.IsNullOrEmpty(spec.Text))
		?? new(0, spec.Text?.Length ?? 0, spec.FontFamily, spec.FontSize);

	public static List<TextFormatRun> Expand(AnnotSpec spec)
	{
		int length = spec.Text?.Length ?? 0;
		var result = new List<TextFormatRun>();
		int position = 0;
		if (spec.TextRuns is { Count: > 0 } runs)
		{
			foreach (var run in runs.OrderBy(r => r.Start))
			{
				int start = Math.Clamp(run.Start, position, length);
				int end = (int)Math.Clamp((long)run.Start + run.Length, start, length);
				if (end <= start) continue;
				Add(position, start, spec.FontFamily, spec.FontSize);
				Add(start, end, run.FontFamily, run.FontSize);
				position = end;
				if (position == length) break;
			}
		}
		Add(position, length, spec.FontFamily, spec.FontSize);
		return result;

		void Add(int start, int end, string family, double size)
		{
			if (end > start)
				result.Add(new(start, end - start, family, Math.Clamp(size, 4, 288)));
		}
	}

	public static IEnumerable<TextFormatRun> SubstituteMissing(string value, TextFormatRun run, ushort[] glyphs, string fallback)
	{
		// Keep Latin letters and supported ideographs in the chosen
		// face. Never split an ideograph from a variation selector or mark.
		int first = 0;
		string? previous = null;
		for (int i = 0; i < run.Length;)
		{
			int index = run.Start + i;
			string face = glyphs[i] == ushort.MaxValue && IsCjk(value[index]) ? fallback : run.FontFamily;
			if (i > 0 && face != previous)
			{
				yield return new(run.Start + first, i - first, previous!, run.FontSize);
				first = i;
			}
			previous = face;
			i += StringInfo.GetNextTextElementLength(value.AsSpan(index, run.Length - i));
		}
		if (first < run.Length)
			yield return new(run.Start + first, run.Length - first, previous!, run.FontSize);
	}

	public static bool IsCjk(char c) => c is >= '\u2e80' and <= '\u30ff' or >= '\u3100' and <= '\u312f'
		or >= '\u31a0' and <= '\u31ff' or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff'
		or >= '\uff01' and <= '\uff60';
}
