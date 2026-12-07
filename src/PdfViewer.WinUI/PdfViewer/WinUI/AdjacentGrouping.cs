using System;
using System.Collections.Generic;

namespace PdfViewer.WinUI;

internal static class AdjacentGrouping
{
	public static IEnumerable<List<T>> GroupByAdjacent<T>(this IEnumerable<T> src, Func<T, double> key, double tol)
	{
		List<T> list = new List<T>();
		double? num = null;
		foreach (T x in src)
		{
			double k = key(x);
			if (num.HasValue && Math.Abs(k - num.Value) > tol && list.Count > 0)
			{
				yield return list;
				list = new List<T>();
			}
			list.Add(x);
			num = k;
		}
		if (list.Count > 0)
		{
			yield return list;
		}
	}
}
