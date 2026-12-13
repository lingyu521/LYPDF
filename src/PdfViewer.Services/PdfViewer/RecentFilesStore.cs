using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PdfViewer;

public sealed class RecentFilesStore
{
	public const int Capacity = 30;

	private static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
	{
		WriteIndented = true
	};

	private readonly string _filePath;

	private readonly List<RecentFileEntry> _items = new List<RecentFileEntry>();

	public static string DefaultPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "recent.json");

	public IReadOnlyList<RecentFileEntry> Items => _items;

	public int Count => _items.Count;

	public RecentFilesStore(string? filePath = null)
	{
		_filePath = filePath ?? DefaultPath;
	}

	public static RecentFilesStore Load(string? filePath = null)
	{
		RecentFilesStore recentFilesStore = new RecentFilesStore(filePath);
		try
		{
			if (!File.Exists(recentFilesStore._filePath))
			{
				return recentFilesStore;
			}
			List<RecentFileEntry> list = JsonSerializer.Deserialize<List<RecentFileEntry>>(File.ReadAllText(recentFilesStore._filePath), Opt);
			if (list == null)
			{
				return recentFilesStore;
			}
			foreach (RecentFileEntry item in list)
			{
				if (item != null && !string.IsNullOrWhiteSpace(item.Path))
				{
					item.Path = Normalize(item.Path);
					recentFilesStore._items.Add(item);
				}
			}
			recentFilesStore._items.Sort((RecentFileEntry a, RecentFileEntry b) => b.LastOpenedUtc.CompareTo(a.LastOpenedUtc));
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			recentFilesStore._items.RemoveAll(item => !seen.Add(item.Path));
			if (recentFilesStore._items.Count > Capacity)
			{
				recentFilesStore._items.RemoveRange(Capacity, recentFilesStore._items.Count - Capacity);
			}
		}
		catch
		{
		}
		return recentFilesStore;
	}

	private static string Normalize(string path)
	{
		path = path.Trim();
		try { return Path.GetFullPath(path); }
		catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return path; }
	}

	public void Push(string path, DateTime? nowUtc = null)
	{
		if (!string.IsNullOrWhiteSpace(path))
		{
			path = Normalize(path);
			_items.RemoveAll((RecentFileEntry e) => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
			_items.Insert(0, new RecentFileEntry
			{
				Path = path,
				LastOpenedUtc = (nowUtc ?? DateTime.UtcNow)
			});
			if (_items.Count > Capacity)
			{
				_items.RemoveRange(Capacity, _items.Count - Capacity);
			}
		}
	}

	public bool Remove(string path)
	{
		if (string.IsNullOrWhiteSpace(path)) return false;
		path = Normalize(path);
		return _items.RemoveAll((RecentFileEntry e) => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) > 0;
	}

	public void Clear()
	{
		_items.Clear();
	}

	public List<RecentFileEntry> Existing()
	{
		List<RecentFileEntry> list = new List<RecentFileEntry>(_items.Count);
		foreach (RecentFileEntry item in _items)
		{
			try
			{
				if (File.Exists(item.Path))
				{
					list.Add(item);
				}
			}
			catch
			{
			}
		}
		return list;
	}

	public void Save()
	{
		try
		{
			string directoryName = Path.GetDirectoryName(_filePath);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			File.WriteAllText(_filePath, JsonSerializer.Serialize(_items, Opt));
		}
		catch
		{
		}
	}
}
