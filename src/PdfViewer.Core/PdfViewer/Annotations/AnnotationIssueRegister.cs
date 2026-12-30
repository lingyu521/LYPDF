// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

// This snapshot keeps only existing strings, IDs and dates. It never references
// a document, markup, preview bitmap, geometry or editable asset.
public sealed record AnnotationIssueMessage(string Id, string? ParentId, string Author, DateTime Created, string Text, string Note);

public sealed record AnnotationIssueRow(int Page, string Label, string Anchor, AnnotationIssue? Issue, bool Editable,
	ImmutableArray<AnnotationIssueMessage> Members, ImmutableArray<AnnotationIssueMessage> Replies)
{
	public string DrawingNumber => Issue?.Current.DrawingNumber is { Length: > 0 } number ? number : Label;
	public string Description => !string.IsNullOrWhiteSpace(Original.Text) ? Original.Text :
		Members.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.Text))?.Text ??
		Issue?.History.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Note))?.Note ?? "";
	public AnnotationIssueMessage Original => Members.First(m => m.Id == Anchor);
	public bool Unresolved => Issue != null && Issue.Current.Status != AnnotationIssueStatus.Resolved;
}

public sealed record AnnotationIssueFilter(string Discipline = "", string Person = "", AnnotationIssueStatus? Status = null,
	string DrawingNumber = "", bool UnresolvedOnly = false, string Assignee = "", string Keyword = "")
{
	public bool Matches(AnnotationIssueRow row)
	{
		if (row.Issue is not { } issue || UnresolvedOnly && !row.Unresolved) return false;
		var current = issue.Current;
		return (!Status.HasValue || current.Status == Status.Value) &&
			Contains(current.Discipline, Discipline) && Contains(current.Assignee, Assignee) &&
			(Keyword.Length == 0 || Contains(row.DrawingNumber, Keyword) || Contains(row.Label, Keyword) ||
				row.Members.Any(MessageMatches) || row.Replies.Any(MessageMatches) ||
				issue.History.Any(h => Contains(h.Note, Keyword) || Contains(h.Reviewer, Keyword))) &&
			(Contains(row.DrawingNumber, DrawingNumber) || Contains(row.Label, DrawingNumber)) &&
			(Contains(current.Assignee, Person) || row.Members.Any(m => Contains(m.Author, Person)) ||
				row.Replies.Any(m => Contains(m.Author, Person)) || issue.History.Any(h => Contains(h.Reviewer, Person)));

		bool MessageMatches(AnnotationIssueMessage m) =>
			Contains(m.Author, Keyword) || Contains(m.Text, Keyword) || Contains(m.Note, Keyword);
		static bool Contains(string value, string query) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
	}
}

public static class AnnotationIssueRegister
{
	public const int MaxIssues = 20000;
	public const int MaxMessages = 100000;

	public static AnnotationIssueRow[] Read(IReadOnlyDictionary<int, List<AnnotSpec>> pages, Func<int, string> label,
		CancellationToken token = default)
	{
		var rows = new List<AnnotationIssueRow>();
		int messages = 0;
		foreach (var (page, items) in pages.OrderBy(p => p.Key))
		{
			token.ThrowIfCancellationRequested();
			int expected = items.Count(a => a.TrackingIssue != null);
			if (expected == 0) continue;
			int start = rows.Count;
			foreach (var row in Page(page, items, label(page), includeOrdinary: false, token))
			{
				messages = checked(messages + row.Members.Length + row.Replies.Length);
				if (rows.Count >= MaxIssues || messages > MaxMessages)
					throw new InvalidDataException("Issue list limit exceeded.");
				rows.Add(row);
			}
			if (rows.Count - start != expected)
				throw new InvalidDataException($"Page {page + 1} contains an ambiguous issue anchor.");
		}
		return rows.ToArray();
	}

	public static IEnumerable<AnnotationIssueRow> Page(int page, List<AnnotSpec> items, string label,
		bool includeOrdinary, CancellationToken token = default)
	{
		if (page < 0) throw new ArgumentOutOfRangeException(nameof(page));
		token.ThrowIfCancellationRequested();
		var groups = AnnotationFlattenPlan.Inspect(new Dictionary<int, List<AnnotSpec>> { [page] = items }, []);
		var index = items.ToLookup(a => a.Id, StringComparer.Ordinal);
		foreach (var group in groups)
		{
			token.ThrowIfCancellationRequested();
			if (group.Members.IsEmpty || group.Members.Concat(group.Replies).Any(id => index[id].Count() != 1)) continue;
			AnnotSpec Find(string id) => index[id].Single();
			var marked = group.Members.Select(Find).Where(a => a.TrackingIssue != null).ToArray();
			if (marked.Length == 0 && !includeOrdinary) continue;
			if (marked.Any(m => !m.TrackingIssue!.IsValid)) throw new InvalidDataException("Invalid issue history.");
			bool editable = group.Protection == FlattenProtection.None && group.Members.All(id =>
				Find(id).ParentId == null && AnnotationClipboard.SupportsCopy(Find(id)));
			if (marked.Length <= 1)
			{
				var anchor = marked.FirstOrDefault() ?? Find(group.Members[0]);
				var members = group.Members.Select(id => Message(Find(id))).ToImmutableArray();
				var replies = group.Replies.Select(id => Message(Find(id))).OrderBy(m => m.Created).ToImmutableArray();
				yield return new(page, label, anchor.Id, anchor.TrackingIssue, editable, members, replies);
				continue;
			}
			// Independently marked roots can later be grouped. A filtered export
			// must not attach the other issue's description or replies to this one.
			var children = group.Replies.Select(Find).ToLookup(a => a.ParentId, StringComparer.Ordinal);
			foreach (var anchor in marked)
			{
				var replies = new List<AnnotationIssueMessage>();
				var queue = new Queue<string>();
				queue.Enqueue(anchor.Id);
				while (queue.TryDequeue(out var parent))
					foreach (var reply in children[parent])
					{
						replies.Add(Message(reply));
						queue.Enqueue(reply.Id);
					}
				yield return new(page, label, anchor.Id, anchor.TrackingIssue, editable,
					[Message(anchor)], replies.OrderBy(m => m.Created).ToImmutableArray());
			}
		}

		static AnnotationIssueMessage Message(AnnotSpec item) => new(item.Id, item.ParentId, item.Author ?? "", item.Created,
			item.Type == "reply" ? item.Text ?? "" : item.IssueText, item.Note ?? "");
	}

	public static AnnotationIssueRow? Resolve(int page, List<AnnotSpec> items, string label, AnnotSpec selected)
	{
		if (!items.Contains(selected)) return null;
		var candidates = Page(page, items, label, true).Where(row =>
			row.Members.Any(m => m.Id == selected.Id) || row.Replies.Any(m => m.Id == selected.Id)).ToArray();
		return candidates.Length == 1 ? candidates[0] : candidates.FirstOrDefault(r => r.Anchor == selected.Id);
	}
}
