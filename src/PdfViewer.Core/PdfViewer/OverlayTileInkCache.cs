using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public sealed class OverlayTileInkCache
{
	private readonly object _lock = new object();

	private readonly Dictionary<((int pA, int pB, double zA, double zB, int rot, int align, int radius, int dpiQ, int verA, int verB) lvl, int col, int row), (byte[] InkA, byte[] InkB, int W, int H, long Level, long Seq)> _map = new Dictionary<((int, int, double, double, int, int, int, int, int, int), int, int), (byte[], byte[], int, int, long, long)>();

	private PdfDocument? _docA;

	private PdfDocument? _docB;

	private long _levelTick;

	private long _seq;

	public int Count
	{
		get
		{
			lock (_lock)
			{
				return _map.Count;
			}
		}
	}

	private static (int pA, int pB, double zA, double zB, int rot, int align, int radius, int dpiQ, int verA, int verB) LevelOf(OverlayTileRequest req, double dpiScale, int verA, int verB)
	{
		return (pA: req.PageA, pB: req.PageB, zA: Math.Round(req.ZoomA, 4), zB: Math.Round(req.ZoomB, 4), rot: (req.Rotation % 360 + 360) % 360, align: (int)req.Align, radius: req.RadiusPx, dpiQ: (int)Math.Round(dpiScale * 1000.0), verA: verA, verB: verB);
	}

	private void Bind(PdfDocument? a, PdfDocument? b)
	{
		if (_docA != a || _docB != b)
		{
			_map.Clear();
			_docA = a;
			_docB = b;
		}
	}

	public void TouchLevel(OverlayTileRequest req, double dpiScale, int verA, int verB, PdfDocument? docA = null, PdfDocument? docB = null)
	{
		lock (_lock)
		{
			if (docA != null || docB != null)
			{
				Bind(docA, docB);
			}
			(int pA, int pB, double zA, double zB, int rot, int align, int radius, int dpiQ, int verA, int verB) lvl = LevelOf(req, dpiScale, verA, verB);
			long item = ++_levelTick;
			foreach (var item3 in _map.Keys.Where((((int pA, int pB, double zA, double zB, int rot, int align, int radius, int dpiQ, int verA, int verB) lvl, int col, int row) k) =>
			{
				(int, int, double, double, int, int, int, int, int, int) item2 = k.lvl;
				(int, int, double, double, int, int, int, int, int, int) tuple = lvl;
				return item2.Item1 == tuple.Item1 && item2.Item2 == tuple.Item2 && item2.Item3 == tuple.Item3 && item2.Item4 == tuple.Item4 && item2.Item5 == tuple.Item5 && item2.Item6 == tuple.Item6 && item2.Item7 == tuple.Item7 && item2.Item8 == tuple.Item8 && item2.Item9 == tuple.Item9 && item2.Item10 == tuple.Item10;
			}).ToList())
			{
				_map[item3] = (_map[item3].InkA, _map[item3].InkB, _map[item3].W, _map[item3].H, item, _map[item3].Seq);
			}
		}
	}

	public bool TryGet(OverlayTileRequest req, double dpiScale, int verA, int verB, int col, int row, out byte[]? inkA, out byte[]? inkB, out int w, out int h)
	{
		lock (_lock)
		{
			if (!_map.TryGetValue((LevelOf(req, dpiScale, verA, verB), col, row), out (byte[], byte[], int, int, long, long) value))
			{
				inkA = null;
				inkB = null;
				w = 0;
				h = 0;
				return false;
			}
			(inkA, inkB, w, h, _, _) = value;
			return true;
		}
	}

	public void Set(OverlayTileRequest req, double dpiScale, int verA, int verB, int col, int row, byte[] inkA, byte[] inkB, int w, int h, int capacity)
	{
		lock (_lock)
		{
			(int, int, double, double, int, int, int, int, int, int) item = LevelOf(req, dpiScale, verA, verB);
			_map[(item, col, row)] = (inkA, inkB, w, h, _levelTick, _seq++);
			while (capacity > 0 && _map.Count > capacity)
			{
				((int, int, double, double, int, int, int, int, int, int), int, int) key = default;
				(byte[], byte[], int, int, long, long) tuple = default;
				bool flag = false;
				foreach (KeyValuePair<((int, int, double, double, int, int, int, int, int, int), int, int), (byte[], byte[], int, int, long, long)> item2 in _map)
				{
					if (!flag || item2.Value.Item5 < tuple.Item5 || (item2.Value.Item5 == tuple.Item5 && item2.Value.Item6 > tuple.Item6))
					{
						key = item2.Key;
						tuple = item2.Value;
						flag = true;
					}
				}
				if (!flag)
				{
					break;
				}
				_map.Remove(key);
			}
		}
	}

	public void Clear()
	{
		lock (_lock)
		{
			_map.Clear();
			_docA = null;
			_docB = null;
		}
	}
}
