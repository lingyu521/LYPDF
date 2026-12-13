using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer;

public static class PdfOutlineWriter
{
	private class OutlineNode
	{
		public int Obj;

		public string Title = "";

		public int Page = -1;

		public List<OutlineNode> Children = new List<OutlineNode>();

		public int ParentObj;

		public int PrevObj;

		public int NextObj;

		public int Count;
	}

	public static Action<string>? OnLog;

	public static bool CanRewriteSimpleOutlines(byte[] pdf)
	{
		checked
		{
			try
			{
				int num = LastIndexOfBytes(pdf, "startxref");
				if (num < 0 || !TryParseXrefTable(pdf, (int)ReadLongAscii(pdf, num + 9), out Dictionary<int, long> objOffsets, out int rootObjNum, out int _))
				{
					return false;
				}
				string text = ReadObjectString(pdf, (int)objOffsets[rootObjNum]);
				int num2 = ExtractIndirectRefObj(text, "/Outlines");
				if (num2 < 0)
				{
					return !Regex.IsMatch(text, "/Outlines\\b");
				}
				Queue<int> queue = new Queue<int>();
				queue.Enqueue(num2);
				HashSet<int> hashSet = new HashSet<int>();
				while (queue.Count > 0)
				{
					int num3 = queue.Dequeue();
					if (!hashSet.Add(num3) || hashSet.Count > 10000 || !objOffsets.TryGetValue(num3, out var value))
					{
						return false;
					}
					string input = ReadObjectString(pdf, (int)value);
					input = Regex.Replace(input, "/Title\\s*(?:<[^>]*>|\\((?:\\\\.|[^\\\\)])*\\))", "");
					if (Regex.IsMatch(input, "/(?:A|C|F|SE)\\b|/Count\\s*-"))
					{
						return false;
					}
					if (Regex.IsMatch(input, "/Dest\\b") && !Regex.IsMatch(input, "/Dest\\s*\\[\\s*\\d+\\s+0\\s+R\\s*/Fit\\s*\\]"))
					{
						return false;
					}
					string[] array = new string[2] { "/First", "/Next" };
					foreach (string key in array)
					{
						int num4 = ExtractIndirectRefObj(input, key);
						if (num4 >= 0)
						{
							queue.Enqueue(num4);
						}
					}
				}
				return true;
			}
			catch
			{
				return false;
			}
		}
	}

	public static List<OutlineItem> ReadPageOutlines(byte[] pdf)
	{
		int num = LastIndexOfBytes(pdf, "startxref");
		Dictionary<int, long> offsets;
		List<int> pages;
		HashSet<int> visited;
		checked
		{
			if (num < 0 || !TryParseXrefTable(pdf, (int)ReadLongAscii(pdf, num + 9), out offsets, out int rootObjNum, out int _))
			{
				throw new IOException("书签交叉引用格式不受支持。");
			}
			string dict = ReadObjectString(pdf, (int)offsets[rootObjNum]);
			int num2 = ExtractIndirectRefObj(dict, "/Outlines");
			if (num2 < 0)
			{
				return new List<OutlineItem>();
			}
			pages = new List<int>();
			CollectPages(pdf, offsets, ExtractIndirectRefObj(dict, "/Pages"), pages);
			visited = new HashSet<int>();
			int num3 = ExtractIndirectRefObj(Read(num2), "/First");
			if (num3 >= 0)
			{
				return Chain(num3, 0);
			}
			return new List<OutlineItem>();
		}
		List<OutlineItem> Chain(int id, int depth)
		{
			if (depth > 64)
			{
				throw new IOException("书签层级过深。");
			}
			List<OutlineItem> list = new List<OutlineItem>();
			while (id >= 0)
			{
				if (!visited.Add(id) || visited.Count > 10000)
				{
					throw new IOException("书签存在循环或过于复杂。");
				}
				string text = Read(id);
				int num4 = FindKeyInString(text, "/Title");
				int page = -1;
				int i;
				for (i = num4 + 6; i < text.Length && char.IsWhiteSpace(text[i]); i++)
				{
				}
				string text2;
				if (num4 >= 0)
				{
					int num5 = i;
					text2 = DecodeOutlineTitle(text.Substring(num5, FindValueEnd(text, i) - num5));
				}
				else
				{
					text2 = "";
				}
				string title = text2;
				string input = Regex.Replace(text, "/Title\\s*(?:<[^>]*>|\\((?:\\\\.|[^\\\\)])*\\))", "");
				if (Regex.IsMatch(input, "/A\\b") && !Regex.IsMatch(input, "/S\\s*/GoTo\\b"))
				{
					throw new IOException("书签含外部动作，不能作为页面书签导出。");
				}
				Match match = Regex.Match(input, "/(?:Dest|D)\\s*\\[\\s*(\\d+)\\s+0\\s+R\\b");
				if (match.Success)
				{
					page = pages.IndexOf(int.Parse(match.Groups[1].Value));
				}
				else if (Regex.IsMatch(input, "/(?:Dest|D)\\b"))
				{
					throw new IOException("书签使用命名目标，当前导出暂不支持。");
				}
				int num6 = ExtractIndirectRefObj(text, "/First");
				list.Add(new OutlineItem
				{
					Title = title,
					Page = page,
					Children = ((num6 < 0) ? new List<OutlineItem>() : Chain(num6, depth + 1))
				});
				id = ExtractIndirectRefObj(text, "/Next");
			}
			return list;
		}
		string Read(int id)
		{
			if (!offsets.TryGetValue(id, out var value))
			{
				throw new IOException("书签引用无效。");
			}
			return ReadObjectString(pdf, checked((int)value));
		}
	}

