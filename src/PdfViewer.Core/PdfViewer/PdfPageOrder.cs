using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public static class PdfPageOrder
{
	public static PdfPageMovePlan PlanMove(int pageCount, IEnumerable<int> selectedPages, int insertionBoundary)
	{
		ArgumentNullException.ThrowIfNull(selectedPages, "selectedPages");
		if (pageCount < 1)
		{
			throw new ArgumentOutOfRangeException("pageCount");
		}
		if (insertionBoundary < 0 || insertionBoundary > pageCount)
		{
			throw new ArgumentOutOfRangeException("insertionBoundary");
		}
		int[] array = selectedPages.Distinct().Order().ToArray();
		if (array.Length == 0 || array.Any((int p) => p < 0 || p >= pageCount))
		{
			throw new ArgumentException("请选择有效页面。", "selectedPages");
		}
		HashSet<int> selectedSet = array.ToHashSet();
		List<int> list = (from p in Enumerable.Range(0, pageCount)
			where !selectedSet.Contains(p)
			select p).ToList();
		int num = insertionBoundary - array.Count((int p) => p < insertionBoundary);
		list.InsertRange(num, array);
		int[] array2 = list.ToArray();
		int[] array3 = new int[pageCount];
		for (int num2 = 0; num2 < array2.Length; num2++)
		{
			array3[array2[num2]] = num2;
		}
		return new PdfPageMovePlan(array, num, array2, array3);
	}
}
