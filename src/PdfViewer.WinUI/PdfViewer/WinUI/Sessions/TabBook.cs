using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace PdfViewer.WinUI.Sessions;

public sealed class TabBook
{
	public const int MaxTabs = 20;

	private readonly List<TabSession> _list = new List<TabSession>();

	public IReadOnlyList<TabSession> Sessions => _list;

	public TabSession? Active { get; set; }

	public int Count => _list.Count;

	public bool IsFull => _list.Count >= 20;

	public int IndexOf(TabSession s)
	{
		return _list.IndexOf(s);
	}

	public bool Move(TabSession session, int index)
	{
		int num = _list.IndexOf(session);
		if (num < 0 || index < 0 || index >= _list.Count || num == index)
		{
			return false;
		}
		_list.RemoveAt(num);
		_list.Insert(index, session);
		return true;
	}

	public TabSession? FindByPath(string path)
	{
		if (string.IsNullOrWhiteSpace(path)) return null;
		try { path = Path.GetFullPath(path); }
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
		return _list.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase));
	}

	public bool TryActivateExisting(string path, out TabSession? existing)
	{
		existing = FindByPath(path);
		if (existing != null)
		{
			Active = existing;
			return true;
		}
		return false;
	}

	internal Action<Exception>? ReportHistoryFailure { get; set; }

	public TabSession Add(TabSession s)
	{
		if (ReportHistoryFailure != null) s.Undo.StateNotificationFailed += ReportHistoryFailure;
		_list.Add(s);
		Active = s;
		return s;
	}

	public TabSession? Close(TabSession s)
	{
		int num = _list.IndexOf(s);
		if (num < 0)
		{
			return Active;
		}
		_list.RemoveAt(num);
		if (ReportHistoryFailure != null) s.Undo.StateNotificationFailed -= ReportHistoryFailure;
		if (Active == s)
		{
			if (_list.Count == 0)
			{
				Active = null;
			}
			else
			{
				Active = _list[Math.Min(num, _list.Count - 1)];
			}
		}
		return Active;
	}

	public TabSession? Next()
	{
		if (_list.Count == 0)
		{
			return null;
		}
		int num = ((Active == null) ? (-1) : _list.IndexOf(Active));
		Active = _list[(num + 1) % _list.Count];
		return Active;
	}

	public TabSession? Prev()
	{
		if (_list.Count == 0)
		{
			return null;
		}
		int num = ((Active != null) ? _list.IndexOf(Active) : 0);
		Active = _list[(num - 1 + _list.Count) % _list.Count];
		return Active;
	}

	public TabSession? ByIndex(int i)
	{
		if (i < 0 || i >= _list.Count)
		{
			return null;
		}
		Active = _list[i];
		return Active;
	}

	public void ClearAll()
	{
		if (ReportHistoryFailure != null)
			foreach (var session in _list) session.Undo.StateNotificationFailed -= ReportHistoryFailure;
		_list.Clear();
		Active = null;
	}
}
