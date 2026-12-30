using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer;

public static class PdfPageLabels
{
	public static Action<string>? OnLog;

	public static string GetLabelForPage(List<PageLabelRule>? rules, int pageIndex)
	{
		if (rules == null || rules.Count == 0)
		{
			return (pageIndex + 1).ToString();
		}
		PageLabelRule pageLabelRule = null;
		foreach (PageLabelRule rule in rules)
		{
			if (rule.PageIndex <= pageIndex && (pageLabelRule == null || rule.PageIndex > pageLabelRule.PageIndex))
			{
				pageLabelRule = rule;
			}
		}
		if (pageLabelRule == null)
		{
			return (pageIndex + 1).ToString();
		}
		string text = pageLabelRule.Prefix ?? "";
		if (string.IsNullOrEmpty(pageLabelRule.Style))
		{
			return text;
		}
		int num = (pageLabelRule.Start ?? 1) + (pageIndex - pageLabelRule.PageIndex);
		if (num < 1)
		{
			num = 1;
		}
		return text + FormatNumber(num, pageLabelRule.Style);
	}

	public static List<PageLabelRule> Normalize(List<PageLabelRule>? rules, int pageCount)
	{
		if (rules == null || rules.Count == 0)
		{
			List<PageLabelRule> list = new List<PageLabelRule>();
			if (pageCount > 0)
			{
				list.Add(new PageLabelRule
				{
					PageIndex = 0,
					Style = "D",
					Start = 1
				});
			}
			return list;
		}
		Dictionary<int, PageLabelRule> dictionary = new Dictionary<int, PageLabelRule>();
		foreach (PageLabelRule rule in rules)
		{
			dictionary[rule.PageIndex] = rule;
		}
		List<PageLabelRule> list2 = dictionary.Values.OrderBy((PageLabelRule r) => r.PageIndex).ToList();
		List<PageLabelRule> list3 = new List<PageLabelRule>();
		for (int num = 0; num < list2.Count; num++)
		{
			list3.Add(list2[num]);
			bool flag = string.IsNullOrEmpty(list2[num].Style);
			int num2 = list2[num].PageIndex + 1;
			int num3 = ((num + 1 < list2.Count) ? list2[num + 1].PageIndex : int.MaxValue);
			if (flag && num2 < pageCount && num3 > num2)
			{
				list3.Add(new PageLabelRule
				{
					PageIndex = num2,
					Style = "D",
					Start = 1
				});
			}
		}
		if (list3.Count == 0 || list3[0].PageIndex > 0)
		{
			list3.Insert(0, new PageLabelRule
			{
				PageIndex = 0,
				Style = "D",
				Start = 1
			});
		}
		return list3;
	}

	public static List<PageLabelRule> ParseFromLabels(string[]? labels)
	{
		List<PageLabelRule> list = new List<PageLabelRule>();
		if (labels == null)
		{
			return list;
		}
		for (int i = 0; i < labels.Length; i++)
		{
			string text = labels[i] ?? "";
			if (!string.IsNullOrEmpty(text) && !(text == (i + 1).ToString()))
			{
				list.Add(new PageLabelRule
				{
					PageIndex = i,
					Prefix = text,
					Style = null
				});
			}
		}
		return list;
	}

