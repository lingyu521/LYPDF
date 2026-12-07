using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfViewer.Localization;

namespace PdfViewer.WinUI.Dialogs;

internal static class TabularClipboard
{
	internal const int MaxCharacters = 2097152;

	internal const int MaxCells = 50000;

	internal static string Format(IEnumerable<IReadOnlyList<string>> rows, char separator = '\t')
	{
		return string.Join("\r\n", rows.Select((IReadOnlyList<string> row) => string.Join(separator, row.Select((string text) => (text.IndexOfAny(new char[4] { separator, '\r', '\n', '"' }) < 0) ? text : ("\"" + text.Replace("\"", "\"\"") + "\"")))));
	}

	internal static IReadOnlyList<IReadOnlyList<string>> Parse(string text)
	{
		if (text.Length > 2097152)
		{
			throw new InvalidDataException(UiText.L("表格剪贴板内容过大，请分批粘贴。"));
		}
		List<IReadOnlyList<string>> list = new List<IReadOnlyList<string>>();
		List<string> row = new List<string>();
		StringBuilder cell = new StringBuilder();
		bool flag = false;
		bool closed = false;
		bool flag2 = false;
		int cells = 0;
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			flag2 = false;
			if (flag)
			{
				if (c == '"')
				{
					if (i + 1 < text.Length && text[i + 1] == '"')
					{
						cell.Append('"');
						i++;
					}
					else
					{
						flag = false;
						closed = true;
					}
				}
				else
				{
					cell.Append(c);
				}
				continue;
			}
			bool flag3;
			switch (c)
			{
			case '\t':
				EndCell();
				continue;
			case '\n':
			case '\r':
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			if (flag3)
			{
				EndCell();
				list.Add(row);
				row = new List<string>();
				if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
				{
					i++;
				}
				flag2 = true;
			}
			else
			{
				if (closed)
				{
					throw new InvalidDataException(UiText.L("剪贴板表格的引号格式无效。"));
				}
				if (c == '"' && cell.Length == 0)
				{
					flag = true;
				}
				else
				{
					cell.Append(c);
				}
			}
		}
		if (flag)
		{
			throw new InvalidDataException(UiText.L("剪贴板表格的引号格式无效。"));
		}
		if (!flag2)
		{
			EndCell();
			list.Add(row);
		}
		int width = list.Max((IReadOnlyList<string> values) => values.Count);
		if ((long)width * (long)list.Count > 50000)
		{
			throw new InvalidDataException(UiText.L("表格剪贴板内容过大，请分批粘贴。"));
		}
		return ((IEnumerable<IReadOnlyList<string>>)list).Select((Func<IReadOnlyList<string>, IReadOnlyList<string>>)((IReadOnlyList<string> values) => values.Concat(Enumerable.Repeat("", width - values.Count)).ToArray())).ToArray();
		void EndCell()
		{
			if (++cells > 50000)
			{
				throw new InvalidDataException(UiText.L("表格剪贴板内容过大，请分批粘贴。"));
			}
			row.Add(cell.ToString());
			cell.Clear();
			closed = false;
		}
	}
}
