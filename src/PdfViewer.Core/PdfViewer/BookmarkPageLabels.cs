using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PdfViewer;

public static class BookmarkPageLabels
{
	public static BookmarkPageLabelPlan Create(IReadOnlyList<string> currentLabels, IEnumerable<OutlineItem> bookmarks)
	{
		ArgumentNullException.ThrowIfNull(currentLabels, "currentLabels");
		ArgumentNullException.ThrowIfNull(bookmarks, "bookmarks");
		string[] array = currentLabels.Select((string label, int page) => (!string.IsNullOrEmpty(label)) ? label : (page + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
		List<BookmarkPageLabelChange> list = new List<BookmarkPageLabelChange>();
		HashSet<int> hashSet = new HashSet<int>();
		HashSet<OutlineItem> hashSet2 = new HashSet<OutlineItem>(ReferenceEqualityComparer.Instance);
		int num = 0;
		int num2 = 0;
		Stack<(OutlineItem, int)> stack = new Stack<(OutlineItem, int)>(from node in bookmarks.Reverse()
			select (node: node, 0));
		(OutlineItem, int) result;
		while (stack.TryPop(out result))
		{
			var (outlineItem, _) = result;
			if (outlineItem == null || !hashSet2.Add(outlineItem) || result.Item2 > 128 || hashSet2.Count > 10000)
			{
				throw new ArgumentException("The bookmark tree is cyclic or exceeds the supported limits.", "bookmarks");
			}
			string text = outlineItem.Title?.Trim() ?? "";
			string actionType = outlineItem.ActionType;
			bool flag = (((actionType != null && actionType.Length == 0) || actionType == "GoTo"));
			if (!flag || outlineItem.Page < 0 || outlineItem.Page >= array.Length || text.Length == 0)
			{
				num2++;
			}
			else if (!hashSet.Add(outlineItem.Page))
			{
				num++;
			}
			else if (text != array[outlineItem.Page])
			{
				list.Add(new BookmarkPageLabelChange(outlineItem.Page, array[outlineItem.Page], text));
				array[outlineItem.Page] = text;
			}
			for (int num3 = outlineItem.Children.Count - 1; num3 >= 0; num3--)
			{
				stack.Push((outlineItem.Children[num3], result.Item2 + 1));
			}
		}
		PageLabelRule[] rules = array.Select((string label, int page) => new PageLabelRule
		{
			PageIndex = page,
			Prefix = label
		}).ToArray();
		return new BookmarkPageLabelPlan(list.OrderBy((BookmarkPageLabelChange change) => change.PageIndex).ToArray(), rules, hashSet.Count, num, num2);
	}
}