	public static List<PageLabelRule>? ReadPageLabelsFromPdf(string pdfPath)
	{
		try
		{
			byte[] array = File.ReadAllBytes(pdfPath);
			int num = LastIndexOfBytes(array, "startxref");
			if (num < 0)
			{
				Log("read: no startxref");
				return null;
			}
			long num2 = ReadLongAscii(array, num + 9);
			if (num2 < 0 || num2 >= array.Length)
			{
				Log("read: bad startxref");
				return null;
			}
			Dictionary<int, long> dictionary = new Dictionary<int, long>();
			int num3 = -1;
			long num4 = num2;
			HashSet<long> hashSet = new HashSet<long>();
			Dictionary<int, long> objOffsets;
			int rootObjNum;
			int size;
			while (num4 > 0 && num4 < array.Length && hashSet.Add(num4) && TryParseXrefTable(array, (int)num4, out objOffsets, out rootObjNum, out size))
			{
				foreach (KeyValuePair<int, long> item in objOffsets)
				{
					if (!dictionary.ContainsKey(item.Key))
					{
						dictionary[item.Key] = item.Value;
					}
				}
				if (num3 < 0)
				{
					num3 = rootObjNum;
				}
				long num5 = FindPrevOffset(array, (int)num4);
				if (num5 < 0)
				{
					break;
				}
				num4 = num5;
			}
			if (num3 < 0)
			{
				Log("read: no root");
				return null;
			}
			if (!dictionary.TryGetValue(num3, out var value))
			{
				Log("read: no catalog offset");
				return null;
			}
			string text = ReadObjectString(array, (int)value);
			if (string.IsNullOrEmpty(text))
			{
				Log("read: catalog empty");
				return null;
			}
			int num6 = ExtractIndirectRefObj(text, "/PageLabels");
			string text2;
			if (num6 >= 0)
			{
				if (!dictionary.TryGetValue(num6, out var value2))
				{
					Log($"read: PageLabels obj#{num6} not in xref");
					return null;
				}
				text2 = ReadObjectString(array, (int)value2);
			}
			else
			{
				int num7 = FindKeyInString(text, "/PageLabels");
				if (num7 < 0)
				{
					Log("read: no /PageLabels in catalog");
					return null;
				}
				int i;
				for (i = num7 + 11; i < text.Length && char.IsWhiteSpace(text[i]); i++)
				{
				}
				if (i + 1 >= text.Length || text[i] != '<' || text[i + 1] != '<')
				{
					Log("read: /PageLabels not inline dict");
					return null;
				}
				int num8 = FindValueEnd(text, i);
				text2 = text.Substring(i, num8 - i);
			}
			if (string.IsNullOrEmpty(text2))
			{
				Log("read: PageLabels object empty");
				return null;
			}
			List<PageLabelRule> list = ParseNumsContent(text2);
			Log($"read: parsed {list.Count} page-label rules from /Nums");
			return list;
		}
		catch (Exception ex)
		{
			Log("ReadPageLabelsFromPdf error: " + ex.Message);
			return null;
		}
	}

