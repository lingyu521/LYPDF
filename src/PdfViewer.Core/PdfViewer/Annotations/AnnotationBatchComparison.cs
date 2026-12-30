// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace PdfViewer.Annotations;

// Match complete groups and discussions, never individual members. A destination
// occurrence can satisfy just one occurrence in the source.
internal sealed class AnnotationBatchComparison
{
	internal sealed record Selection(List<AnnotSpec> Members, int[][] Units, int Excluded);
	private readonly Dictionary<string, int> _remaining = new(StringComparer.Ordinal);
	private readonly HashSet<string> _positions = new(StringComparer.Ordinal);
	private readonly HashSet<Guid> _issues = [];
	private readonly int _target;
	internal int Existing { get; }
	internal int Duplicates { get; private set; }
	internal int Different { get; private set; }

	internal static Selection Select(AnnotationBatchDocument document, int page, AnnotationBatchOptions options,
		CancellationToken token)
	{
		var all = document.Pages.GetValueOrDefault(page) ?? [];
		var groups = Inspect(document, page, all);
		var unsafeIds = UnsafeIds(document, page, all);
		var accepted = new List<FlattenItem>();
		var ids = new HashSet<string>(StringComparer.Ordinal);
		int excluded = 0;
		foreach (var group in groups)
		{
			token.ThrowIfCancellationRequested();
			if (options.Selection is { } selection && !group.Members.Any(selection.Contains) &&
				!group.Replies.Any(selection.Contains)) continue;
			if (!Eligible(group, unsafeIds) || (options.Kind != null && group.Kind != options.Kind) ||
				(options.Author != null && !group.Authors.Contains(options.Author)))
			{
				excluded++;
				continue;
			}
			accepted.Add(group);
			ids.UnionWith(group.Members);
			ids.UnionWith(group.Replies);
		}
		// An explicit selection must never silently shrink to an incomplete subset.
		if (options.Selection != null && (options.Selection.Count == 0 || !ids.IsSupersetOf(options.Selection)))
			throw new InvalidDataException("Incomplete or unsupported annotation selection.");
		if (ids.Count > AnnotationClipboard.MaxItems) throw new AnnotationPageApplyLimitException("Copies", 0);
		var members = all.Where(a => ids.Contains(a.Id)).ToList();
		if (members.Any(a => a.ParentId != null && !ids.Contains(a.ParentId)))
			throw new InvalidDataException("Missing annotation parent.");
		var order = members.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
		return new(members, accepted.Select(g => g.Members.Concat(g.Replies).Select(id => order[id]).ToArray()).ToArray(), excluded);
	}

	internal AnnotationBatchComparison(AnnotationBatchDocument destination, int page, bool applying, CancellationToken token)
	{
		_target = page;
		var existing = destination.Pages.GetValueOrDefault(page) ?? [];
		var groups = Inspect(destination, page, existing);
		Existing = groups.Count;
		if (existing.Count == 0) return;
		if (!applying)
			foreach (var item in existing)
				if (item.TrackingIssue != null) _issues.Add(item.TrackingIssue.Id);
		var unsafeIds = UnsafeIds(destination, page, existing);
		var byId = existing.ToLookup(a => a.Id, StringComparer.Ordinal);
		foreach (var group in groups)
		{
			token.ThrowIfCancellationRequested();
			if (!Eligible(group, unsafeIds) || group.Members.Length + group.Replies.Length > AnnotationClipboard.MaxItems) continue;
			var unit = group.Members.Concat(group.Replies).Select(id => byId[id].Single()).ToArray();
			if (!TryKey(unit, unit, applying, out var key, out var position)) continue;
			_remaining[key] = _remaining.GetValueOrDefault(key) + 1;
			_positions.Add(position);
		}
	}

	internal bool Duplicate(AnnotSpec[] unit, AnnotSpec[] media, bool applying)
	{
		// The full projected group, not the issue ID, decides equality. Matching
		// IDs with diverged discussions, status or corrected placement need review.
		if (_positions.Count != 0 && TryKey(unit, media, applying, out var key, out var position))
		{
			if (_remaining.GetValueOrDefault(key) > 0)
			{
				_remaining[key]--;
				Duplicates++;
				return true;
			}
			if (!_remaining.ContainsKey(key) && _positions.Contains(position)) Different++;
		}
		if (!applying && _issues.Count > 0)
			foreach (var member in unit)
				if (member.TrackingIssue is { } issue && _issues.Contains(issue.Id))
					throw new AnnotationIssueConflictException(_target, issue.Id);
		return false;
	}

	private static List<FlattenItem> Inspect(AnnotationBatchDocument doc, int page, List<AnnotSpec> items) =>
		AnnotationFlattenPlan.Inspect(new Dictionary<int, List<AnnotSpec>> { [page] = items },
			doc.External.GetValueOrDefault(page) ?? []);

	private static HashSet<string> UnsafeIds(AnnotationBatchDocument doc, int page, List<AnnotSpec> items)
	{
		// A locked parent can still have a native reply (FlattenProtection.Locked takes precedence).
		var ids = items.Where(a => !AnnotationClipboard.SupportsCopy(a)).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
		foreach (var native in doc.External.GetValueOrDefault(page) ?? [])
			if (!string.IsNullOrEmpty(native.ParentMarkupId)) ids.Add(native.ParentMarkupId);
		return ids;
	}

	private static bool Eligible(FlattenItem group, HashSet<string> unsafeIds) =>
		group.Protection is FlattenProtection.None or FlattenProtection.Locked &&
		!group.Members.Any(unsafeIds.Contains) && !group.Replies.Any(unsafeIds.Contains);

	private static bool TryKey(AnnotSpec[] members, AnnotSpec[] media, bool applying, out string key, out string position)
	{
		key = position = "";
		var ids = members.Select((a, i) => (a.Id, Local: i.ToString(CultureInfo.InvariantCulture)))
			.ToDictionary(x => x.Id, x => x.Local, StringComparer.Ordinal);
		var groups = new Dictionary<string, string>(StringComparer.Ordinal);
		var normalized = new AnnotSpec[members.Length];
		for (int i = 0; i < members.Length; i++)
		{
			var item = members[i];
			string? parent = null, group = null;
			if (item.ParentId != null && !ids.TryGetValue(item.ParentId, out parent)) return false;
			if (item.GroupId is { Length: > 0 } name)
			{
				if (name.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal))
				{
					if (!ids.TryGetValue(name[RevuMarkupInterop.GroupPrefix.Length..], out var root)) return false;
					group = RevuMarkupInterop.GroupPrefix + root;
				}
				else if (!groups.TryGetValue(name, out group))
					groups[name] = group = groups.Count.ToString(CultureInfo.InvariantCulture);
			}
			normalized[i] = item.ForBatchComparison(ids[item.Id], parent, group, applying, media[i]);
		}
		// The geometry key is only a warning. Skipping requires all persisted fields,
		// thread structure, order, author, lock state and both asset digests to match.
		key = AnnotationSaveState.PageFingerprint(normalized);
		position = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
			members.Where(a => a.Type != "reply").Select(a => new { a.Type, a.Pts, a.Rotation, a.Color }))));
		return true;
	}
}
