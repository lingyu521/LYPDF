using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer;

public static class RegionBookmarkText
{
	private sealed record Glyph(PdfCharInfo Character, int Index);

	public static string AddRegionToken(string template, int number)
	{
		string text = $"{{区域{number}}}";
		if (!template.Contains(text))
		{
			if (!string.IsNullOrWhiteSpace(template))
			{
				return template + " - " + text;
			}
			return text;
		}
		return template;
	}

	public static string RemoveRegionToken(string template, int number)
	{
		return Regex.Replace(Regex.Replace(template, "\\{区域(\\d+)\\}", (Match m) =>
		{
			if (!int.TryParse(m.Groups[1].Value, out var result))
			{
				return m.Value;
			}
			string result2 = ((result != number) ? ((result > number) ? $"{{区域{result - 1}}}" : m.Value) : "");
			return result2;
		}), "\\s*-\\s*-\\s*", " - ").Trim(new char[2] { ' ', '-' });
	}

	public static string ExtractOriented(IEnumerable<PdfCharInfo> characters, RegionBookmarkPage page, PdfRect region, bool preserveLineBreaks = false, bool alignDrawingNumberUnderscores = false)
	{
		if (page.Turns == 0)
		{
			return Extract(characters, page.Height, region, preserveLineBreaks, alignDrawingNumberUnderscores);
		}
		PdfRect region2 = RegionBookmarkLayout.ToDisplay(region, page);
		return Extract(characters.Select((PdfCharInfo c) =>
		{
			PdfRect pdfRect = RegionBookmarkLayout.ToDisplay(new PdfRect(c.L, page.Height - c.T, c.Width, c.Height), page);
			return new PdfCharInfo(pdfRect.X, pdfRect.X + pdfRect.Width, page.DisplayHeight - pdfRect.Y - pdfRect.Height, page.DisplayHeight - pdfRect.Y, c.Unicode);
		}), page.DisplayHeight, region2, preserveLineBreaks, alignDrawingNumberUnderscores);
	}

	public static string Extract(IEnumerable<PdfCharInfo> characters, double mediaHeight, PdfRect region, bool preserveLineBreaks = false, bool alignDrawingNumberUnderscores = false)
	{
		PdfCharInfo[] array = characters.ToArray();
		int[] array2 = new int[array.Length + 1];
		for (int i = 0; i < array.Length; i++)
		{
			array2[i + 1] = array2[i] + ((array[i].Unicode <= 65535 && char.IsWhiteSpace((char)array[i].Unicode)) ? 1 : 0);
		}
		List<Glyph> list = (from g in array.Select((PdfCharInfo character2, int index) => new Glyph(character2, index)).Where((Glyph g) =>
			{
				PdfCharInfo character2 = g.Character;
				return !character2.Degenerate && character2.Unicode != 0 && (character2.Unicode > 65535 || !char.IsWhiteSpace((char)character2.Unicode)) && character2.Cx >= region.X - 0.25 && character2.Cx <= region.X + region.Width + 0.25 && mediaHeight - character2.Cy >= region.Y - 0.25 && mediaHeight - character2.Cy <= region.Y + region.Height + 0.25;
			})
			orderby g.Character.Cy descending, g.Character.L
			select g).ToList();
		List<List<Glyph>> list2 = new List<List<Glyph>>();
		foreach (Glyph item in list)
		{
			PdfCharInfo c = item.Character;
			List<Glyph> list3 = list2.LastOrDefault((List<Glyph> r) => Math.Min(r[0].Character.T, c.T) - Math.Max(r[0].Character.B, c.B) >= Math.Min(r[0].Character.Height, c.Height) * 0.2);
			if (list3 == null)
			{
				list2.Add(new List<Glyph> { item });
			}
			else
			{
				list3.Add(item);
			}
		}
		if (alignDrawingNumberUnderscores)
		{
			AttachDrawingNumberUnderscores(list2);
		}
		List<string> list4 = new List<string>();
		foreach (List<Glyph> item2 in list2)
		{
			StringBuilder stringBuilder = new StringBuilder();
			Glyph glyph = null;
			foreach (Glyph item3 in item2.OrderBy((Glyph g) => g.Character.L))
			{
				PdfCharInfo character = item3.Character;
				if ((object)glyph != null)
				{
					Glyph glyph2 = glyph;
					int num = Math.Min(glyph2.Index, item3.Index);
					int num2 = Math.Max(glyph2.Index, item3.Index);
					if ((num2 > num + 1 && array2[num2] > array2[num + 1]) || character.L - glyph2.Character.R > Math.Max(3.0, Math.Min(glyph2.Character.Height, character.Height) * 0.9))
					{
						stringBuilder.Append(' ');
					}
				}
				if (character.Unicode <= 65535)
				{
					stringBuilder.Append((char)character.Unicode);
				}
				else if (character.Unicode <= 1114111)
				{
					stringBuilder.Append(char.ConvertFromUtf32((int)character.Unicode));
				}
				glyph = item3;
			}
			list4.Add(stringBuilder.ToString());
		}
		if (!preserveLineBreaks)
		{
			return Normalize(string.Join(" ", list4));
		}
		return string.Join("\n", list4.Select(Normalize));
	}

