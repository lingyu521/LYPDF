// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PdfViewer;

public sealed record ExtractionPages(int[] Pages, int Duplicates);

public sealed record ExtractionBookmark(string Id, string Title, string Path, int Depth,
	int Page, int EndPage, bool ToEnd, string? TargetError, string? ChapterError);

public sealed record ExtractionLabelMatch(string Label, int[] Pages);

/// <summary>
/// Immutable view of one selection. Only the page-range field is one-based.
/// Neither the result nor the chapter boundaries depend on the current search filter.
/// </summary>
public static class PdfExtractionSelection
{
	public static ExtractionPages Parse(string text, int pageCount, bool english = false)
	{
		string value = text?.Trim() ?? "";
		if (pageCount < 1) throw new ArgumentOutOfRangeException(nameof(pageCount));
		if (value.Length == 0)
			throw new FormatException(english ? "Enter page numbers." : "请输入要提取的页码。");
		switch (value.ToLowerInvariant())
		{
			case "全部": case "all":
				return new(Enumerable.Range(0, pageCount).ToArray(), 0);
			case "奇数": case "odd":
				return new(Enumerable.Range(0, pageCount).Where(p => p % 2 == 0).ToArray(), 0);
			case "偶数": case "even":
				if (pageCount == 1)
					throw new FormatException(english ? "This document has no even page." : "此文档没有偶数页。");
				return new(Enumerable.Range(0, pageCount).Where(p => p % 2 != 0).ToArray(), 0);
		}

		var ordered = new List<int>();
		var seen = new HashSet<int>();
		int total = 0;
		foreach (string token in value.Replace('，', ',').Split(','))
		{
			var bounds = token.Split('-', StringSplitOptions.TrimEntries);
			if (bounds.Length > 2 || bounds.Any(s => s.Length == 0))
				throw Malformed(token);
			int first = Number(bounds[0]);
			int last = Number(bounds[^1]);
			// Match the explicit range budget of the existing assembly parser.
			if (Math.Abs(last - first) >= 100000 - total)
				throw new FormatException(english ? "Select up to 100,000 entries at a time." : "一次输入的页码总数不能超过 100000。");
			for (int page = first; ; page += first < last ? 1 : -1)
			{
				total++;
				if (seen.Add(page)) ordered.Add(page);
				if (page == last) break;
			}
		}
		return new(ordered.ToArray(), total - ordered.Count);

		int Number(string raw)
		{
			if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
				throw Malformed(raw);
			if (number < 1 || number > pageCount)
				throw new FormatException(english ? $"Page {number} is outside the document of {pageCount} pages."
					: $"共 {pageCount} 页，第 {number} 页超出范围。");
			return number - 1;
		}
		FormatException Malformed(string token) => new(
			english ? $"Invalid page range “{token.Trim()}”. Example  4,6,8-10."
				: $"页码范围「{token.Trim()}」无效，例如 4,6,8-10。");
	}

	public static ExtractionBookmark[] Bookmarks(IEnumerable<OutlineItem> roots, int pageCount, bool english = false)
	{
		if (pageCount < 1) throw new ArgumentOutOfRangeException(nameof(pageCount));
		var items = new List<ExtractionBookmark>();
		var seen = new HashSet<OutlineItem>();
		// Each boundary is the first row after the entire subtree, including
		// rows without destinations. Never skip a bad boundary to find a later page.
		var next = new List<int>();
		var previous = new List<int>();
		var parents = new List<int>();
		AddLevel(roots, -1, 0, "");

		string uncertain = english ? "Chapter range is ambiguous. Select target pages or enter page numbers."
			: "无法确定章节范围，请改用仅目标页或手工页码。";
		var floor = new int[items.Count];
		var ceiling = new int[items.Count];
		for (int i = 0; i < items.Count; i++)
		{
			var item = items[i];
			int start = item.Page, cut = next[i], parent = parents[i], prior = previous[i];
			int stop = cut < items.Count ? items[cut].Page : pageCount;
			int low = parent < 0 ? 0 : floor[parent];
			int high = parent < 0 ? pageCount : ceiling[parent];
			floor[i] = Math.Max(start, low);
			// A missing outer boundary blocks the final child. Earlier children
			// can still be bounded by a known sibling inside this same group.
			ceiling[i] = stop < 0 ? high : Math.Min(stop, high);
			bool valid = item.TargetError == null && start >= low && start < stop && stop <= high
				&& (prior < 0 || items[prior].Page < start);
			// The previous sibling's descendants must also end before us.
			for (int p = prior + 1; valid && prior >= 0 && p < i; p++)
				if (items[p].Page >= start) valid = false;
			// A later node outside this subtree cannot precede one of its
			// descendants. An ancestor's next chapter also bounds its last child.
			for (int child = i + 1; valid && child < cut; child++)
			{
				int page = items[child].Page;
				if (page >= 0 && (page < start || page >= stop)) valid = false;
			}
			items[i] = item with
			{
				EndPage = valid ? stop - 1 : -1,
				ToEnd = valid && cut == items.Count,
				ChapterError = valid ? null : item.TargetError ?? uncertain
			};
		}
		return items.ToArray();

		void AddLevel(IEnumerable<OutlineItem> nodes, int parent, int depth, string path)
		{
			int sibling = -1;
			foreach (var node in nodes)
			{
				if (depth > 128 || items.Count >= 10000 || !seen.Add(node))
					throw new FormatException(english ? "Invalid or excessively deep bookmark tree." : "书签树无效或层级过深。");
				string title = string.IsNullOrWhiteSpace(node.Title) ? (english ? "Untitled" : "未命名") : node.Title;
				string full = path.Length == 0 ? title : path + " › " + title;
				string? reason = null;
				if (!string.IsNullOrEmpty(node.ActionType) && node.ActionType != "GoTo")
					reason = node.ActionType == "URI" ? (english ? "Web address" : "网址书签")
						: (english ? "External or unsupported action" : "外部文件或不支持的动作");
				else if (node.Page == -1 && node.Destination == null && string.IsNullOrEmpty(node.ActionType))
					reason = english ? "No page target" : "无目标页";
				else if ((uint)node.Page >= (uint)pageCount)
					reason = english ? "Invalid page target" : "目标页无效";
				int index = items.Count;
				items.Add(new(node.Id, title, full, depth, reason == null ? node.Page : -1, -1, false, reason, null));
				parents.Add(parent);
				previous.Add(sibling);
				next.Add(0);
				sibling = index;
				AddLevel(node.Children, index, depth + 1, full);
				next[index] = items.Count;
			}
		}
	}

