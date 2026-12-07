using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PdfViewer.Ocr;

namespace PdfViewer.Drawings;

public static class DrawingFieldText
{
	public static string NormalizeRecognizedValue(string fieldKey, string value)
	{
		value = NormalizeParentheses(value);
		return fieldKey switch
		{
			"drawingNumber" => Regex.Replace(value, @"\s+", ""),
			"revision" when value.Trim() == "I" => "1",
			_ => value
		};
	}

	public static bool ContainsFieldCaption(string fieldKey, string value)
	{
		if ((!(fieldKey == "drawingNumber") && !(fieldKey == "drawingTitle")))
		{
			return false;
		}
		string text = Regex.Replace(value, "\\s+", "").ToLowerInvariant();
		bool flag = text.Contains("originalsheetsize") || text.Contains("projectlocator") || text.Contains("项目定位码");
		if (!flag)
		{
			bool flag2;
			switch (text)
			{
			case "图名":
			case "图号":
			case "drawingtitle":
			case "drawingnumber":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		return flag;
	}

	public static bool SameRecognizedText(string left, string right)
	{
		return ComparisonText(left) == ComparisonText(right);
	}

	private static string NormalizeParentheses(string value) => value.Replace('（', '(').Replace('）', ')');

	private static string ComparisonText(string value)
	{
		return Regex.Replace(NormalizeParentheses(OcrTextQuality.NormalizeField(value)), "\\s+", "").Replace('‒', '-').Replace('–', '-')
			.Replace('—', '-')
			.Replace('−', '-')
			.Replace('－', '-');
	}

	public static string JoinWrappedLines(string raw)
	{
		string[] array = (from line in Regex.Split(raw, "\\r\\n|[\\r\\n\\u0085\\u2028\\u2029]").Select(RegionBookmarkText.Normalize)
			where line.Length > 0
			select line).ToArray();
		StringBuilder stringBuilder = new StringBuilder();
		string[] array2 = array;
		string text;
		for (int num = 0; num < array2.Length; stringBuilder.Append(text), num++)
		{
			text = array2[num];
			if (stringBuilder.Length <= 0)
			{
				continue;
			}
			string input = stringBuilder.ToString();
			int index = stringBuilder.Length - 1;
			if (index > 0 && char.IsLowSurrogate(stringBuilder[index]))
				index--;
			Rune runeAt = Rune.GetRuneAt(input, index);
			Rune runeAt2 = Rune.GetRuneAt(text, 0);
			if (Cjk(runeAt.Value) && Cjk(runeAt2.Value))
			{
				continue;
			}
			if (!"(（《【“‘".Contains(stringBuilder[stringBuilder.Length - 1]) && !"，。；：、！？)）》】”’".Contains(text[0]))
			{
				if (stringBuilder[stringBuilder.Length - 1] != '-')
				{
					stringBuilder.Append(' ');
				}
			}
		}
		return stringBuilder.ToString();
	}

	private static bool Cjk(int value) => value is
		(>= 12352 and <= 12543) or (>= 13312 and <= 40959) or
		(>= 44032 and <= 55215) or (>= 63744 and <= 64255) or
		(>= 131072 and <= 205743);
}
