using System;
using System.Collections.Generic;

namespace PdfViewer.WinUI;

internal sealed class SharpRegionCache<TKey> where TKey : notnull
{
	private sealed record Entry(TKey Key, RenderedBitmap Bitmap, object? Metadata, long Bytes);

	private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries = new Dictionary<TKey, LinkedListNode<Entry>>();

	private readonly LinkedList<Entry> _recent = new LinkedList<Entry>();

	public long BudgetBytes { get; private set; }

	public long Bytes { get; private set; }

	public int Count => _entries.Count;

	public bool Contains(TKey key) => _entries.ContainsKey(key);

	public long Evictions { get; private set; }

	public SharpRegionCache(long budgetBytes)
	{
		BudgetBytes = Math.Max(0L, budgetBytes);
	}

	public bool TryGet(TKey key, out RenderedBitmap bitmap)
	{
		object metadata;
		return TryGet(key, out bitmap, out metadata);
	}

	public bool TryGet(TKey key, out RenderedBitmap bitmap, out object? metadata)
	{
		if (!_entries.TryGetValue(key, out LinkedListNode<Entry> value))
		{
			bitmap = default;
			metadata = null;
			return false;
		}
		_recent.Remove(value);
		_recent.AddLast(value);
		bitmap = value.Value.Bitmap;
		metadata = value.Value.Metadata;
		return true;
	}

	public void Put(TKey key, RenderedBitmap bitmap, object? metadata = null)
	{
		if (_entries.Remove(key, out LinkedListNode<Entry> value))
		{
			RemoveNode(value, eviction: false);
		}
		long num = bitmap.Pixels?.LongLength ?? 0;
		if (num == 0L || num > BudgetBytes)
		{
			return;
		}
		while (Bytes > BudgetBytes - num)
		{
			LinkedListNode<Entry> first = _recent.First;
			if (first == null)
			{
				break;
			}
			RemoveNode(first, eviction: true);
		}
		LinkedListNode<Entry> value2 = _recent.AddLast(new Entry(key, bitmap, metadata, num));
		_entries.Add(key, value2);
		Bytes += num;
	}

	public void Prune(Func<TKey, bool> retain)
	{
		LinkedListNode<Entry> linkedListNode = _recent.First;
		while (linkedListNode != null)
		{
			LinkedListNode<Entry>? next = linkedListNode.Next;
			if (!retain(linkedListNode.Value.Key))
			{
				RemoveNode(linkedListNode, eviction: false);
			}
			linkedListNode = next;
		}
	}

	public void Clear()
	{
		_entries.Clear();
		_recent.Clear();
		Bytes = 0L;
	}

	public void SetBudget(long bytes)
	{
		BudgetBytes = Math.Max(0L, bytes);
		while (Bytes > BudgetBytes)
		{
			LinkedListNode<Entry> first = _recent.First;
			if (first != null)
			{
				RemoveNode(first, eviction: true);
				continue;
			}
			break;
		}
	}

	private void RemoveNode(LinkedListNode<Entry> node, bool eviction)
	{
		_entries.Remove(node.Value.Key);
		_recent.Remove(node);
		Bytes -= node.Value.Bytes;
		if (eviction)
		{
			Evictions++;
		}
	}
}
