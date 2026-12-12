using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Ocr;

public static class OcrParagraphComposer
{
	private sealed record Fragment(string Text, double Left, double Top, double Bottom, int Index)
	{
		public double CenterY => (Top + Bottom) / 2.0;

		public double Height => Bottom - Top;
	}

	private sealed class Row
	{
		public List<Fragment> Fragments { get; }

		public double CenterY => Fragments.Average((Fragment f) => f.CenterY);

		public double Height => Fragments.Average((Fragment f) => f.Height);

		public double Top => Fragments.Min((Fragment f) => f.Top);

		public double Bottom => Fragments.Max((Fragment f) => f.Bottom);

		public Row(Fragment first)
		{
			Fragments = [first];
		}
	}

	public static string Compose(IReadOnlyList<OcrLine> lines, OcrPageFrame frame)
	{
		List<Fragment> list = new List<Fragment>();
		for (int i = 0; i < lines.Count; i++)
		{
			OcrLine ocrLine = lines[i];
			string text = Regex.Replace(ocrLine.Text.Trim(), "\\s+", " ");
			if (text.Length == 0)
			{
				continue;
			}
			PdfRect[] array = ocrLine.Quad.Select((PdfPoint p) => frame.ToDisplay(new PdfRect(p.X, p.Y, 0.0, 0.0))).ToArray();
			if (array.Length == 0 || array.Any((PdfRect p) => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
			{
				list.Add(new Fragment(text, 0.0, double.PositiveInfinity, double.PositiveInfinity, i));
				continue;
			}
			double num = array.Min((PdfRect p) => p.Y);
			double val = array.Max((PdfRect p) => p.Y);
			list.Add(new Fragment(text, array.Min((PdfRect p) => p.X), num, Math.Max(val, num + 0.01), i));
		}
		List<Row> list2 = new List<Row>();
		foreach (Fragment fragment in from f in list
			where double.IsFinite(f.Top)
			orderby f.CenterY, f.Left
			select f)
		{
			Row row = list2.LastOrDefault((Row r) => Math.Abs(r.CenterY - fragment.CenterY) <= Math.Min(r.Height, fragment.Height) * 0.5);
			if (row == null)
			{
				list2.Add(new Row(fragment));
			}
			else
			{
				row.Fragments.Add(fragment);
			}
		}
		list2.Sort((Row a, Row b) => a.Top.CompareTo(b.Top));
		StringBuilder stringBuilder = new StringBuilder();
		Row row2 = null;
		foreach (Row item in list2)
		{
			string text2 = Join(from f in item.Fragments
				orderby f.Left, f.Index
				select f.Text);
			if (row2 != null && item.Top - row2.Bottom > Math.Max(row2.Height, item.Height) * 1.5)
			{
				stringBuilder.Append('\n');
			}
			Append(stringBuilder, text2);
			row2 = item;
		}
		foreach (Fragment item2 in from f in list
			where !double.IsFinite(f.Top)
			orderby f.Index
			select f)
		{
			if (stringBuilder.Length > 0)
			{
				stringBuilder.Append('\n');
			}
			stringBuilder.Append(item2.Text);
		}
		return stringBuilder.ToString();
	}

	private static string Join(IEnumerable<string> fragments)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (string fragment in fragments)
		{
			Append(stringBuilder, fragment);
		}
		return stringBuilder.ToString();
	}

	private static void Append(StringBuilder result, string text)
	{
		if (text.Length == 0)
		{
			return;
		}
		if (result.Length > 0)
		{
			if (result[result.Length - 1] != '\n')
			{
				if (NeedsSpace(result[result.Length - 1], text[0]))
				{
					result.Append(' ');
				}
			}
		}
		result.Append(text);
	}

	private static bool NeedsSpace(char left, char right)
	{
		if (char.IsWhiteSpace(left) || char.IsWhiteSpace(right) || IsCjk(left) || IsCjk(right))
		{
			return false;
		}
		if ("([{“‘".Contains(left) || ".,!?;:)]}，。！？；：、）】》」』".Contains(right))
		{
			return false;
		}
		return true;
	}

	private static bool IsCjk(char c) => c is
		(>= '\u2e80' and <= '\u9fff') or (>= '\uac00' and <= '\ud7af') or (>= '\uf900' and <= '\ufaff');
}
