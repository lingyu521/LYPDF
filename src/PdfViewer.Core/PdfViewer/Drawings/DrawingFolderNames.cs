using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PdfViewer.Drawings;

public static class DrawingFolderNames
{
	public static IReadOnlyList<string> Validate(string name)
	{
		List<string> list = new List<string>();
		if (string.IsNullOrWhiteSpace(name) || name.Length == 4 || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
			list.Add("emptyName");
		if (name.Length > 255)
		{
			list.Add("nameTooLong");
		}
		if (name.Any((char c) => c < ' ' || "<>:\"/\\|?*".Contains(c)))
		{
			list.Add("invalidCharacters");
		}
		if (name.EndsWith(' ') || name.EndsWith('.') || name.EndsWith(" .pdf", StringComparison.OrdinalIgnoreCase) || name.EndsWith("..pdf", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("trailingSpaceOrDot");
		}
		if (Regex.IsMatch(name.Split('.')[0].TrimEnd(new char[2] { ' ', '.' }), "^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
		{
			list.Add("reservedName");
		}
		return list;
	}
}