	private static string DecodeOutlineTitle(string value)
	{
		byte[] array;
		if (value.StartsWith('<'))
		{
			array = Convert.FromHexString(Regex.Replace(value.Trim(new char[2] { '<', '>' }), "\\s", ""));
		}
		else
		{
			List<byte> list = new List<byte>();
			string text;
			if (value.Length < 2)
			{
				text = "";
			}
			else
			{
				text = value.Substring(1, value.Length - 1 - 1);
			}
			string text2 = text;
			for (int i = 0; i < text2.Length; i++)
			{
				char c = text2[i];
				if (c == '\\' && i + 1 < text2.Length)
				{
					c = text2[++i];
					if (c >= '0' && c <= '7')
					{
						int num = c - 48;
						for (int j = 1; j < 3; j++)
						{
							if (i + 1 >= text2.Length)
							{
								break;
							}
							char c2 = text2[i + 1];
							if (c2 < '0' || c2 > '7')
							{
								break;
							}
							num = num * 8 + text2[++i] - 48;
						}
						list.Add((byte)num);
						continue;
					}
					c = c switch
					{
						'n' => '\n', 
						'r' => '\r', 
						't' => '\t', 
						'b' => '\b', 
						'f' => '\f', 
						_ => c, 
					};
				}
				list.Add((byte)c);
			}
			array = list.ToArray();
		}
		if (array.Length < 2 || array[0] != 254 || array[1] != byte.MaxValue)
		{
			return Encoding.Latin1.GetString(array);
		}
		return Encoding.BigEndianUnicode.GetString(array, 2, array.Length - 2);
	}

