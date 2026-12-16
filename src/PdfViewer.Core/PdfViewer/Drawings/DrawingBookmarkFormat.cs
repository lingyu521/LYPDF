using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Drawings;

public static class DrawingBookmarkFormat
{
	public const string DefaultSeparator = "_";

	public const int MaximumFormatLength = 512;

	public const int MaximumFieldTokens = 32;

	public static string[] ReferencedFields(string format, IEnumerable<string> knownKeys)
	{
		DrawingTemplateRules.ValidateFormat(format, knownKeys);
		return (from match in Regex.Matches(format, "\\{([A-Za-z][A-Za-z0-9_]*)\\}")
			select match.Groups[1].Value into key
			where key != "page"
			select key).Distinct(StringComparer.Ordinal).ToArray();
	}

	public static string Compose(IReadOnlyList<string> keys, string separator)
	{
		ArgumentNullException.ThrowIfNull(keys, "keys");
		ArgumentNullException.ThrowIfNull(separator, "separator");
		if (separator.Length > 512 || separator.IndexOfAny(new char[2] { '{', '}' }) >= 0)
		{
			throw new ArgumentException("The separator cannot contain format braces or exceed 512 characters.", "separator");
		}
		if (!ValidTokenCounts(keys))
		{
			throw new ArgumentException("Use at most 32 field tokens and one page token.", "keys");
		}
		if (keys.Count == 0)
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder();
		foreach (string key in keys)
		{
			if (!IsKey(key))
			{
				throw new ArgumentException("Invalid drawing format field key.", "keys");
			}
			if (stringBuilder.Length > 0)
			{
				stringBuilder.Append(separator);
			}
			stringBuilder.Append('{').Append(key).Append('}');
			if (stringBuilder.Length > 512)
			{
				throw new ArgumentException("The drawing bookmark format exceeds 512 characters.", "keys");
			}
		}
		return stringBuilder.ToString();
	}

	public static bool TryDecompose(string format, out string[] keys, out string separator)
	{
		keys = Array.Empty<string>();
		separator = DefaultSeparator;
		if (format == null || format.Length > 512)
		{
			return false;
		}
		if (format.Length == 0)
		{
			return true;
		}
		List<string> list = new List<string>();
		string text = null;
		int num = 0;
		while (num < format.Length)
		{
			if (format[num] != '{')
			{
				return false;
			}
			int num2 = format.IndexOf('}', num + 1);
			if (num2 < 0)
			{
				return false;
			}
			int num3 = num + 1;
			string text2 = format.Substring(num3, num2 - num3);
			if (!IsKey(text2))
			{
				return false;
			}
			list.Add(text2);
			if (list.Count > 33)
			{
				return false;
			}
			num = num2 + 1;
			if (num == format.Length)
			{
				break;
			}
			int num4 = format.IndexOf('{', num);
			if (num4 < 0)
			{
				return false;
			}
			num3 = num;
			string text3 = format.Substring(num3, num4 - num3);
			if (text3.Contains('}'))
			{
				return false;
			}
			if (text == null)
			{
				text = text3;
			}
			else if (!StringComparer.Ordinal.Equals(text, text3))
			{
				return false;
			}
			num = num4;
		}
		if (!ValidTokenCounts(list))
		{
			return false;
		}
		keys = list.ToArray();
		separator = text ?? DefaultSeparator;
		return true;
	}

	private static bool ValidTokenCounts(IReadOnlyList<string> keys)
	{
		if (keys.Count > 33)
		{
			return false;
		}
		int num = 0;
		foreach (string key in keys)
		{
			if (key == "page")
			{
				num++;
			}
		}
		if (num <= 1)
		{
			return keys.Count - num <= 32;
		}
		return false;
	}

	private static bool IsKey(string? key)
	{
		bool flag = key == null;
		if (!flag)
		{
			int length = key.Length;
			bool flag2 = ((length < 1 || length > 40));
			flag = flag2;
		}
		if (flag || !IsAsciiLetter(key[0]))
		{
			return false;
		}
		foreach (char c in key)
		{
			if (!IsAsciiLetter(c) && (c < '0' || c > '9') && c != '_')
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsAsciiLetter(char character)
	{
		switch (character)
		{
		case 'A':
		case 'B':
		case 'C':
		case 'D':
		case 'E':
		case 'F':
		case 'G':
		case 'H':
		case 'I':
		case 'J':
		case 'K':
		case 'L':
		case 'M':
		case 'N':
		case 'O':
		case 'P':
		case 'Q':
		case 'R':
		case 'S':
		case 'T':
		case 'U':
		case 'V':
		case 'W':
		case 'X':
		case 'Y':
		case 'Z':
		case 'a':
		case 'b':
		case 'c':
		case 'd':
		case 'e':
		case 'f':
		case 'g':
		case 'h':
		case 'i':
		case 'j':
		case 'k':
		case 'l':
		case 'm':
		case 'n':
		case 'o':
		case 'p':
		case 'q':
		case 'r':
		case 's':
		case 't':
		case 'u':
		case 'v':
		case 'w':
		case 'x':
		case 'y':
		case 'z':
			return true;
		default:
			return false;
		}
	}
}