	private static long FindPrevOffset(byte[] pdf, int xrefOffset)
	{
		int num = FindKeywordFrom(pdf, xrefOffset, "trailer");
		if (num < 0)
		{
			return -1L;
		}
		int pos = num + 7;
		pos = SkipWs(pdf, pos);
		if (pos + 1 >= pdf.Length || pdf[pos] != 60 || pdf[pos + 1] != 60)
		{
			return -1L;
		}
		string text = ReadDictString(pdf, pos);
		int num2 = FindKeyInString(text, "/Prev");
		if (num2 < 0)
		{
			return -1L;
		}
		int i;
		for (i = num2 + 5; i < text.Length && char.IsWhiteSpace(text[i]); i++)
		{
		}
		int j;
		for (j = i; j < text.Length && !char.IsWhiteSpace(text[j]) && !IsDelim(text[j]); j++)
		{
		}
		if (!long.TryParse(text.AsSpan(i, j - i), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			return -1L;
		}
		return result;
	}

	private static List<PageLabelRule> ParseNumsContent(string objStr)
	{
		List<PageLabelRule> list = new List<PageLabelRule>();
		int num = FindKeyInString(objStr, "/Nums");
		if (num < 0)
		{
			return list;
		}
		int i;
		for (i = num + 5; i < objStr.Length && char.IsWhiteSpace(objStr[i]); i++)
		{
		}
		if (i >= objStr.Length || objStr[i] != '[')
		{
			return list;
		}
		i++;
		while (i < objStr.Length)
		{
			for (; i < objStr.Length && char.IsWhiteSpace(objStr[i]); i++)
			{
			}
			if (i >= objStr.Length || objStr[i] == ']')
			{
				break;
			}
			int num2 = i;
			for (; i < objStr.Length && char.IsDigit(objStr[i]); i++)
			{
			}
			if (i == num2)
			{
				i++;
				continue;
			}
			int pageIndex = int.Parse(objStr.AsSpan(num2, i - num2), CultureInfo.InvariantCulture);
			for (; i < objStr.Length && char.IsWhiteSpace(objStr[i]); i++)
			{
			}
			if (i + 1 >= objStr.Length || objStr[i] != '<' || objStr[i + 1] != '<')
			{
				break;
			}
			int num3 = i;
			int num4 = FindValueEnd(objStr, i);
			string text = objStr.Substring(num3, num4 - num3);
			PageLabelRule pageLabelRule = new PageLabelRule
			{
				PageIndex = pageIndex,
				Start = null
			};
			int num5 = FindKeyInString(text, "/P");
			if (num5 >= 0)
			{
				int j;
				for (j = num5 + 2; j < text.Length && char.IsWhiteSpace(text[j]); j++)
				{
				}
				int num6 = FindValueEnd(text, j);
				pageLabelRule.Prefix = DecodePdfString(text.Substring(j, num6 - j));
			}
			int num7 = FindKeyInString(text, "/S");
			if (num7 >= 0)
			{
				int k;
				for (k = num7 + 2; k < text.Length && char.IsWhiteSpace(text[k]); k++)
				{
				}
				if (k < text.Length && text[k] == '/')
				{
					k++;
					int l;
					for (l = k; l < text.Length && !char.IsWhiteSpace(text[l]) && !IsDelim(text[l]); l++)
					{
					}
					pageLabelRule.Style = text.Substring(k, l - k);
				}
			}
			int num8 = ExtractInt(text, "/St");
			pageLabelRule.Start = ((num8 > 0) ? new int?(num8) : ((int?)null));
			list.Add(pageLabelRule);
			i = num4;
		}
		return list;
	}

	private static string DecodePdfString(string raw)
	{
		if (string.IsNullOrEmpty(raw) || raw.Length < 2)
		{
			return "";
		}
		raw = raw.Trim();
		if (raw[0] == '(')
		{
			StringBuilder stringBuilder = new StringBuilder();
			for (int i = 1; i < raw.Length; i++)
			{
				if (raw[i] == '\\' && i + 1 < raw.Length)
				{
					char c = raw[++i];
					switch (c)
					{
					case 'n':
						stringBuilder.Append('\n');
						continue;
					case 'r':
						stringBuilder.Append('\r');
						continue;
					case 't':
						stringBuilder.Append('\t');
						continue;
					case 'b':
						stringBuilder.Append('\b');
						continue;
					case 'f':
						stringBuilder.Append('\f');
						continue;
					case '(':
						stringBuilder.Append('(');
						continue;
					case ')':
						stringBuilder.Append(')');
						continue;
					case '\\':
						stringBuilder.Append('\\');
						continue;
					}
					if (c >= '0' && c <= '7')
					{
						int num = c - 48;
						for (int j = 1; j < 3; j++)
						{
							if (i + 1 >= raw.Length)
							{
								break;
							}
							if (raw[i + 1] < '0')
							{
								break;
							}
							if (raw[i + 1] > '7')
							{
								break;
							}
							num = num * 8 + (raw[++i] - 48);
						}
						stringBuilder.Append((char)num);
					}
					else
					{
						stringBuilder.Append(c);
					}
				}
				else
				{
					if (raw[i] == ')')
					{
						break;
					}
					stringBuilder.Append(raw[i]);
				}
			}
			return stringBuilder.ToString();
		}
		if (raw[0] == '<')
		{
			StringBuilder stringBuilder2 = new StringBuilder();
			for (int k = 1; k < raw.Length && raw[k] != '>'; k++)
			{
				if (!char.IsWhiteSpace(raw[k]))
				{
					stringBuilder2.Append(raw[k]);
				}
			}
			if (stringBuilder2.Length % 2 != 0)
			{
				stringBuilder2.Append('0');
			}
			byte[] array = new byte[stringBuilder2.Length / 2];
			for (int l = 0; l < array.Length; l++)
			{
				array[l] = byte.Parse(stringBuilder2.ToString(l * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
			}
			if (array.Length >= 2 && array[0] == 254 && array[1] == byte.MaxValue)
			{
				return Encoding.BigEndianUnicode.GetString(array, 2, array.Length - 2);
			}
			return Encoding.Latin1.GetString(array);
		}
		return raw;
	}

	public static bool WritePageLabels(string pdfPath, List<PageLabelRule>? rules, int pageCount)
	{
		try
		{
			var updated = WithPageLabels(File.ReadAllBytes(pdfPath), rules, pageCount);
			if (updated == null)
				return false;
			File.WriteAllBytes(pdfPath, updated);
			return true;
		}
		catch (Exception ex)
		{
			Log("WritePageLabels error: " + ex.Message);
			return false;
		}
	}

	/// <summary>Append the label revision in memory. The original bytes may belong to an undo frame.</summary>
	public static byte[]? WithPageLabels(byte[] array, List<PageLabelRule>? rules, int pageCount)
	{
		var suffix = LabelSuffix(array, rules, pageCount);
		if (suffix == null) return null;
		var result = GC.AllocateUninitializedArray<byte>(checked(array.Length + suffix.Length));
		array.CopyTo(result, 0);
		suffix.CopyTo(result, array.Length);
		return result;
	}

	internal static byte[]? LabelSuffix(ReadOnlySpan<byte> array, List<PageLabelRule>? rules, int pageCount)
	{
		try
		{
			int num = LastIndexOfBytes(array, "startxref");
			if (num < 0)
			{
				Log("no startxref found");
				return null;
			}
			long num2 = ReadLongAscii(array, num + 9);
			if (num2 < 0 || num2 >= array.Length)
			{
				Log("bad startxref offset");
				return null;
			}
			if (!TryParseXrefTable(array, (int)num2, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size))
			{
				Log("not a traditional xref table (xref stream?) — skipping");
				return null;
			}
			List<PageLabelRule> list = Normalize(rules, pageCount);
			string value = BuildNumsContent(list);
			int num3 = size;
			if (!objOffsets.TryGetValue(rootObjNum, out var value2))
			{
				Log("catalog object not in xref");
				return null;
			}
			string text = ReadObjectString(array, (int)value2);
			if (string.IsNullOrEmpty(text))
			{
				Log("catalog object empty");
				return null;
			}
			string valueRef = $"{num3} 0 R";
			string text2 = ReplaceOrInsertKey(text, "PageLabels", valueRef);
			long length = array.Length;
			string s = $"{num3} 0 obj\n{value}\nendobj\n";
			byte[] bytes = Encoding.ASCII.GetBytes(s);
			long length2 = length + bytes.Length;
			byte[] bytes2 = Encoding.ASCII.GetBytes(text2 + "\n");
			long length3 = length2 + bytes2.Length;
			int value3 = Math.Max(size, num3 + 1);
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append("xref\n");
			SortedDictionary<int, long> mods = new SortedDictionary<int, long>
			{
				[rootObjNum] = length2,
				[num3] = length
			};
			WriteXrefSubsections(stringBuilder, mods);
			stringBuilder.Append("trailer\n<< /Size ").Append(value3).Append(" /Root ")
				.Append(rootObjNum)
				.Append(" 0 R /Prev ")
				.Append(num2)
				.Append(" >>\nstartxref\n")
				.Append(length3)
				.Append("\n%%EOF");
			byte[] bytes3 = Encoding.ASCII.GetBytes(stringBuilder.ToString());
			var output = GC.AllocateUninitializedArray<byte>(checked(bytes.Length + bytes2.Length + bytes3.Length));
			bytes.CopyTo(output, 0);
			bytes2.CopyTo(output, bytes.Length);
			bytes3.CopyTo(output, bytes.Length + bytes2.Length);
			Log($"wrote {list.Count} page-label rules as obj#{num3}, catalog updated as obj#{rootObjNum}, xref@{length3}");
			return output;
		}
		catch (Exception ex)
		{
			Log("WritePageLabels error: " + ex.Message);
			return null;
		}
	}

	private static void WriteXrefSubsections(StringBuilder sb, SortedDictionary<int, long> mods)
	{
		List<int> list = mods.Keys.ToList();
		int j;
		for (int i = 0; i < list.Count; i += j)
		{
			int num = list[i];
			for (j = 1; i + j < list.Count && list[i + j] == num + j; j++)
			{
			}
			sb.Append(num).Append(' ').Append(j)
				.Append('\n');
			for (int k = 0; k < j; k++)
			{
				int key = num + k;
				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, sb);
				handler.AppendFormatted(mods[key], "D10");
				handler.AppendLiteral(" 00000 n\r\n");
				sb.Append(ref handler);
			}
		}
	}

	internal static string BuildNumsContent(List<PageLabelRule> rules)
	{
		StringBuilder stringBuilder = new StringBuilder("<< /Nums [");
		foreach (PageLabelRule rule in rules)
		{
			stringBuilder.Append(' ').Append(rule.PageIndex).Append(" <<");
			if (!string.IsNullOrEmpty(rule.Prefix))
			{
				stringBuilder.Append(" /P ").Append(EncodePdfString(rule.Prefix));
			}
			if (!string.IsNullOrEmpty(rule.Style))
			{
				stringBuilder.Append(" /S /").Append(rule.Style);
			}
			if (rule.Start.HasValue && rule.Start.Value != 1)
			{
				stringBuilder.Append(" /St ").Append(rule.Start.Value);
			}
			stringBuilder.Append(" >>");
		}
		stringBuilder.Append(" ] >>");
		return stringBuilder.ToString();
	}

	private static string ReplaceOrInsertKey(string objStr, string key, string valueRef)
	{
		string text = "/" + key;
		int num = FindKeyInString(objStr, text);
		if (num >= 0)
		{
			int i;
			for (i = num + text.Length; i < objStr.Length && char.IsWhiteSpace(objStr[i]); i++)
			{
			}
			int startIndex = FindValueEnd(objStr, i);
			return objStr.Substring(0, i) + " " + valueRef + objStr.Substring(startIndex);
		}
		int num2 = objStr.IndexOf("<<", StringComparison.Ordinal);
		if (num2 < 0)
		{
			throw new InvalidOperationException("no dict in object");
		}
		int num3 = num2 + 2;
		return objStr.Substring(0, num3) + " /" + key + " " + valueRef + objStr.Substring(num3);
	}

	private static bool TryParseXrefTable(ReadOnlySpan<byte> pdf, int xrefOffset, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size)
	{
		objOffsets = new Dictionary<int, long>();
		rootObjNum = -1;
		size = 0;
		int num = xrefOffset;
		if (!MatchAt(pdf, num, "xref"))
		{
			return false;
		}
		num += 4;
		num = SkipWs(pdf, num);
		while (num < pdf.Length && !MatchAt(pdf, num, "trailer") && !MatchAt(pdf, num, "startxref"))
		{
			if (!TryReadInt(pdf, ref num, out var val))
			{
				return false;
			}
			num = SkipWs(pdf, num);
			if (!TryReadInt(pdf, ref num, out var val2))
			{
				return false;
			}
			num = SkipLineEnd(pdf, num);
			for (int i = 0; i < val2; i++)
			{
				if (num + 20 > pdf.Length)
				{
					return false;
				}
				if (pdf[num + 17] == 'n' && long.TryParse(pdf.Slice(num, 10), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					objOffsets[val + i] = result;
				}
				num += 20;
			}
			num = SkipWs(pdf, num);
		}
		int num2 = FindKeywordFrom(pdf, num, "trailer");
		if (num2 < 0)
		{
			return false;
		}
		num = num2 + 7;
		num = SkipWs(pdf, num);
		if (num + 1 >= pdf.Length || pdf[num] != 60 || pdf[num + 1] != 60)
		{
			return false;
		}
		string dict = ReadDictString(pdf, num);
		rootObjNum = ExtractIndirectRefObj(dict, "/Root");
		size = ExtractInt(dict, "/Size");
		if (rootObjNum >= 0)
		{
			return size > 0;
		}
		return false;
	}

	private static string ReadObjectString(ReadOnlySpan<byte> pdf, int offset)
	{
		int num = FindKeywordFrom(pdf, offset, "endobj");
		if (num < 0)
		{
			return "";
		}
		return Encoding.ASCII.GetString(pdf.Slice(offset, num + 6 - offset));
	}

	private static string ReadDictString(ReadOnlySpan<byte> pdf, int start)
	{
		int num = 0;
		int num2 = start;
		while (num2 < pdf.Length - 1)
		{
			if (pdf[num2] == 60 && pdf[num2 + 1] == 60)
			{
				num++;
				num2 += 2;
			}
			else if (pdf[num2] == 62 && pdf[num2 + 1] == 62)
			{
				num--;
				num2 += 2;
				if (num == 0)
				{
					break;
				}
			}
			else
			{
				num2++;
			}
		}
		return Encoding.ASCII.GetString(pdf.Slice(start, num2 - start));
	}

	private static int ExtractIndirectRefObj(string dict, string key)
	{
		int num = FindKeyInString(dict, key);
		if (num < 0)
		{
			return -1;
		}
		int i;
		for (i = num + key.Length; i < dict.Length && char.IsWhiteSpace(dict[i]); i++)
		{
		}
		int j;
		for (j = i; j < dict.Length && !char.IsWhiteSpace(dict[j]) && !IsDelim(dict[j]); j++)
		{
		}
		if (!int.TryParse(dict.AsSpan(i, j - i), out var result))
		{
			return -1;
		}
		return result;
	}

	private static int ExtractInt(string dict, string key)
	{
		int num = FindKeyInString(dict, key);
		if (num < 0)
		{
			return -1;
		}
		int i;
		for (i = num + key.Length; i < dict.Length && char.IsWhiteSpace(dict[i]); i++)
		{
		}
		int j;
		for (j = i; j < dict.Length && !char.IsWhiteSpace(dict[j]) && !IsDelim(dict[j]); j++)
		{
		}
		if (!int.TryParse(dict.AsSpan(i, j - i), out var result))
		{
			return -1;
		}
		return result;
	}

	private static int FindKeyInString(string s, string keyToken)
	{
		int startIndex = 0;
		int num;
		while (true)
		{
			num = s.IndexOf(keyToken, startIndex, StringComparison.Ordinal);
			if (num < 0)
			{
				return -1;
			}
			int num2 = num + keyToken.Length;
			if (num2 >= s.Length)
			{
				return num;
			}
			char c = s[num2];
			if (char.IsWhiteSpace(c) || c == '<' || c == '[' || c == '(' || c == '/' || c == '>' || c == ')')
			{
				break;
			}
			startIndex = num + 1;
		}
		return num;
	}

	private static int FindValueEnd(string s, int start)
	{
		int i = start;
		if (i >= s.Length)
		{
			return i;
		}
		char c = s[i];
		if (c == '<' && i + 1 < s.Length && s[i + 1] == '<')
		{
			int num = 1;
			i += 2;
			while (i < s.Length && num > 0)
			{
				if (s[i] == '<' && i + 1 < s.Length && s[i + 1] == '<')
				{
					num++;
					i += 2;
				}
				else if (s[i] != '>' || i + 1 >= s.Length || s[i + 1] != '>')
				{
					i = ((s[i] != '(') ? (i + 1) : SkipString(s, i));
				}
				else
				{
					num--;
					i += 2;
				}
			}
			return i;
		}
		switch (c)
		{
		case '[':
		{
			int num5 = 1;
			i++;
			while (i < s.Length && num5 > 0)
			{
				if (s[i] == '(')
				{
					i = SkipString(s, i);
					continue;
				}
				if (s[i] == '[')
				{
					num5++;
				}
				else if (s[i] == ']')
				{
					num5--;
				}
				i++;
			}
			return i;
		}
		case '(':
			return SkipString(s, i);
		case '<':
			for (i++; i < s.Length && s[i] != '>'; i++)
			{
			}
			return i + 1;
		default:
		{
			int num2 = i;
			for (; i < s.Length && !IsDelim(s[i]) && !char.IsWhiteSpace(s[i]); i++)
			{
			}
			if (int.TryParse(s.AsSpan(num2, i - num2), out var result))
			{
				int j;
				for (j = i; j < s.Length && char.IsWhiteSpace(s[j]); j++)
				{
				}
				int num3 = j;
				for (; j < s.Length && !IsDelim(s[j]) && !char.IsWhiteSpace(s[j]); j++)
				{
				}
				if (int.TryParse(s.AsSpan(num3, j - num3), out result))
				{
					int k;
					for (k = j; k < s.Length && char.IsWhiteSpace(s[k]); k++)
					{
					}
					int num4 = k;
					for (; k < s.Length && !IsDelim(s[k]) && !char.IsWhiteSpace(s[k]); k++)
					{
					}
					if (s.AsSpan(num4, k - num4).SequenceEqual("R"))
					{
						return k;
					}
				}
			}
			return i;
		}
		}
	}

	private static int SkipString(string s, int start)
	{
		int num = 1;
		int num2 = start + 1;
		while (num2 < s.Length && num > 0)
		{
			if (s[num2] == '\\')
			{
				num2 += 2;
				continue;
			}
			if (s[num2] == '(')
			{
				num++;
			}
			else if (s[num2] == ')')
			{
				num--;
			}
			num2++;
		}
		return num2;
	}

	private static bool MatchAt(ReadOnlySpan<byte> pdf, int pos, string keyword)
	{
		if (pos + keyword.Length > pdf.Length)
		{
			return false;
		}
		for (int i = 0; i < keyword.Length; i++)
		{
			if (pdf[pos + i] != keyword[i])
			{
				return false;
			}
		}
		return true;
	}

	private static int SkipWs(ReadOnlySpan<byte> pdf, int pos)
	{
		while (pos < pdf.Length && (pdf[pos] == 32 || pdf[pos] == 9 || pdf[pos] == 13 || pdf[pos] == 10))
		{
			pos++;
		}
		return pos;
	}

	private static int SkipLineEnd(ReadOnlySpan<byte> pdf, int pos)
	{
		if (pos < pdf.Length && pdf[pos] == 13)
		{
			pos++;
		}
		if (pos < pdf.Length && pdf[pos] == 10)
		{
			pos++;
		}
		return pos;
	}

	private static bool TryReadInt(ReadOnlySpan<byte> pdf, ref int pos, out int val)
	{
		val = 0;
		int num = pos;
		while (pos < pdf.Length && pdf[pos] >= 48 && pdf[pos] <= 57)
		{
			pos++;
		}
		if (pos == num)
		{
			return false;
		}
		val = int.Parse(Encoding.ASCII.GetString(pdf.Slice(num, pos - num)), CultureInfo.InvariantCulture);
		return true;
	}

	private static int FindKeywordFrom(ReadOnlySpan<byte> pdf, int from, string keyword)
	{
		for (int i = from; i <= pdf.Length - keyword.Length; i++)
		{
			if (MatchAt(pdf, i, keyword))
			{
				return i;
			}
		}
		return -1;
	}

	private static int LastIndexOfBytes(ReadOnlySpan<byte> pdf, string keyword)
	{
		for (int num = pdf.Length - keyword.Length; num >= 0; num--)
		{
			if (MatchAt(pdf, num, keyword))
			{
				return num;
			}
		}
		return -1;
	}

	private static long ReadLongAscii(ReadOnlySpan<byte> pdf, int pos)
	{
		pos = SkipWs(pdf, pos);
		int num = pos;
		while (pos < pdf.Length && pdf[pos] >= 48 && pdf[pos] <= 57)
		{
			pos++;
		}
		if (pos == num)
		{
			return -1L;
		}
		return long.Parse(Encoding.ASCII.GetString(pdf.Slice(num, pos - num)), CultureInfo.InvariantCulture);
	}

	private static bool IsDelim(char c)
	{
		if (c != '(' && c != ')' && c != '<' && c != '>' && c != '[' && c != ']' && c != '{' && c != '}' && c != '/')
		{
			return c == '%';
		}
		return true;
	}

	private static string EncodePdfString(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return "()";
		}
		bool flag = true;
		string text2 = text;
		for (int i = 0; i < text2.Length; i++)
		{
			if (text2[i] >= '\u0080')
			{
				flag = false;
				break;
			}
		}
		if (flag)
		{
			StringBuilder stringBuilder = new StringBuilder("(");
			text2 = text;
			foreach (char c in text2)
			{
				if (c == '(' || c == ')' || c == '\\')
				{
					stringBuilder.Append('\\');
				}
				stringBuilder.Append(c);
			}
			stringBuilder.Append(')');
			return stringBuilder.ToString();
		}
		StringBuilder stringBuilder2 = new StringBuilder("<FEFF");
		text2 = text;
		foreach (char c2 in text2)
		{
			int num = c2;
			stringBuilder2.Append(num.ToString("X4"));
		}
		stringBuilder2.Append('>');
		return stringBuilder2.ToString();
	}

	private static string FormatNumber(int n, string? style)
	{
		return style switch
		{
			"D" => n.ToString(CultureInfo.InvariantCulture), 
			"R" => ToRoman(n, upper: true), 
			"r" => ToRoman(n, upper: false), 
			"A" => ToAlpha(n, upper: true), 
			"a" => ToAlpha(n, upper: false), 
			_ => n.ToString(CultureInfo.InvariantCulture), 
		};
	}

	private static string ToRoman(int num, bool upper)
	{
		if (num < 1)
		{
			num = 1;
		}
		(int, string)[] array = new (int, string)[13]
		{
			(1000, "M"),
			(900, "CM"),
			(500, "D"),
			(400, "CD"),
			(100, "C"),
			(90, "XC"),
			(50, "L"),
			(40, "XL"),
			(10, "X"),
			(9, "IX"),
			(5, "V"),
			(4, "IV"),
			(1, "I")
		};
		StringBuilder stringBuilder = new StringBuilder();
		(int, string)[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			var (num2, value) = array2[i];
			while (num >= num2)
			{
				stringBuilder.Append(value);
				num -= num2;
			}
		}
		if (!upper)
		{
			return stringBuilder.ToString().ToLowerInvariant();
		}
		return stringBuilder.ToString();
	}

	private static string ToAlpha(int num, bool upper)
	{
		if (num < 1)
		{
			num = 1;
		}
		StringBuilder stringBuilder = new StringBuilder();
		while (num > 0)
		{
			num--;
			stringBuilder.Insert(0, (char)(65 + num % 26));
			num /= 26;
		}
		if (!upper)
		{
			return stringBuilder.ToString().ToLowerInvariant();
		}
		return stringBuilder.ToString();
	}

	private static void Log(string msg)
	{
		OnLog?.Invoke("[PageLabels] " + msg);
	}
}
