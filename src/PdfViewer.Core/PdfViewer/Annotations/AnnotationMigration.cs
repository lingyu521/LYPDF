// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

public enum MigrationMatch { Ready, NoTarget, MissingNumber, DuplicateSource, DuplicateTarget }
public sealed record MigrationPair(int Source, int? Target, string Number = "", MigrationMatch Match = MigrationMatch.Ready)
{
	// Destination crop display units, after rotation and physical alignment. Positive is right/down.
	public PdfPoint Offset { get; init; }
}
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
		var source = new AnnotationBatchDocument(int.MaxValue, pages, sourceFrames,
			external.GroupBy(a => a.Page).ToDictionary(g => g.Key, g => (IReadOnlyList<ExternalPdfAnnotation>)g.ToArray()));
		var destination = new AnnotationBatchDocument(int.MaxValue, new Dictionary<int,List<AnnotSpec>>(), targetFrames,
			new Dictionary<int,IReadOnlyList<ExternalPdfAnnotation>>());
		var plan = AnnotationBatchPlan.Review(pairs, source, destination, new(false, Kind: kind, Author: author), token);
		// Keep the legacy review API: callers can inspect an out-of-bounds copy.
		// Interactive commit goes through AnnotationBatchPlan.Prepare, which blocks it.
		var copies = plan.Materialize(token).ToDictionary(c => c.Page);
		return plan.Rows.Select(row => new MigrationPage(row.Pair, row.Count, row.Replies, row.Excluded,
			row.Outside, copies.GetValueOrDefault(row.Pair.Target ?? -1))).ToList();
	}
}
