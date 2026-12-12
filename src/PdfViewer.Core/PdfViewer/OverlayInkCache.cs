using System;
using System.Collections.Generic;

namespace PdfViewer;

public sealed class OverlayInkCache
{
	private readonly object _gate = new object();

	private byte[]? _a;

	private byte[]? _b;

	private int _w;

	private int _h;

	private string _key = "";

	private int _hits;

	private int _misses;

	public int Hits
	{
		get
		{
			lock (_gate)
			{
				return _hits;
			}
		}
	}

	public int Misses
	{
		get
		{
			lock (_gate)
			{
				return _misses;
			}
		}
	}

	public static string MakeKey(int pageA, int pageB, double zoomA, double zoomB, int rotation, OverlayCompositor.AlignMode align, double toleranceMm, byte trA, byte tgA, byte tbA, byte trB, byte tgB, byte tbB)
	{
		return string.Concat((ReadOnlySpan<string?>)[
			pageA.ToString(), "|", pageB.ToString(), "|",
			zoomA.ToString("F4"), "|", zoomB.ToString("F4"), "|",
			rotation.ToString(), "|", ((int)align).ToString(), "|",
			toleranceMm.ToString("F3"), "|", trA.ToString(), ",",
			tgA.ToString(), ",", tbA.ToString(), "|",
			trB.ToString(), ",", tgB.ToString(), ",",
			tbB.ToString()
		]);
	}

	public bool TryGet(string key, out byte[]? a, out byte[]? b, out int w, out int h)
	{
		lock (_gate)
		{
			if (_a != null && _b != null && string.Equals(key, _key, StringComparison.Ordinal))
			{
				a = _a;
				b = _b;
				w = _w;
				h = _h;
				_hits++;
				return true;
			}
			a = null;
			b = null;
			w = 0;
			h = 0;
			_misses++;
			return false;
		}
	}

	public void Set(string? key, byte[] a, byte[] b, int w, int h)
	{
		if (string.IsNullOrEmpty(key))
		{
			return;
		}
		lock (_gate)
		{
			_a = a;
			_b = b;
			_w = w;
			_h = h;
			_key = key;
		}
	}

	public void Clear()
	{
		lock (_gate)
		{
			_a = null;
			_b = null;
			_w = 0;
			_h = 0;
			_key = "";
		}
	}
}
public sealed class OverlayInkCache<TKey>(long budget) where TKey : notnull
{
	private readonly Dictionary<TKey, LinkedListNode<(TKey Key, OverlayInkPair Ink)>> _items = new Dictionary<TKey, LinkedListNode<(TKey, OverlayInkPair)>>();

	private readonly LinkedList<(TKey Key, OverlayInkPair Ink)> _lru = new LinkedList<(TKey, OverlayInkPair)>();

	public long Bytes { get; private set; }

	public int Count => _items.Count;

	public bool TryGet(TKey key, out OverlayInkPair ink)
	{
		if (!_items.TryGetValue(key, out LinkedListNode<(TKey, OverlayInkPair)> value))
		{
			ink = null;
			return false;
		}
		_lru.Remove(value);
		_lru.AddLast(value);
		ink = value.Value.Item2;
		return true;
	}

	public void Add(TKey key, OverlayInkPair ink)
	{
		if (_items.Remove(key, out LinkedListNode<(TKey, OverlayInkPair)> value))
		{
			_lru.Remove(value);
			Bytes -= value.Value.Item2.Bytes;
		}
		if (ink.Bytes > budget)
		{
			return;
		}
		while (Bytes + ink.Bytes > budget)
		{
			LinkedListNode<(TKey, OverlayInkPair)> first = _lru.First;
			if (first == null)
			{
				break;
			}
			_lru.RemoveFirst();
			_items.Remove(first.Value.Item1);
			Bytes -= first.Value.Item2.Bytes;
		}
		_items.Add(key, _lru.AddLast((key, ink)));
		Bytes += ink.Bytes;
	}

	public void Clear()
	{
		_items.Clear();
		_lru.Clear();
		Bytes = 0L;
	}
}