	public static bool WriteOutlines(string pdfPath, List<OutlineItem>? bookmarks, int pageCount)
	{
		try
		{
			if (bookmarks == null)
			{
				bookmarks = new List<OutlineItem>();
			}
			if (HasPayload(bookmarks))
			{
				Log("portable bookmark payload requires BookmarkObjects.Write");
				return false;
			}
			byte[] array = File.ReadAllBytes(pdfPath);
			int num = LastIndexOfBytes(array, "startxref");
			if (num < 0)
			{
				Log("no startxref found");
				return false;
			}
			long num2 = ReadLongAscii(array, num + 9);
			if (num2 < 0 || num2 >= array.Length)
			{
				Log("bad startxref offset");
				return false;
			}
			if (!TryParseXrefTable(array, (int)num2, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size))
			{
				Log("not a traditional xref table (xref stream?) — skipping");
				return false;
			}
			if (!objOffsets.TryGetValue(rootObjNum, out var value))
			{
				Log("catalog object not in xref");
				return false;
			}
			string text = ReadObjectString(array, (int)value);
			if (string.IsNullOrEmpty(text))
			{
				Log("catalog object empty");
				return false;
			}
			int num3 = ExtractIndirectRefObj(text, "/Pages");
			if (num3 < 0)
			{
				Log("no /Pages in catalog");
				return false;
			}
			List<int> list = new List<int>();
			CollectPages(array, objOffsets, num3, list);
			if (list.Count != pageCount)
			{
				Log("page tree does not match page count");
				return false;
			}
			if (list.Count == 0)
			{
				Log("page tree empty — outline items will be written without /Dest (label only)");
			}
			else if (list.Count != pageCount)
			{
				Log($"page tree reports {list.Count} pages (expected {pageCount}) — using actual count for /Dest bounds");
			}
			int nextObj = size;
			OutlineNode outlineNode = new OutlineNode
			{
				Obj = nextObj++
			};
			foreach (OutlineItem bookmark in bookmarks)
			{
				outlineNode.Children.Add(BuildNode(bookmark, ref nextObj));
			}
			Link(outlineNode);
			using MemoryStream memoryStream = new MemoryStream();
			memoryStream.Write(array, 0, array.Length);
			if (array.Length != 0 && array[^1] != 10 && array[^1] != 13)
			{
				memoryStream.WriteByte(10);
			}
			SortedDictionary<int, long> sortedDictionary = new SortedDictionary<int, long>();
			List<OutlineNode> list2 = new List<OutlineNode>();
			CollectAll(outlineNode, list2);
			foreach (OutlineNode item in list2)
			{
				long length = memoryStream.Length;
				string value2 = BuildOutlineObject(item, list);
				byte[] bytes = Encoding.ASCII.GetBytes($"{item.Obj} 0 obj\n{value2}\nendobj\n");
				memoryStream.Write(bytes, 0, bytes.Length);
				sortedDictionary[item.Obj] = length;
			}
			string text2 = ReplaceOrInsertKey(text, "Outlines", $"{outlineNode.Obj} 0 R");
			long length2 = memoryStream.Length;
			byte[] bytes2 = Encoding.ASCII.GetBytes(text2 + "\n");
			memoryStream.Write(bytes2, 0, bytes2.Length);
			sortedDictionary[rootObjNum] = length2;
			long length3 = memoryStream.Length;
			int value3 = nextObj;
			StringBuilder stringBuilder = new StringBuilder();
			int num4 = LastIndexOfBytes(array, "trailer");
			int num5 = ExtractIndirectRefObj((num4 < 0) ? "" : ReadDictString(array, SkipWs(array, num4 + 7)), "/Info");
			stringBuilder.Append("xref\n");
			WriteXrefSubsections(stringBuilder, sortedDictionary);
			stringBuilder.Append("trailer\n<< /Size ").Append(value3).Append(" /Root ")
				.Append(rootObjNum)
				.Append(" 0 R /Prev ")
				.Append(num2)
				.Append((num5 > 0) ? (" /Info " + num5 + " 0 R") : "")
				.Append(" >>\nstartxref\n")
				.Append(length3)
				.Append("\n%%EOF");
			byte[] bytes3 = Encoding.ASCII.GetBytes(stringBuilder.ToString());
			memoryStream.Write(bytes3, 0, bytes3.Length);
			using (var output = new FileStream(pdfPath, FileMode.Create, FileAccess.Write, FileShare.None))
				memoryStream.WriteTo(output);
			Log($"wrote {list2.Count} outline objects (root obj#{outlineNode.Obj}), catalog updated obj#{rootObjNum}, xref@{length3}");
			return true;
		}
		catch (Exception ex)
		{
			Log("WriteOutlines error: " + ex.Message);
			return false;
		}
		static bool HasPayload(IEnumerable<OutlineItem> nodes)
		{
			return nodes.Any((OutlineItem n) => n.Payload != null || HasPayload(n.Children));
		}
	}

	private static OutlineNode BuildNode(OutlineItem b, ref int nextObj)
	{
		OutlineNode outlineNode = new OutlineNode
		{
			Title = (b.Title ?? ""),
			Page = b.Page
		};
		outlineNode.Obj = nextObj++;
		if (b.Children != null)
		{
			foreach (OutlineItem child in b.Children)
			{
				outlineNode.Children.Add(BuildNode(child, ref nextObj));
			}
		}
		return outlineNode;
	}

	private static void Link(OutlineNode parent)
	{
		int count = parent.Children.Count;
		for (int i = 0; i < count; i++)
		{
			OutlineNode outlineNode = parent.Children[i];
			outlineNode.ParentObj = parent.Obj;
			outlineNode.PrevObj = ((i > 0) ? parent.Children[i - 1].Obj : 0);
			outlineNode.NextObj = ((i < count - 1) ? parent.Children[i + 1].Obj : 0);
			Link(outlineNode);
		}
		if (count <= 0)
		{
			return;
		}
		int num = 0;
		foreach (OutlineNode child in parent.Children)
		{
			num += 1 + Descendants(child);
		}
		parent.Count = num;
	}

