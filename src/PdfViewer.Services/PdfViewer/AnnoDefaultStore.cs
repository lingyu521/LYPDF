using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PdfViewer;

public static class AnnoDefaultStore
{
	private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LYPDF", "annodefaults.json");

	private static Dictionary<string, AnnoStyleDefault> _map = new Dictionary<string, AnnoStyleDefault>();

	private static bool _loaded;

	private static void EnsureLoaded()
	{
		if (_loaded)
		{
			return;
		}
		_loaded = true;
		try
		{
			if (File.Exists(FilePath))
			{
				Dictionary<string, AnnoStyleDefault> dictionary = JsonSerializer.Deserialize<Dictionary<string, AnnoStyleDefault>>(File.ReadAllText(FilePath));
				if (dictionary != null)
				{
					_map = dictionary;
				}
			}
		}
		catch
		{
		}
	}

	public static AnnoStyleDefault? Get(string type)
	{
		EnsureLoaded();
		if (!_map.TryGetValue(type, out AnnoStyleDefault value))
		{
			return null;
		}
		return value;
	}

	public static void Set(string type, AnnoStyleDefault style)
	{
		EnsureLoaded();
		_map[type] = style;
		Save();
	}

	private static void Save()
	{
		try
		{
			string directoryName = Path.GetDirectoryName(FilePath);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			byte[] contents = JsonSerializer.SerializeToUtf8Bytes(_map, new JsonSerializerOptions
			{
				WriteIndented = true
			});
			AtomicFile.Write(FilePath, contents);
		}
		catch
		{
		}
	}
}
