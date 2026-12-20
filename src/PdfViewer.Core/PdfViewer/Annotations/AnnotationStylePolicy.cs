// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace PdfViewer.Annotations;

// Immutable facts only. No selection, view, document or mutable annotation escapes into a plan.
public readonly record struct FillTarget(int Page, string Id, string Type, bool Cloud, bool Locked,
	bool Highlight, string? GroupId, string? ParentId, bool Ambiguous = false)
{
	public static FillTarget Capture(int page, AnnotSpec mark) => new(page, mark.Id, mark.Type,
		RevisionCloudGeometry.IsCloud(mark), mark.Locked, mark.IsFillHighlight, mark.GroupId, mark.ParentId,
		mark.AmbiguousSourceId);
}

public enum FillDecision { Change, Unchanged, Unsupported, Locked, Ambiguous }
public enum FillStatus { Ready, NoChange, Locked, InvalidSelection }
public readonly record struct FillChange(string Id, bool Before, bool After);

public sealed record AnnotationStylePlan(int Page, FillStatus Status, ImmutableArray<FillDecision> Decisions,
	ImmutableArray<FillChange> Changes);

public static class AnnotationStylePolicy
{
	// Keep layout, composite symbols, ambiguous sources and special drawing previews on the full rebuild path.
	public static bool CanRedrawIndividually(AnnotSpec item) =>
		item.Type is ("line" or "polyline" or "rect" or "ellipse" or "polygon" or "arc") &&
		item.Measurement == null && item.Draft == null && string.IsNullOrEmpty(item.GroupId) &&
		!item.AmbiguousSourceId && !RevisionCloudGeometry.IsCloud(item) && !item.HasCallout;

	// Shape capability also applies to an empty fill. Format-painter capabilities differ.
	public static bool SupportsFill(string type, bool cloud) =>
		!cloud && (type is "rect" or "ellipse" or "polygon" or "arc");

	public static AnnotationStylePlan PlanFillHighlight(int page, IReadOnlyList<FillTarget> selection, bool enabled)
	{
		var decisions = ImmutableArray.CreateBuilder<FillDecision>(selection.Count);
		var changes = ImmutableArray.CreateBuilder<FillChange>();
		var ids = new HashSet<string>(StringComparer.Ordinal);
		bool invalid = page < 0 || selection.Count == 0, locked = false;
		foreach (var member in selection)
		{
			if (member.Ambiguous || member.Page != page || string.IsNullOrWhiteSpace(member.Id) || !ids.Add(member.Id))
			{
				invalid = true;
				decisions.Add(FillDecision.Ambiguous);
			}
			else if (member.Locked)
			{
				locked = true;
				decisions.Add(FillDecision.Locked);
			}
			else if (!SupportsFill(member.Type, member.Cloud)) decisions.Add(FillDecision.Unsupported);
			else if (member.Highlight == enabled) decisions.Add(FillDecision.Unchanged);
			else
			{
				decisions.Add(FillDecision.Change);
				changes.Add(new(member.Id, member.Highlight, enabled));
			}
		}
		var status = invalid ? FillStatus.InvalidSelection : locked ? FillStatus.Locked :
			changes.Count == 0 ? FillStatus.NoChange : FillStatus.Ready;
		return new(page, status, decisions.MoveToImmutable(), status == FillStatus.Ready ? changes.ToImmutable() : []);
	}

	// Validate the entire delta before touching the first member, even during undo/redo.
	// Document replacement may legitimately replace object references between commands.
	public static bool TryApply(AnnotationStylePlan plan, IReadOnlyList<AnnotSpec> page, bool reverse) =>
		TryApply(plan, page, reverse, out _);

	public static bool TryApply(AnnotationStylePlan plan, IReadOnlyList<AnnotSpec> page, bool reverse, out AnnotSpec[] changed)
	{
		changed = [];
		if (plan.Status != FillStatus.Ready || plan.Changes.IsDefaultOrEmpty) return false;
		var pending = new Dictionary<string, int>(StringComparer.Ordinal);
		var resolved = new AnnotSpec[plan.Changes.Length];
		for (int i = 0; i < resolved.Length; ++i)
			if (!pending.TryAdd(plan.Changes[i].Id, i)) return false;
		foreach (var mark in page)
		{
			if (!pending.TryGetValue(mark.Id, out int i)) continue;
			var change = plan.Changes[i];
			if (resolved[i] != null || mark.AmbiguousSourceId ||
				mark.IsFillHighlight != (reverse ? change.After : change.Before)) return false;
			resolved[i] = mark;
		}
		if (Array.IndexOf(resolved, null) >= 0) return false;
		for (int i = 0; i < resolved.Length; ++i)
			resolved[i].IsFillHighlight = reverse ? plan.Changes[i].Before : plan.Changes[i].After;
		changed = resolved;
		return true;
	}
}
