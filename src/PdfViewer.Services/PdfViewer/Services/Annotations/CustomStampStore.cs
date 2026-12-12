using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfViewer.Annotations;

namespace PdfViewer.Services.Annotations;

public static class CustomStampStore
{
	private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LYPDF", "stamps");

	public static List<AnnotSpec> Load(string? folder = null)
	{
		if (folder == null)
		{
			folder = DirectoryPath;
		}
		List<AnnotSpec> list = new List<AnnotSpec>();
		if (!Directory.Exists(folder))
		{
			return list;
		}
		foreach (string item in Directory.EnumerateFiles(folder, "*.json").Take(100))
		{
			try
			{
				if (new FileInfo(item).Length <= 100663296)
				{
					List<AnnotSpec> items = AnnotationClipboard.Decode(File.ReadAllText(item)).Items;
					if (items.Count == 1 && items[0].Type == "stamp")
					{
						list.Add(items[0]);
					}
				}
			}
			catch
			{
			}
		}
		return list.OrderBy((AnnotSpec s) => s.StampLabel, StringComparer.CurrentCulture).ToList();
	}

	public static void Save(AnnotSpec spec, string? folder = null)
	{
		if (folder == null)
		{
			folder = DirectoryPath;
		}
		string s = AnnotationClipboard.Encode(new AnnotSpec[1] { spec });
		Directory.CreateDirectory(folder);
		AtomicFile.Write(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json"), Encoding.UTF8.GetBytes(s));
	}
}
