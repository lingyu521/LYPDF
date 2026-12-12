using System.Globalization;

namespace PdfViewer.Ocr;

public static class OcrTextQuality
{
	public static string NormalizeField(string value)
	{
		return RegionBookmarkText.Normalize(value).Replace('‐', '-').Replace('‑', '-');
	}

	public static bool Usable(string? value)
	{
		return Check(value, rejectRepeatedHan: true);
	}

	public static bool HasReadableCharacters(string? value)
	{
		return Check(value, rejectRepeatedHan: false);
	}

	private static bool Check(string? value, bool rejectRepeatedHan)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		char c = '\0';
		foreach (char c2 in value)
		{
			if (!char.IsWhiteSpace(c2))
			{
				num3++;
				if (char.IsLetterOrDigit(c2))
				{
					num++;
				}
				if (c2 == '\ufffd' || char.IsControl(c2) || char.GetUnicodeCategory(c2) == UnicodeCategory.PrivateUse)
				{
					num2++;
				}
				if (rejectRepeatedHan && c2 == c && c2 >= '一' && c2 <= '鿿')
				{
					return false;
				}
				c = c2;
			}
		}
		if (num3 > 0 && num > 0)
		{
			return num2 * 10 <= num3;
		}
		return false;
	}
}
