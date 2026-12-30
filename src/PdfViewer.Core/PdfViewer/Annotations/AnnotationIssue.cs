// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

public enum AnnotationIssueStatus { Pending = 0, Corrected = 1, AwaitingReview = 2, Resolved = 3 }

public sealed class AnnotationIssueConflictException(int page, Guid id) : IOException(
	$"目标第 {page + 1} 页的问题 {id:N} 已有不同记录或落点。请核对后再迁移，或排除此页。")
{
	public int Page { get; } = page;
	public Guid IssueId { get; } = id;
}

public sealed record AnnotationIssueReview(AnnotationIssueStatus Status, string Discipline, string Assignee,
	string DrawingNumber, string Reviewer, DateTimeOffset RecordedAt, string Note)
{
	internal bool Valid => Enum.IsDefined(Status) && Discipline is { Length: <= 100 } && Assignee is { Length: <= 128 } &&
		DrawingNumber is { Length: <= 128 } && Reviewer is { Length: <= 512 } && RecordedAt != default && Note is { Length: <= 2048 };
}

// A logical issue survives version migration. The page-local annotation ID and
// reply links remain the PDF editor's responsibility. Changes append immutable
// entries, so the current state and the history can never diverge.
public sealed record AnnotationIssue(Guid Id, Guid? CopyOriginId, ImmutableArray<AnnotationIssueReview> History)
{
	public const int MaximumReviews = 128;
	[JsonIgnore] public AnnotationIssueReview Current => History[^1];
	[JsonIgnore] public bool IsValid => Id != Guid.Empty && CopyOriginId != Guid.Empty &&
		!History.IsDefaultOrEmpty && History.Length <= MaximumReviews && History.All(entry => entry is { Valid: true }) &&
		History.Sum(e => e.Note.Length + e.Discipline.Length + e.Assignee.Length + e.DrawingNumber.Length + e.Reviewer.Length) <= 65536;

	public static AnnotationIssue Record(AnnotationIssue? previous, AnnotationIssueReview entry)
	{
		if (previous is { IsValid: false } || entry is not { Valid: true })
			throw new InvalidDataException("Invalid issue history.");
		var next = previous == null ? new AnnotationIssue(Guid.NewGuid(), null, [entry]) :
			previous with { History = previous.History.Add(entry) };
		if (!next.IsValid) throw new InvalidDataException("Issue history limit exceeded.");
		return next;
	}

	internal AnnotationIssue Copy() => this with { Id = Guid.NewGuid(), CopyOriginId = CopyOriginId ?? Id };
	internal AnnotationIssue ForApplyComparison() => this with { Id = CopyOriginId ?? Id, CopyOriginId = null };

	internal bool SameAs(AnnotationIssue? other) => other != null && Id == other.Id && CopyOriginId == other.CopyOriginId &&
		History.AsSpan().SequenceEqual(other.History.AsSpan());
}

// Undo holds only the logical change. Rebind by page and ID after a document
// history restore or a batch redo, never by a stale reference or a global ID.
public sealed class AnnotationIssueChange
{
	private readonly int _page;
	private readonly string _anchor;
	private readonly AnnotationIssue? _before;
	private readonly AnnotationIssue _after;

	public AnnotationIssueChange(AnnotationIssueRow row, AnnotationIssueReview entry)
	{
		if (!row.Editable) throw new InvalidOperationException("Read-only annotation.");
		_page = row.Page;
		_anchor = row.Anchor;
		_before = row.Issue;
		_after = AnnotationIssue.Record(_before, entry);
	}

	public void Apply(IReadOnlyDictionary<int, List<AnnotSpec>> pages, bool undo)
	{
		var expected = undo ? _after : _before;
		if (!pages.TryGetValue(_page, out var marks) ||
			marks.SingleOrDefault(a => a.Id == _anchor) is not { ParentId: null, PageMeasurementScale: null } item ||
			item.Type == "reply" || item.AmbiguousSourceId || item.Locked ||
			!string.IsNullOrWhiteSpace(item.GroupId) && marks.Any(a => a.GroupId == item.GroupId && a.Locked) ||
			(expected == null ? item.TrackingIssue != null : !expected.SameAs(item.TrackingIssue)))
			throw new InvalidOperationException("The issue or its annotation changed.");
		item.TrackingIssue = undo ? _before : _after;
	}
}
