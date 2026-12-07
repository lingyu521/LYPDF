using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PdfViewer.Ocr;

public sealed class OcrCache
{
	private readonly Dictionary<OcrCacheKey, (OcrResult Result, int Size, LinkedListNode<OcrCacheKey> Node)> _items = new Dictionary<OcrCacheKey, (OcrResult, int, LinkedListNode<OcrCacheKey>)>();

	private readonly LinkedList<OcrCacheKey> _order = new LinkedList<OcrCacheKey>();

	private int _bytes;

	public int MaxBytes { get; }

	public int MaxEntries { get; }

	public int Count
	{
		get
		{
			lock (_items)
			{
				return _items.Count;
			}
		}
	}

	public OcrCache(int maxBytes = 4194304, int maxEntries = 128)
	{
		MaxBytes = maxBytes;
		MaxEntries = maxEntries;
	}

	public OcrResult? Get(OcrCacheKey key)
	{
		lock (_items)
		{
			if (!_items.TryGetValue(key, out (OcrResult, int, LinkedListNode<OcrCacheKey>) value))
			{
				return null;
			}
			_order.Remove(value.Item3);
			_order.AddLast(value.Item3);
			return value.Item1;
		}
	}

	public void Put(OcrCacheKey key, OcrResult result)
	{
		int num = 256 + result.Lines.Sum((OcrLine l) => Math.Max(Encoding.UTF8.GetByteCount(l.Text), l.Text.Length * 2) + 128 + l.Quad.Count * 16 + (l.DrawingNumberCorrection?.Length ?? 0) * 2);
		lock (_items)
		{
			if (_items.Remove(key, out (OcrResult, int, LinkedListNode<OcrCacheKey>) value))
			{
				_bytes -= value.Item2;
				_order.Remove(value.Item3);
			}
			if (num <= MaxBytes && MaxEntries > 0)
			{
				while (_order.Count > 0 && (_items.Count >= MaxEntries || _bytes + num > MaxBytes))
				{
					LinkedListNode<OcrCacheKey> first = _order.First;
					_bytes -= _items[first.Value].Size;
					_items.Remove(first.Value);
					_order.RemoveFirst();
				}
				LinkedListNode<OcrCacheKey> item = _order.AddLast(key);
				_items[key] = (result, num, item);
				_bytes += num;
			}
		}
	}

	public void Clear()
	{
		lock (_items)
		{
			_items.Clear();
			_order.Clear();
			_bytes = 0;
		}
	}
}