	public static ExtractionPages FromBookmarks(IEnumerable<ExtractionBookmark> selected, bool chapters, bool english = false)
	{
		var intervals = new List<(int Start, int End)>();
		foreach (var row in selected)
		{
			string? error = chapters ? row.ChapterError : row.TargetError;
			if (error != null) throw new FormatException(row.Path + " · " + error);
			intervals.Add((row.Page, chapters ? row.EndPage : row.Page));
		}
		if (intervals.Count == 0) throw new FormatException(english ? "Select a bookmark." : "请选择书签。");
		intervals.Sort();
		int last = -1, duplicates = 0;
		var pages = new List<int>();
		foreach (var (start, end) in intervals)
		{
			int first = Math.Max(last + 1, start);
			duplicates += Math.Min(end + 1, first) - start;
			for (int p = first; p <= end; p++) pages.Add(p);
			last = Math.Max(last, end);
		}
		return new(pages.ToArray(), duplicates);
	}

	public static ExtractionLabelMatch[] MatchLabels(IReadOnlyList<string> labels, string pasted)
	{
		var wanted = pasted.Split(new[] { '\r', '\n' },
			StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
		var map = wanted.ToDictionary(label => label, _ => new List<int>(), StringComparer.Ordinal);
		for (int i = 0; i < labels.Count; i++)
		{
			if (labels[i] is { Length: > 0 } text && map.TryGetValue(text, out var pages))
				pages.Add(i);
		}
		return wanted.Select(label => new ExtractionLabelMatch(label, map[label].ToArray())).ToArray();
	}

	public static string BookmarkPath(IReadOnlyList<ExtractionBookmark> rows, int page)
	{
		ExtractionBookmark? chosen = null;
		foreach (var row in rows)
		{
			if (row.Page < 0 || row.Page > page || (row.Page != page && row.EndPage < page)) continue;
			if (chosen == null || (chosen.Page != page && row.Page == page) ||
				((chosen.Page == page) == (row.Page == page) && row.Depth > chosen.Depth))
				chosen = row;
		}
		return chosen?.Path ?? "";
	}

	public static string ToRange(IEnumerable<int> pages)
	{
		var sb = new StringBuilder();
		using var cursor = pages.GetEnumerator();
		if (!cursor.MoveNext()) return "";
		int start = cursor.Current, end = start, step = 0;
		while (cursor.MoveNext())
		{
			int difference = cursor.Current - end;
			if (difference is 1 or -1 && (step == 0 || step == difference))
			{
				step = difference;
				end = cursor.Current;
				continue;
			}
			Append();
			start = end = cursor.Current;
			step = 0;
		}
		Append();
		return sb.ToString();

		void Append()
		{
			if (sb.Length > 0) sb.Append(',');
			sb.Append(start + 1);
			if (end != start) sb.Append('-').Append(end + 1);
		}
	}

	public static string SuggestName(string sourceName, IReadOnlyList<int> pages,
		IReadOnlyList<string> labels, string? chapter = null, bool english = false)
	{
		if (pages.Count == 0) throw new ArgumentException(nameof(pages));
		string basis = sourceName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? sourceName[..^4] : sourceName;
		string stem = Part(string.IsNullOrWhiteSpace(basis) ? (english ? "Document" : "图册") : basis, 64);
		string first = $"P{pages[0]+1:D3}";
		if (!string.IsNullOrWhiteSpace(chapter))
			return $"{stem}_{Part(chapter, 48)}_{first}" + (pages.Count > 1 ? $"-{pages[^1]+1:D3}" : "") + ".pdf";
		if (pages.Count > 1)
			return stem + (english ? $"_Extract-{pages.Count}-pages" : $"_提取{pages.Count}页") + ".pdf";
		string label = (uint)pages[0] < (uint)labels.Count ? labels[pages[0]] : "";
		return $"{stem}_{first}" + (string.IsNullOrWhiteSpace(label) ? "" : "_" + Part(label, 48)) + ".pdf";

		static string Part(string value, int limit)
		{
			string cleaned = PdfAssembly.SafeFileName(value);
			if (cleaned.Length <= limit) return cleaned;
			if (char.IsHighSurrogate(cleaned[limit - 1])) limit--;
			return cleaned[..limit].TrimEnd(' ', '.');
		}
	}
}
