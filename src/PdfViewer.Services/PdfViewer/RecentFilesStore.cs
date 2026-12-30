using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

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
		var store = new RecentFilesStore(filePath);
		try { store.ReadItems(); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
		return store;
	}

	private bool _pending;

	public void Refresh()
	{
		if (_pending) return;
		var latest = new RecentFilesStore(_filePath);
		try { latest.ReadItems(); }
		catch (FileNotFoundException) { }
		catch (DirectoryNotFoundException) { }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return; }
		_items.Clear();
		_items.AddRange(latest.Items);
	}

	public bool TryClearHistory()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_filePath))!);
			using var gate = EnterWriteGate();
			new RecentFilesStore(_filePath).Write();
			_items.Clear();
			_pending = false;
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
	}

	private void ReadItems()
	{
		using var input = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
		var entries = JsonSerializer.Deserialize<List<RecentFileEntry>>(input, Opt);
		if (entries == null) return;
		foreach (var entry in entries)
		{
			if (entry == null || string.IsNullOrWhiteSpace(entry.Path)) continue;
			entry.Path = Normalize(entry.Path);
			_items.Add(entry);
		}
		_items.Sort((a, b) => b.LastOpenedUtc.CompareTo(a.LastOpenedUtc));
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		_items.RemoveAll(item => !seen.Add(item.Path));
		if (_items.Count > Capacity)
			_items.RemoveRange(Capacity, _items.Count - Capacity);
	}

	// Other windows may have changed the list since this window opened. Read
	// and update it under one cross-process lock, without reviving stale entries.
	public bool Remember(string path)
	{
		if (string.IsNullOrWhiteSpace(path)) return false;
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_filePath))!);
			using var gate = EnterWriteGate();
			var latest = new RecentFilesStore(_filePath);
			try { latest.ReadItems(); }
			catch (FileNotFoundException) { }
			latest.Push(path);
			latest.Write();
			_items.Clear();
			_items.AddRange(latest.Items);
			_pending = false;
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			// Do not overwrite a temporarily unreadable or damaged file.
			Push(path);
			return false;
		}
	}

	private FileStream EnterWriteGate()
	{
		for (int retry = 0; ; retry++)
		{
			try { return new FileStream(_filePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
			catch (IOException) when (retry < 3) { Thread.Sleep(10); }
		}
	}

	private void Write() => AtomicFile.Write(_filePath, JsonSerializer.SerializeToUtf8Bytes(_items, Opt));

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
			_pending = true;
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
		_pending = true;
		return _items.RemoveAll((RecentFileEntry e) => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) > 0;
	}

	public void Clear()
	{
		_pending = true;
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
			string? directoryName = Path.GetDirectoryName(_filePath);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			using var gate = EnterWriteGate();
			Write();
			_pending = false;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
	}
}