	private static int Descendants(OutlineNode n)
	{
		int num = 0;
		foreach (OutlineNode child in n.Children)
		{
			num += 1 + Descendants(child);
		}
		return num;
	}

	private static void CollectAll(OutlineNode n, List<OutlineNode> outList)
	{
		outList.Add(n);
		foreach (OutlineNode child in n.Children)
		{
			CollectAll(child, outList);
		}
	}

	private static string BuildOutlineObject(OutlineNode n, List<int> pageObjNums)
	{
		StringBuilder stringBuilder = new StringBuilder("<<");
		if (n.ParentObj == 0)
		{
			stringBuilder.Append(" /Type /Outlines");
			if (n.Children.Count > 0)
			{
				StringBuilder stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder3 = stringBuilder2;
				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
				handler.AppendLiteral(" /First ");
				handler.AppendFormatted(n.Children[0].Obj);
				handler.AppendLiteral(" 0 R");
				stringBuilder3.Append(ref handler);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder4 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
				handler.AppendLiteral(" /Last ");
				handler.AppendFormatted(n.Children[n.Children.Count - 1].Obj);
				handler.AppendLiteral(" 0 R");
				stringBuilder4.Append(ref handler);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder5 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder2);
				handler.AppendLiteral(" /Count ");
				handler.AppendFormatted(n.Count);
				stringBuilder5.Append(ref handler);
			}
		}
		else
		{
			stringBuilder.Append(" /Title ").Append(EncodePdfString(n.Title));
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder6 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
			handler.AppendLiteral(" /Parent ");
			handler.AppendFormatted(n.ParentObj);
			handler.AppendLiteral(" 0 R");
			stringBuilder6.Append(ref handler);
			if (n.PrevObj > 0)
			{
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder7 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
				handler.AppendLiteral(" /Prev ");
				handler.AppendFormatted(n.PrevObj);
				handler.AppendLiteral(" 0 R");
				stringBuilder7.Append(ref handler);
			}
			if (n.NextObj > 0)
			{
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder8 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
				handler.AppendLiteral(" /Next ");
				handler.AppendFormatted(n.NextObj);
				handler.AppendLiteral(" 0 R");
				stringBuilder8.Append(ref handler);
			}
			if (n.Children.Count > 0)
			{
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder9 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
				handler.AppendLiteral(" /First ");
				handler.AppendFormatted(n.Children[0].Obj);
				handler.AppendLiteral(" 0 R");
				stringBuilder9.Append(ref handler);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder10 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
				handler.AppendLiteral(" /Last ");
				handler.AppendFormatted(n.Children[n.Children.Count - 1].Obj);
				handler.AppendLiteral(" 0 R");
				stringBuilder10.Append(ref handler);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder11 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder2);
				handler.AppendLiteral(" /Count ");
				handler.AppendFormatted(n.Count);
				stringBuilder11.Append(ref handler);
			}
			if (n.Page >= 0 && n.Page < pageObjNums.Count)
			{
				int value = pageObjNums[n.Page];
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder12 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(20, 1, stringBuilder2);
				handler.AppendLiteral(" /Dest [ ");
				handler.AppendFormatted(value);
				handler.AppendLiteral(" 0 R /Fit ]");
				stringBuilder12.Append(ref handler);
			}
		}
		stringBuilder.Append(" >>");
		return stringBuilder.ToString();
	}

	private static void CollectPages(byte[] pdf, Dictionary<int, long> offs, int objNum, List<int> result, HashSet<int>? visited = null, int depth = 0)
	{
		if (visited == null)
		{
			visited = new HashSet<int>();
		}
		if (depth > 128 || visited.Count > 100000 || !visited.Add(objNum))
		{
			throw new IOException("页面树存在循环或过于复杂。");
		}
		if (!offs.TryGetValue(objNum, out var value))
		{
			return;
		}
		string text = ReadObjectString(pdf, (int)value);
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		int num = text.IndexOf("<<", StringComparison.Ordinal);
		if (num < 0)
		{
			return;
		}
		string text2 = ReadDictString(pdf, (int)value + num);
		int num2 = FindKeyInString(text2, "/Kids");
		if (num2 >= 0)
		{
			foreach (int item in ReadIndirectRefsInArray(text2, num2))
			{
				CollectPages(pdf, offs, item, result, visited, depth + 1);
			}
			return;
		}
		if (IsPageObject(text2))
		{
			result.Add(objNum);
		}
	}

	private static bool IsPageObject(string dict)
	{
		int num = FindKeyInString(dict, "/Type");
		if (num < 0)
		{
			return false;
		}
		int i;
		for (i = num + 5; i < dict.Length && char.IsWhiteSpace(dict[i]); i++)
		{
		}
		if (i + 5 <= dict.Length && dict.Substring(i, 5) == "/Page")
		{
			if (i + 5 < dict.Length)
			{
				return dict[i + 5] != 's';
			}
			return true;
		}
		return false;
	}

	private static List<int> ReadIndirectRefsInArray(string s, int from)
	{
		List<int> list = new List<int>();
		int num = s.IndexOf('[', from);
		if (num < 0)
		{
			return list;
		}
		num++;
		while (num < s.Length && s[num] != ']')
		{
			for (; num < s.Length && (s[num] == ' ' || s[num] == '\t' || s[num] == '\r' || s[num] == '\n'); num++)
			{
			}
			if (num < s.Length && s[num] == ']')
			{
				break;
			}
			if (num < s.Length && s[num] == 'R')
			{
				num++;
				continue;
			}
			int num2 = num;
			for (; num < s.Length && s[num] >= '0' && s[num] <= '9'; num++)
			{
			}
			if (num == num2)
			{
				num++;
				continue;
			}
			if (int.TryParse(s.Substring(num2, num - num2), out var result))
			{
				int i;
				for (i = num; i < s.Length && s[i] == ' '; i++)
				{
				}
				if (i < s.Length && s[i] >= '0' && s[i] <= '9')
				{
					int num3 = i;
					for (; i < s.Length && s[i] >= '0' && s[i] <= '9'; i++)
					{
					}
					if (int.TryParse(s.Substring(num3, i - num3), out var _))
					{
						int j;
						for (j = i; j < s.Length && s[j] == ' '; j++)
						{
						}
						if (j < s.Length && s[j] == 'R')
						{
							list.Add(result);
							num = j + 1;
							continue;
						}
					}
				}
			}
			num++;
		}
		return list;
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

	private static bool TryParseXrefTable(byte[] pdf, int xrefOffset, out Dictionary<int, long> objOffsets, out int rootObjNum, out int size, HashSet<int>? visited = null)
	{
		objOffsets = new Dictionary<int, long>();
		rootObjNum = -1;
		size = 0;
		if (visited == null)
		{
			visited = new HashSet<int>();
		}
		if (visited.Count >= 128 || !visited.Add(xrefOffset))
		{
			return false;
		}
		HashSet<int> hashSet = new HashSet<int>();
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
				int j;
				for (j = num; j < pdf.Length && pdf[j] != 13 && pdf[j] != 10 && j - num < 64; j++)
				{
				}
				if (j >= pdf.Length || j - num >= 64)
				{
					return false;
				}
				Match match = Regex.Match(Encoding.ASCII.GetString(pdf, num, j - num), "^\\s*(\\d{10})\\s+(\\d{5})\\s+([nf])\\s*$");
				if (!match.Success || !long.TryParse(match.Groups[1].Value, out var result))
				{
					return false;
				}
				if (match.Groups[3].Value == "n")
				{
					objOffsets[val + i] = result;
				}
				else
				{
					hashSet.Add(val + i);
				}
				num = SkipLineEnd(pdf, j);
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
		int num3 = ExtractInt(dict, "/Prev");
		if (num3 >= 0)
		{
			if (!TryParseXrefTable(pdf, num3, out Dictionary<int, long> objOffsets2, out int rootObjNum2, out int size2, visited))
			{
				return false;
			}
			foreach (KeyValuePair<int, long> item in objOffsets2)
			{
				if (!objOffsets.ContainsKey(item.Key) && !hashSet.Contains(item.Key))
				{
					objOffsets[item.Key] = item.Value;
				}
			}
			if (rootObjNum < 0)
			{
				rootObjNum = rootObjNum2;
			}
			if (size < 1)
			{
				size = size2;
			}
		}
		if (rootObjNum >= 0)
		{
			return size > 0;
		}
		return false;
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

	private static void Log(string msg)
	{
		OnLog?.Invoke("[Outlines] " + msg);
	}
}
