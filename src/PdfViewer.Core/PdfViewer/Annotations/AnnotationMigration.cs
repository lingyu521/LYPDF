// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

public enum MigrationMatch { Ready, NoTarget, MissingNumber, DuplicateSource, DuplicateTarget }
public sealed record MigrationPair(int Source, int? Target, string Number = "", MigrationMatch Match = MigrationMatch.Ready);
public sealed record MigrationPage(MigrationPair Pair, int Count, int Replies, int Skipped, bool Outside, AnnotationPageCopy? Copy);

public static class AnnotationMigration
{
	// Internal page indices are zero-based. Neither automatic mode guesses a missing pairing.
	public static MigrationPair[] ByPage(IEnumerable<int> pages, int targetCount) =>
		pages.Distinct().Order().Select(p => p >= 0 && p < targetCount ? new MigrationPair(p, p) :
			new MigrationPair(p, null, "", MigrationMatch.NoTarget)).ToArray();

	public static MigrationPair[] ByNumber(IEnumerable<int> pages, IReadOnlyList<string> source, IReadOnlyList<string> target)
	{
		var left = Index(source);
		var right = Index(target);
		return pages.Distinct().Order().Select(p =>
		{
			string key = source[p].Trim();
			MigrationMatch state = key.Length == 0 ? MigrationMatch.MissingNumber :
				left[key].Count() != 1 ? MigrationMatch.DuplicateSource :
				!right.Contains(key) ? MigrationMatch.NoTarget :
				right[key].Count() != 1 ? MigrationMatch.DuplicateTarget : MigrationMatch.Ready;
			return new MigrationPair(p, state == MigrationMatch.Ready ? right[key].Single() : null, key, state);
		}).ToArray();

		static ILookup<string, int> Index(IReadOnlyList<string> values) =>
			Enumerable.Range(0, values.Count).ToLookup(p => values[p].Trim(), StringComparer.OrdinalIgnoreCase);
	}

	// Each destination has exactly one source. One source may be reused in separate mappings.
	public static MigrationPair[] Custom(string input, int sourceCount, int targetCount)
	{
		var pairs = new List<MigrationPair>();
		var used = new HashSet<int>();
		foreach (string line in input.Replace("->", "=").Replace('→', '=').Replace('：', '=').Replace(':', '=')
			.Split(['\r', '\n', ',', '，', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			string[] terms = line.Split('=');
			if (terms.Length != 2) throw new FormatException();
			var from = Range(terms[0], sourceCount);
			var to = Range(terms[1], targetCount);
			if (from.Length != to.Length) throw new FormatException();
			for (int i = 0; i < from.Length; i++)
			{
				if (!used.Add(to.First + i)) throw new FormatException();
				pairs.Add(new(from.First + i, to.First + i));
			}
		}
		if (pairs.Count == 0) throw new FormatException();
		return pairs.ToArray();

		static (int First, int Length) Range(string term, int count)
		{
			string[] parts = term.Split('-', StringSplitOptions.TrimEntries);
			if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int a) ||
				!int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int b) ||
				a < 1 || b < a || b > count) throw new FormatException();
			return (a - 1, b - a + 1);
		}
	}

	// The review and the undo command share the very same frozen payloads. No system clipboard access.
	public static List<MigrationPage> Prepare(IReadOnlyList<MigrationPair> pairs,
		IReadOnlyDictionary<int, List<AnnotSpec>> pages, IReadOnlyList<ExternalPdfAnnotation> external,
		IReadOnlyDictionary<int, AnnotationPageFrame> sourceFrames, IReadOnlyDictionary<int, AnnotationPageFrame> targetFrames,
		string? kind = null, string? author = null, CancellationToken token = default)
	{
		var groups = AnnotationFlattenPlan.Inspect(pages, external).ToLookup(g => g.Page);
		var linked = external.Where(a => !string.IsNullOrEmpty(a.ParentMarkupId)).Select(a => (a.Page, a.ParentMarkupId)).ToHashSet();
		var result = new List<MigrationPage>();
		var destinations = new HashSet<int>();
		long count = 0, bytes = 0;
		foreach (var pair in pairs)
		{
			token.ThrowIfCancellationRequested();
			int page = pair.Source;
			if (pair.Target is not int target)
			{
				result.Add(new(pair, 0, 0, groups[page].Count(), false, null));
				continue;
			}
			if (pair.Match != MigrationMatch.Ready || !destinations.Add(target) ||
				!sourceFrames.TryGetValue(page, out var from) || !targetFrames.TryGetValue(target, out var to) ||
				!from.IsValid || !to.IsValid) throw new InvalidDataException("Invalid page mapping or geometry.");

			var marks = pages.TryGetValue(page, out var entries) ? entries : [];
			var unsupported = marks.Where(a => !AnnotationClipboard.SupportsCopy(a)).Select(a => a.Id).ToHashSet();
			var ids = new HashSet<string>(StringComparer.Ordinal);
			int skipped = 0, roots = 0, replies = 0;
			foreach (var g in groups[page])
			{
				// Locked groups can be copied without changing their lock state. A thread travels intact.
				if (g.Protection is not (FlattenProtection.None or FlattenProtection.Locked) ||
					g.Members.Any(unsupported.Contains) || g.Members.Concat(g.Replies).Any(id => linked.Contains((page, id))) ||
					(kind != null && g.Kind != kind) || (author != null && !g.Authors.Contains(author)))
				{
					skipped++;
					continue;
				}
				ids.UnionWith(g.Members);
				ids.UnionWith(g.Replies);
				roots++;
				replies += g.Replies.Length;
			}
			if (ids.Count == 0)
			{
				result.Add(new(pair, 0, 0, skipped, false, null));
				continue;
			}
			count += ids.Count;
			if (count > AnnotationPageApplyPlan.MaxCopies || ids.Count > AnnotationClipboard.MaxItems)
				throw new AnnotationPageApplyLimitException();
			var selected = marks.Where(a => ids.Contains(a.Id)).ToList();
			if (selected.Any(a => a.ParentId != null && !ids.Contains(a.ParentId)))
				throw new InvalidDataException("Missing annotation parent.");
			var copies = AnnotationClipboard.Decode(AnnotationClipboard.Encode(selected)).Items;
			AnnotationClipboard.AssignCopyIdentifiers(copies, null);
			if (from != to)
				foreach (var item in copies) AnnotationPagePlacement.Apply(item, from, to);
			string payload = AnnotationClipboard.Encode(copies);
			bytes += 2L * payload.Length;
			if (bytes > AnnotationPageApplyPlan.MaxSerializedBytes) throw new AnnotationPageApplyLimitException();
			var box = AnnotationClipboard.Bounds(copies.Where(a => a.Type != "reply"));
			var visible = to.Frame.VisibleRegion;
			bool outside = box.X < visible.X - .01 || box.Y < visible.Y - .01 ||
				box.X + box.Width > visible.X + visible.Width + .01 || box.Y + box.Height > visible.Y + visible.Height + .01;
			result.Add(new(pair, roots, replies, skipped, outside, new(target, payload, copies.Select(a => a.Id).ToHashSet())));
		}
		return result;
	}
}