	private static void AttachDrawingNumberUnderscores(List<List<Glyph>> lines)
	{
		// PDF glyph boxes for an underscore can lie entirely below the line's letters.
		// Associate these detached separators with the closest aligned text baseline.
		var textLines = lines.Where(line => line.Any(g => g.Character.Unicode != '_'))
			.Select(line =>
			{
				PdfCharInfo reference = line.MaxBy(g => g.Character.Height)!.Character;
				return (Line: line, Bottom: reference.B, Height: reference.Height,
					Left: line.Min(g => g.Character.L), Right: line.Max(g => g.Character.R));
			}).ToArray();
		foreach (var line in lines.Where(line => line.All(g => g.Character.Unicode == '_')))
		{
			for (int index = line.Count - 1; index >= 0; index--)
			{
				Glyph glyph = line[index];
				PdfCharInfo separator = glyph.Character;
				List<Glyph>? bestLine = null;
				double bestDistance = double.PositiveInfinity;
				foreach (var target in textLines)
				{
					double offset = target.Bottom - separator.Cy;
					double distance = Math.Abs(offset);
					if (offset >= -0.2 * target.Height && offset <= 0.5 * target.Height &&
						separator.R >= target.Left - target.Height && separator.L <= target.Right + target.Height &&
						distance < bestDistance)
					{
						bestDistance = distance;
						bestLine = target.Line;
					}
				}
				if (bestLine != null)
				{
					bestLine.Add(glyph);
					line.RemoveAt(index);
				}
			}
		}
		lines.RemoveAll(line => line.Count == 0);
	}

	public static string Normalize(string value)
	{
		return Regex.Replace(value, "[\\s\\p{Cc}]+", " ").Trim();
	}

	public static int[] ParsePages(string input, int pageCount)
	{
		if (pageCount < 1 || string.IsNullOrWhiteSpace(input))
		{
			throw new FormatException("请输入页范围，例如 1-5,8。");
		}
		SortedSet<int> sortedSet = new SortedSet<int>();
		string[] array = input.Replace('，', ',').Split(',');
		for (int i = 0; i < array.Length; i++)
		{
			Match match = Regex.Match(array[i].Trim(), "^(\\d+)(?:\\s*-\\s*(\\d+))?$");
			if (!match.Success || !int.TryParse(match.Groups[1].Value, out var result))
			{
				throw new FormatException("页范围格式错误。");
			}
			int result2 = result;
			if (match.Groups[2].Success && !int.TryParse(match.Groups[2].Value, out result2))
			{
				throw new FormatException("页码过大。");
			}
			if (result < 1 || result2 < result || result2 > pageCount)
			{
				throw new FormatException($"页码必须在 1–{pageCount} 内，区间不能倒序。");
			}
			for (int j = result; j <= result2; j++)
			{
				sortedSet.Add(j - 1);
			}
		}
		return sortedSet.ToArray();
	}

	public static string FormatTitle(string template, IReadOnlyList<string> regions, int pageIndex)
	{
		if (string.IsNullOrWhiteSpace(template))
		{
			throw new FormatException("名称模板不能为空。");
		}
		string text = Regex.Replace(template, "\\{([^{}]+)\\}", "");
		if (text.Contains('{') || text.Contains('}'))
		{
			throw new FormatException("模板括号不完整。");
		}
		return Normalize(Regex.Replace(template, "\\{([^{}]+)\\}", (Match m) =>
		{
			if (m.Groups[1].Value == "页码")
			{
				return (pageIndex + 1).ToString(CultureInfo.InvariantCulture);
			}
			Match match = Regex.Match(m.Groups[1].Value, "^区域(\\d+)$");
			if (!match.Success || !int.TryParse(match.Groups[1].Value, out var result) || result < 1 || result > regions.Count)
			{
				throw new FormatException("未知模板字段：" + m.Value);
			}
			return regions[result - 1];
		}));
	}

	public static List<OutlineItem> CloneTree(IEnumerable<OutlineItem> items)
	{
		return items.Select((OutlineItem b) => b.Clone()).ToList();
	}
}
