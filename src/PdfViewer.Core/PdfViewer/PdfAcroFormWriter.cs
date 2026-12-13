using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PdfViewer;

public static class PdfAcroFormWriter
{
	public static Action<string>? OnLog;

	public static bool WriteNeedAppearancesFalse(string pdfPath)
	{
		try
		{
			byte[] array = File.ReadAllBytes(pdfPath);
			int num = LastIndexOfBytes(array, "startxref");
			if (num < 0)
			{
				Log("no startxref");
				return false;
			}
			long num2 = ReadLongAscii(array, num + 9);
			if (num2 < 0 || num2 >= array.Length)
			{
				Log("bad startxref");
				return false;
			}
			if (!TryParseXrefTable(array, (int)num2, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size))
			{
				Log("not a traditional xref table — skipping");
				return false;
			}
			if (!objOffsets.TryGetValue(rootObjNum, out var value))
			{
				Log("catalog not in xref");
				return false;
			}
			string text = ReadObjectString(array, (int)value);
			if (string.IsNullOrEmpty(text))
			{
				Log("catalog empty");
				return false;
			}
			using MemoryStream memoryStream = new MemoryStream();
			memoryStream.Write(array, 0, array.Length);
			if (array.Length != 0 && array[^1] != 10 && array[^1] != 13)
			{
				memoryStream.WriteByte(10);
			}
			SortedDictionary<int, long> sortedDictionary = new SortedDictionary<int, long>();
			string text2 = text;
			int num3 = FindKeyInString(text, "/AcroForm");
			if (num3 < 0)
			{
				if (FindKeyInString(text, "/NeedAppearances") >= 0)
				{
					return true;
				}
				text2 = InsertKeyInline(text, "AcroForm", "<< /NeedAppearances false >>");
				Log("injected inline /AcroForm << /NeedAppearances false >>");
			}
			else
			{
				int num4 = ExtractIndirectRefObj(text, "/AcroForm");
				if (num4 >= 0 && objOffsets.TryGetValue(num4, out var value2))
				{
					string text3 = ReadObjectString(array, (int)value2);
					if (string.IsNullOrEmpty(text3) || FindKeyInString(text3, "/NeedAppearances") >= 0)
					{
						Log("AcroForm already has /NeedAppearances — nothing to do");
						return true;
					}
					string text4 = InsertKeyInline(text3, "NeedAppearances", "false");
					long length = memoryStream.Length;
					byte[] bytes = Encoding.ASCII.GetBytes(text4 + "\n");
					memoryStream.Write(bytes, 0, bytes.Length);
					sortedDictionary[num4] = length;
					Log($"injected /NeedAppearances false into AcroForm obj#{num4}");
				}
				else
				{
					if (FindKeyInString(text, "/NeedAppearances") >= 0)
					{
						return true;
					}
					text2 = InsertIntoInlineAcroForm(text, num3);
					Log("inserted /NeedAppearances false into inline /AcroForm");
				}
			}
			if (text2 != text)
			{
				long length2 = memoryStream.Length;
				byte[] bytes2 = Encoding.ASCII.GetBytes(text2 + "\n");
				memoryStream.Write(bytes2, 0, bytes2.Length);
				sortedDictionary[rootObjNum] = length2;
			}
			long length3 = memoryStream.Length;
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append("xref\n");
			WriteXrefSubsections(stringBuilder, sortedDictionary);
			stringBuilder.Append("trailer\n<< /Size ").Append(size).Append(" /Root ")
				.Append(rootObjNum)
				.Append(" 0 R /Prev ")
				.Append(num2)
				.Append(" >>\nstartxref\n")
				.Append(length3)
				.Append("\n%%EOF");
			byte[] bytes3 = Encoding.ASCII.GetBytes(stringBuilder.ToString());
			memoryStream.Write(bytes3, 0, bytes3.Length);
			using (var output = new FileStream(pdfPath, FileMode.Create, FileAccess.Write, FileShare.None))
				memoryStream.WriteTo(output);
			return true;
		}
		catch (Exception ex)
		{
			Log("error: " + ex.Message);
			return false;
		}
	}

	private static string InsertKeyInline(string objStr, string key, string inlineValue)
	{
		int num = objStr.IndexOf("<<", StringComparison.Ordinal);
		if (num < 0)
		{
			return objStr;
		}
		return objStr.Substring(0, num + 2) + " /" + key + " " + inlineValue + objStr.Substring(num + 2);
	}

	private static string InsertIntoInlineAcroForm(string catStr, int acroIdx)
	{
		int num = catStr.IndexOf("<<", acroIdx, StringComparison.Ordinal);
		if (num < 0)
		{
			return catStr;
		}
		return catStr.Substring(0, num + 2) + " /NeedAppearances false" + catStr.Substring(num + 2);
	}

	private static bool TryParseXrefTable(byte[] pdf, int xrefOffset, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size)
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
				if (num + 18 > pdf.Length)
				{
					return false;
				}
				string text = Encoding.ASCII.GetString(pdf, num, Math.Min(20, pdf.Length - num));
				if (text.Length >= 18 && long.TryParse(text.Substring(0, 10), out var result) && text.Length > 17 && text[17] == 'n')
				{
					objOffsets[val + i] = result;
				}
				for (; num < pdf.Length && pdf[num] != 13 && pdf[num] != 10; num++)
				{
				}
				num = SkipLineEnd(pdf, num);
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

	private static void WriteXrefSubsections(StringBuilder sb, SortedDictionary<int, long> mods)
	{
		List<int> list = new List<int>(mods.Keys);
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
				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, sb);
				handler.AppendFormatted(mods[num + k], "D10");
				handler.AppendLiteral(" 00000 n \r\n");
				sb.Append(ref handler);
			}
		}
	}

	private static string ReadObjectString(byte[] pdf, int offset)
	{
		int num = FindKeywordFrom(pdf, offset, "endobj");
		if (num < 0)
		{
			return "";
		}
		return Encoding.ASCII.GetString(pdf, offset, num + 6 - offset);
	}

	private static string ReadDictString(byte[] pdf, int start)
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
		return Encoding.ASCII.GetString(pdf, start, num2 - start);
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

	private static bool MatchAt(byte[] pdf, int pos, string keyword)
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

	private static int SkipWs(byte[] pdf, int pos)
	{
		while (pos < pdf.Length && (pdf[pos] == 32 || pdf[pos] == 9 || pdf[pos] == 13 || pdf[pos] == 10))
		{
			pos++;
		}
		return pos;
	}

	private static int SkipLineEnd(byte[] pdf, int pos)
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

	private static bool TryReadInt(byte[] pdf, ref int pos, out int val)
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
		val = int.Parse(Encoding.ASCII.GetString(pdf, num, pos - num), CultureInfo.InvariantCulture);
		return true;
	}

	private static int FindKeywordFrom(byte[] pdf, int from, string keyword)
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

	private static int LastIndexOfBytes(byte[] pdf, string keyword)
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

	private static long ReadLongAscii(byte[] pdf, int pos)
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
		return long.Parse(Encoding.ASCII.GetString(pdf, num, pos - num), CultureInfo.InvariantCulture);
	}

	private static bool IsDelim(char c)
	{
		if (c != '(' && c != ')' && c != '<' && c != '>' && c != '[' && c != ']' && c != '{' && c != '}' && c != '/')
		{
			return c == '%';
		}
		return true;
	}

	private static void Log(string msg)
	{
		OnLog?.Invoke("[AcroForm] " + msg);
	}
}
