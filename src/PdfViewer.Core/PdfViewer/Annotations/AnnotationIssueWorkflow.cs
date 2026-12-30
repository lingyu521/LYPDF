// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Annotations;

// Neither the logical issue ID (which can survive a migration) nor the page-local
// annotation ID is sufficient on its own. The UI scopes these keys to a tab.
public readonly record struct AnnotationIssueKey(int Page, string Anchor, Guid IssueId)
{
	public static AnnotationIssueKey Of(AnnotationIssueRow row) => new(row.Page, row.Anchor, row.Issue!.Id);

	public static AnnotationIssueKey? Next(IReadOnlyList<AnnotationIssueRow> visible, AnnotationIssueKey? current, int direction)
	{
		int step = direction < 0 ? -1 : 1;
		int index = step < 0 ? 0 : -1;
		for (int i = 0; i < visible.Count; i++)
			if (Of(visible[i]) == current) { index = i; break; }
		for (int i = 0; i < visible.Count; i++)
		{
			index = (index + step + visible.Count) % visible.Count;
			if (visible[index].Unresolved && Of(visible[index]) != current) return Of(visible[index]);
		}
		return null;
	}
}

public sealed record AnnotationIssueUpdate(AnnotationIssueStatus? Status, string? Discipline, string? Assignee,
	string Reviewer, DateTimeOffset RecordedAt, string Note)
{
	public AnnotationIssueReview? Review(AnnotationIssueReview previous)
	{
		if (Status == AnnotationIssueStatus.Resolved && string.IsNullOrWhiteSpace(Note))
			throw new InvalidDataException("A common review note is required to resolve issues in bulk.");
		var next = previous with { Status = Status ?? previous.Status, Discipline = Discipline ?? previous.Discipline,
			Assignee = Assignee ?? previous.Assignee };
		if (next == previous && string.IsNullOrWhiteSpace(Note)) return null;
		return next with { Note = Note, RecordedAt = RecordedAt, Reviewer = Reviewer };
	}
}

// Keep only immutable review deltas in history. Each replay validates all target
// pages and group/reply locks before assigning even the first new value.
public sealed class AnnotationIssueBatch
{
	private sealed record Change(int Page, string Anchor, AnnotationIssue Before, AnnotationIssue After);
	private readonly Change[] _changes;
	public int Count => _changes.Length;

	public AnnotationIssueBatch(IEnumerable<AnnotationIssueRow> selection, AnnotationIssueUpdate update)
	{
		var seen = new HashSet<(int, string)>();
		var changes = new List<Change>();
		foreach (var row in selection)
		{
			if (!row.Editable || row.Issue is not { IsValid: true } before || !seen.Add((row.Page, row.Anchor)))
				throw new InvalidOperationException("Ambiguous or read-only issue.");
			if (update.Review(before.Current) is { } entry)
				changes.Add(new(row.Page, row.Anchor, before, AnnotationIssue.Record(before, entry)));
		}
		_changes = changes.ToArray();
	}

	public void Apply(IReadOnlyDictionary<int, List<AnnotSpec>> pages, bool undo)
	{
		var targets = new List<(AnnotSpec Item, AnnotationIssue Value)>(Count);
		foreach (var group in _changes.GroupBy(change => change.Page))
		{
			if (!pages.TryGetValue(group.Key, out var items)) throw Changed();
			var rows = AnnotationIssueRegister.Page(group.Key, items, "", false).ToDictionary(r => r.Anchor, StringComparer.Ordinal);
			var index = items.ToLookup(a => a.Id, StringComparer.Ordinal);
			foreach (var change in group)
			{
				var expected = undo ? change.After : change.Before;
				if (!rows.TryGetValue(change.Anchor, out var row) || !row.Editable || !expected.SameAs(row.Issue))
					throw Changed();
				targets.Add((index[change.Anchor].Single(), undo ? change.Before : change.After));
			}
		}
		foreach (var (item, value) in targets) item.TrackingIssue = value;

		static InvalidOperationException Changed() => new("The selected issues have changed or become read-only.");
	}
}

// A reply is a real child annotation, independent of status and review history.
// Rebind after a page-history restore using the original page and root identity.
public sealed class AnnotationIssueReply
{
	private readonly int _page;
	private readonly AnnotationIssue _issue;
	private readonly AnnotSpec _reply;

	public AnnotationIssueReply(AnnotationIssueRow row, AnnotSpec parent, string text, string author, DateTime created)
	{
		if (!row.Editable || row.Issue is not { IsValid: true } issue || parent.Id != row.Anchor ||
			!issue.SameAs(parent.TrackingIssue) || string.IsNullOrWhiteSpace(text) || text.Length > 2048)
			throw new InvalidOperationException("Invalid reply or stale issue.");
		_page = row.Page;
		_issue = issue;
		_reply = new AnnotSpec { Type = "reply", Text = text, Author = author, Created = created,
			ParentId = parent.Id, Color = parent.Color, Pts = [parent.Pts.FirstOrDefault()] };
	}

	public void Apply(IReadOnlyDictionary<int, List<AnnotSpec>> pages, bool undo)
	{
		if (!pages.TryGetValue(_page, out var items) ||
			items.SingleOrDefault(a => a.Id == _reply.ParentId) is not { } parent ||
			AnnotationIssueRegister.Resolve(_page, items, "", parent) is not { Editable: true } current ||
			!_issue.SameAs(current.Issue)) throw Changed();
		var existing = items.SingleOrDefault(a => a.Id == _reply.Id);
		if (undo)
		{
			if (existing?.Type != "reply" || existing.ParentId != parent.Id || existing.Text != _reply.Text ||
				items.Any(a => a.ParentId == _reply.Id)) throw Changed();
			items.Remove(existing);
		}
		else
		{
			if (existing != null) throw Changed();
			items.Add(_reply);
		}

		static InvalidOperationException Changed() => new("The issue discussion changed.");
	}
}
