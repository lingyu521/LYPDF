// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal readonly record struct SharpCell(int X, int Y, int Width, int Height);

	// Keep timing only, never a document or bitmap. A slow first notch does
	// not wait for a hypothetical second one. In a run the latest interval
	// dominates, with limited carry for dispatcher jitter and slow pages.
	internal struct WheelCadence
	{
		private long _last;
		private int _direction;
		private double _interval;
		private int _steps;
		private int _page, _version, _rotation;

		internal int Next(long now, int direction, int page, int version, int rotation, double nativeMs)
		{
			long gap = now - _last;
			bool reset = _direction == 0 || gap < 0 ||
				page != _page || version != _version || rotation != _rotation;
			bool reverse = direction != _direction;
			(_last, _direction, _page, _version, _rotation) = (now, direction, page, version, rotation);
			if (reset || gap > 120)
			{
				// A short pause after at least three quick notches often precedes
				// a sweep back through uncached stops. Predict just the first gap
				// from that run. An isolated step cannot arm this guard.
				int guard = !reset && reverse && gap <= 320 && _steps >= 3 && _interval <= 56
					? Math.Clamp((int)Math.Ceiling(_interval) + 10, 16, 58) : 0;
				_steps = 1;
				_interval = 0;
				return guard;
			}

			// A reversal cancels the old draw in SetZoom. Do not extrapolate
			// a long gap into the new direction. Retain a short guard when
			// reversing a burst so a second notch can supersede the first.
			double previous = _interval;
			_steps = reverse ? 1 : Math.Min(3, _steps + 1);
			double step = Math.Clamp(gap, 4, 64);
			_interval = reverse || previous == 0 ? step : (2 * step + previous) / 3;
			double predicted = reverse && previous > 0 ? Math.Min(previous, step) : _interval;
			int margin = nativeMs >= 40 ? 14 : 9;
			return Math.Clamp((int)Math.Ceiling(predicted) + margin, 16, reverse ? 54 : 68);
		}
	}

	internal static bool CanWarmFullGrid(double pixels, double viewport) =>
		viewport > 0 && pixels - viewport < 256 && Math.Ceiling(viewport / 256) * 256 >= pixels;

	// Partition the cache misses exactly as before. Changing native rectangle
	// boundaries to favor the center could add calls or alter edge pixels.
	internal static List<List<SharpCell>> PlanSharpGroups(List<SharpCell> missing, double x, double y, CancellationToken token)
	{
		var groups = new List<List<SharpCell>>();
		while (missing.Count != 0)
		{
			token.ThrowIfCancellationRequested();
			groups.Add(TakeSharpMissingRectangle(missing));
		}
		if (groups.Count < 2) return groups;
		return groups.OrderBy(group =>
		{
			var first = group[0];
			var last = group[^1];
			double dx = x - Math.Clamp(x, first.X, last.X + last.Width);
			double dy = y - Math.Clamp(y, first.Y, last.Y + last.Height);
			return dx * dx + dy * dy;
		}).ToList();
	}

	private static List<SharpCell> TakeSharpMissingRectangle(List<SharpCell> remaining)
	{
		int num = 8;
		SharpCell item = remaining[0];
		Dictionary<(int, int), SharpCell> dictionary = remaining.ToDictionary((SharpCell cell) => (X: cell.X, Y: cell.Y));
		List<SharpCell> list = new List<SharpCell> { item };
		int num2 = item.Width;
		while (list.Count < num)
		{
			if (list[list.Count - 1].Width != 256 || !dictionary.TryGetValue((item.X + num2, item.Y), out var value) || value.Height != item.Height || num2 + value.Width > 2048)
			{
				break;
			}
			list.Add(value);
			num2 += value.Width;
		}
		List<SharpCell> list2 = new List<SharpCell> { item };
		long num3 = (long)item.Width * (long)item.Height;
		for (int num4 = 1; num4 <= list.Count; num4++)
		{
			List<SharpCell> list3 = list.Take(num4).ToList();
			int num5 = list3.Sum((SharpCell cell) => cell.Width);
			int num6 = item.Height;
			int num7 = 1;
			int height = item.Height;
			for (; num7 < num; num7++)
			{
				if (height != 256)
				{
					break;
				}
				int item2 = item.Y + num6;
				if (!dictionary.TryGetValue((item.X, item2), out var value2) || num6 + value2.Height > 2048)
				{
					break;
				}
				List<SharpCell> list4 = new List<SharpCell>();
				for (int num8 = 0; num8 < num4; num8++)
				{
					SharpCell sharpCell = list[num8];
					if (!dictionary.TryGetValue((sharpCell.X, item2), out var value3) || value3.Width != sharpCell.Width || value3.Height != value2.Height)
					{
						break;
					}
					list4.Add(value3);
				}
				if (list4.Count != num4)
				{
					break;
				}
				list3.AddRange(list4);
				num6 += value2.Height;
				height = value2.Height;
			}
			long num9 = (long)num5 * (long)num6;
			if (num9 > num3 || (num9 == num3 && list3.Count > list2.Count))
			{
				list2 = list3;
				num3 = num9;
			}
		}
		HashSet<SharpCell> selected = list2.ToHashSet();
		remaining.RemoveAll((SharpCell cell) => selected.Contains(cell));
		return list2;
	}
}
