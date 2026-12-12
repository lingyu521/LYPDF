using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Services.Annotations;

public static class StampFolderCatalog
{
	public static string[] Files(string folder)
	{
		if (!Directory.Exists(folder))
		{
			return Array.Empty<string>();
		}
		HashSet<string> supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".jpg", ".jpeg", ".png", ".bmp" };
		return (from f in Directory.EnumerateFiles(folder)
			where supported.Contains(Path.GetExtension(f))
			select f).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToArray();
	}
}
