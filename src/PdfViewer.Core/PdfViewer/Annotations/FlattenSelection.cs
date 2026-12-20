// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace PdfViewer.Annotations;

public readonly record struct FlattenDecision(FlattenItem Item, FlattenProtection Reason);

// One preflight, one document. Preview and execution consume the same frozen decisions.
public sealed class FlattenSelection
{
	private readonly IReadOnlyList<FlattenItem> _source;
	public ImmutableArray<FlattenDecision> Decisions { get; }
	public ImmutableArray<FlattenItem> Selected { get; }
	public int PageCount { get; }
	public IEnumerable<FlattenPath> ResolvePaths(IReadOnlyList<FlattenItem> current)
	{
		var requested = Selected.Where(i => i.Path != null).Select(i => (i.Page, i.Path!.Id)).ToHashSet();
		return current.Where(i => i.Path != null && requested.Contains((i.Page, i.Path.Id))).Select(i => i.Path!).OrderBy(p => p.Slot);
	}
	public int ReplyCount { get; }
	public int KeptCount => Decisions.Length - Selected.Length;
	public static FlattenSelection Empty { get; } = new([], []);

	private FlattenSelection(IReadOnlyList<FlattenItem> source, IEnumerable<FlattenDecision> decisions)
	{
		_source = source;
		var initial = decisions.ToArray();
		// A retained fill can keep a number editable, which in turn must keep
		// a crossing line above it. Propagate each removal only to its dependents.
		if (initial.Any(d => !d.Item.Underlays.IsEmpty))
		{
			var drawn = initial.Where(d => d.Reason == FlattenProtection.None)
				.SelectMany(d => d.Item.Members.Select(id => (d.Item.Page, id))).ToHashSet();
			var above = initial.SelectMany((d, i) => d.Item.Underlays.Select(id => (Key: (d.Item.Page, id), Index: i)))
				.ToLookup(e => e.Key, e => e.Index);
			var missing = new Queue<(int Page, string Id)>(above.Select(e => e.Key).Where(key => !drawn.Contains(key)));
			while (missing.TryDequeue(out var key))
			{
				foreach (var index in above[key])
				{
					var decision = initial[index];
					if (decision.Reason != FlattenProtection.None) continue;
					initial[index] = decision with { Reason = FlattenProtection.Stacking };
					foreach (var id in decision.Item.Members)
						missing.Enqueue((decision.Item.Page, id));
				}
			}
		}
		Decisions = [.. initial];
		Selected = [.. Decisions.Where(d => d.Reason == FlattenProtection.None).Select(d => d.Item)];
		PageCount = Selected.Select(i => i.Page).Distinct().Count();
		ReplyCount = Selected.Sum(i => i.Replies.Length);
	}

	public bool IsFor(IReadOnlyList<FlattenItem> source) => ReferenceEquals(_source, source);

	public static IEnumerable<FlattenItem> InScope(IReadOnlyList<FlattenItem> items, ISet<int>? pages) =>
		items.Where(i => pages == null || pages.Contains(i.Page));

	public static FlattenSelection ByFilters(IReadOnlyList<FlattenItem> items, ISet<int>? pages,
		ISet<string>? kinds, ISet<string>? authors) =>
		new(items, InScope(items, pages).Select(i => new FlattenDecision(i, i.Reason(kinds, authors))));

	public static bool MatchesMember(string type, string id, ISet<string>? types, ISet<string>? ids) =>
		(types == null && ids == null) || types?.Contains(type) == true || ids?.Contains(id) == true;

	public static FlattenSelection ByMembers(IReadOnlyList<FlattenItem> items, int? page,
		ISet<string>? types, ISet<string>? ids)
	{
		if (ids != null && page == null) throw new ArgumentException("Member IDs require a page.", nameof(page));
		return new(items, items.Where(i => (page == null || i.Page == page) && i.Structure.Any(m =>
			m.Type != "reply" && MatchesMember(m.Type, m.Id, types, ids)))
			.Select(i => new FlattenDecision(i, i.Reason(null, null))));
	}

	// Resolve whole groups, including nested replies, before drawing anything on the private copy.
	// Compare author and parent per ID so permutations cannot silently reassign a reply.
	public bool TryResolve(IReadOnlyList<FlattenItem> current, out Dictionary<int, HashSet<string>> removed)
	{
		removed = [];
		if (Selected.IsEmpty) return false;
		var index = new Dictionary<(int Page, string Id), FlattenItem>();
		foreach (var item in current.Where(i => i.Protection == FlattenProtection.None))
			foreach (var m in item.Structure)
				if (!index.TryAdd((item.Page, m.Id), item)) return false;

		var result = new Dictionary<int, HashSet<string>>();
		foreach (var item in Selected)
		{
			if (item.Members.IsEmpty || !index.TryGetValue((item.Page, item.Members[0]), out var actual) ||
				actual.Protection != FlattenProtection.None || actual.Kind != item.Kind ||
				!item.Structure.SequenceEqual(actual.Structure) ||
				!item.Underlays.SequenceEqual(actual.Underlays) || item.Path?.Fingerprint != actual.Path?.Fingerprint) return false;
			if (!result.TryGetValue(item.Page, out var ids)) result.Add(item.Page, ids = new(StringComparer.Ordinal));
			foreach (var member in item.Structure)
				if (!ids.Add(member.Id)) return false;
		}
		removed = result;
		return true;
	}
}
