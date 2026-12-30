// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace PdfViewer.Annotations;

public sealed record AnnotationBatchDocument(int PageCount, IReadOnlyDictionary<int, List<AnnotSpec>> Pages,
	IReadOnlyDictionary<int, AnnotationPageFrame> Frames, IReadOnlyDictionary<int, IReadOnlyList<ExternalPdfAnnotation>> External);

public sealed record AnnotationBatchOptions(bool SkipDuplicates = true, IReadOnlySet<string>? Selection = null,
	string? Kind = null, string? Author = null);

public sealed record AnnotationBatchRow(MigrationPair Pair, int Existing, int Count, int Replies,
	int Duplicates, int SkippedDuplicates, int Different, int Excluded,
	AnnotationPageFrame? TargetFrame, PdfRect? DisplayBounds, bool Outside, bool Resized, bool Rotated)
{
	public IReadOnlyList<PdfRect> Placements { get; internal init; } = [];
}

// Review owns only compact, immutable templates. No UI document, live page lists
// or writable assets survive into the handoff to the undo command.
public sealed class AnnotationBatchPlan
{
	private sealed record Recipe(int Page, AnnotationPageApplySource Source, byte[] Template, int[]? Indices);
	private sealed class Origin(AnnotationBatchComparison.Selection selection)
	{
		internal readonly AnnotationBatchComparison.Selection Selection = selection;
		internal readonly AnnotationPageApplySource? Source = selection.Members.Count == 0 ? null :
			AnnotationPageApplyPlan.Capture(selection.Members);
		internal AnnotationPageFrame? LastFrame;
		internal PdfPoint LastOffset;
		internal byte[]? Template;
	}

	private readonly List<Recipe> _recipes = [];
	private readonly List<AnnotationBatchRow> _rows = [];
	private readonly DateTime? _created;
	private long _metadata, _writable;
	private int _members;
	private AnnotationBatchPlan(DateTime? created) => _created = created;
	public IReadOnlyList<AnnotationBatchRow> Rows => _rows.AsReadOnly();
	public int PageCount => _recipes.Count;
	public bool CanCommit => PageCount > 0 && !_rows.Any(row => row.Outside);

	// Odd/even always refers to the physical (one-based) page number. In migration
	// this applies to the source before matching, never to the destination label.
	public static int[] Filter(ExtractionPages pages, int count, int parity, string exclude,
		int? omit = null, bool english = false)
	{
		if (count < 1 || parity is < 0 or > 2 || pages.Pages.Any(p => (uint)p >= count) ||
			omit is int original && (uint)original >= count) throw new ArgumentOutOfRangeException(nameof(pages));
		var except = string.IsNullOrWhiteSpace(exclude) ? [] :
			PdfExtractionSelection.Parse(exclude, count, english).Pages.ToHashSet();
		return pages.Pages.Where(p => p != omit && (parity == 0 || p % 2 == parity - 1) && !except.Contains(p))
			.Distinct().Order().ToArray();
	}

	public static AnnotationBatchPlan Review(IReadOnlyList<MigrationPair> pairs, AnnotationBatchDocument source,
		AnnotationBatchDocument destination, AnnotationBatchOptions options, CancellationToken token = default,
		IProgress<int>? progress = null)
	{
		token.ThrowIfCancellationRequested();
		bool applying = options.Selection != null;
		var plan = new AnnotationBatchPlan(applying ? DateTime.Now : null);
		var destinations = new HashSet<int>();
		var origins = new Dictionary<int, Origin>();
		if (source.PageCount <= 0 || destination.PageCount <= 0 || pairs.Count > 100000)
			throw new InvalidDataException("Invalid annotation page range.");
		foreach (var pair in pairs)
		{
			token.ThrowIfCancellationRequested();
			if ((uint)pair.Source >= source.PageCount || (pair.Target.HasValue != (pair.Match == MigrationMatch.Ready)) ||
				!double.IsFinite(pair.Offset.X) || !double.IsFinite(pair.Offset.Y) ||
				((applying || !pair.Target.HasValue) && !pair.Offset.Equals(default)) ||
				applying && (pair.Source != pairs[0].Source || pair.Target == pair.Source || !pair.Target.HasValue))
				throw new InvalidDataException("Invalid annotation page mapping.");
			if (pair.Target is not int target)
			{
				var items = source.Pages.GetValueOrDefault(pair.Source) ?? [];
				int skipped = AnnotationFlattenPlan.Inspect(new Dictionary<int,List<AnnotSpec>> { [pair.Source] = items },
					source.External.GetValueOrDefault(pair.Source) ?? []).Count;
				plan._rows.Add(new(pair, 0, 0, 0, 0, 0, 0, skipped, null, null, false, false, false));
			}
			else
			{
				if ((uint)target >= destination.PageCount || !destinations.Add(target) ||
					!source.Frames.TryGetValue(pair.Source, out var from) || !destination.Frames.TryGetValue(target, out var to) ||
					from?.Frame == null || to?.Frame == null || !from.IsValid || !to.IsValid)
					throw new InvalidDataException("Invalid annotation page geometry or duplicate target.");
				if (!origins.TryGetValue(pair.Source, out var origin))
				{
					origin = new(AnnotationBatchComparison.Select(source, pair.Source, options, token));
					origins.Add(pair.Source, origin);
					plan.Reserve(0, origin.Source?.FrozenBytes ?? 0, 0);
				}
				plan.Add(pair, origin, destination, target, from, to, options.SkipDuplicates, token);
			}
			if (plan._rows.Count % 16 == 0 || plan._rows.Count == pairs.Count) progress?.Report(plan._rows.Count);
		}
		token.ThrowIfCancellationRequested();
		return plan;
	}

	private void Add(MigrationPair pair, Origin origin, AnnotationBatchDocument destination, int target,
		AnnotationPageFrame from, AnnotationPageFrame to, bool skipDuplicates, CancellationToken token)
	{
		bool applying = _created.HasValue;
		var match = new AnnotationBatchComparison(destination, target, applying, token);
		bool resized = Math.Abs(from.Frame.CropWidth * from.UserUnit - to.Frame.CropWidth * to.UserUnit) > .01 ||
			Math.Abs(from.Frame.CropHeight * from.UserUnit - to.Frame.CropHeight * to.UserUnit) > .01;
		bool rotated = from.Frame.CropPage.Turns != to.Frame.CropPage.Turns;
		int count = 0, replies = 0;
		PdfRect? bounds = null;
		PdfRect[] placements = [];
		bool outside = false;
		if (origin.Source is { } source)
		{
			// A new sheet shape replaces the cache. Do not retain large templates for
			// every distinct skipped target, even if every page has a different size.
			if (origin.LastFrame != to || !origin.LastOffset.Equals(pair.Offset))
			{
				origin.Template = source.Place(from, to, _created, pair.Offset);
				origin.LastFrame = to;
				origin.LastOffset = pair.Offset;
			}
			byte[] template = origin.Template!;
			var placed = AnnotationPageApplySource.ReadTemplate(template);
			var selection = origin.Selection;
			var keep = new bool[placed.Count];
			foreach (var unit in selection.Units)
			{
				token.ThrowIfCancellationRequested();
				if (match.Existing > 0 && match.Duplicate(unit.Select(i => placed[i]).ToArray(),
					unit.Select(i => selection.Members[i]).ToArray(), applying) && skipDuplicates) continue;
				foreach (int i in unit) keep[i] = true;
				count++;
			}
			if (count != 0)
			{
				int[]? indices = null;
				long media = source.WritableBytesPerPage;
				if (count != selection.Units.Length)
				{
					indices = Enumerable.Range(0, placed.Count).Where(i => keep[i]).ToArray();
					placed = indices.Select(i => placed[i]).ToList();
					media = indices.Sum(source.MediaBytes);
					template = JsonSerializer.SerializeToUtf8Bytes(placed, AnnotationSaveState.MetadataOptions);
				}
				Reserve(placed.Count, 3L * template.Length + (long)AnnotationPageApplyPlan.PerItemOverhead * placed.Count, media);
				replies = placed.Count(a => a.Type == "reply");
				placements = placed.Where(a => a.Type != "reply").Select(a => Footprint(a, to)).ToArray();
				double left = placements.Min(p => p.X), top = placements.Min(p => p.Y);
				var box = new PdfRect(left, top, placements.Max(p => p.X + p.Width) - left, placements.Max(p => p.Y + p.Height) - top);
				bounds = box;
				outside = box.X < -.01 || box.Y < -.01 || box.X + box.Width > to.Frame.CropPage.DisplayWidth + .01 ||
					box.Y + box.Height > to.Frame.CropPage.DisplayHeight + .01;
				_recipes.Add(new(target, source, template, indices));
			}
		}
		_rows.Add(new(pair, match.Existing, count, replies, match.Duplicates, skipDuplicates ? match.Duplicates : 0,
			match.Different, origin.Selection.Excluded, to, bounds, outside, resized, rotated) { Placements = placements });
	}

	// The two opposite corners stored by a rotated text box can both be inside
	// the crop while the other two lie outside. Include the visible frame, leader,
	// markup quads, stamp outlines and curve extents in the review.
	private static PdfRect Footprint(AnnotSpec item, AnnotationPageFrame target)
	{
		var points = AnnotationAlignment.VisualPoints(item).Concat(AnnotationCurveGeometry.BoundsPoints(item));
		if (item.HasCallout) points = points.Concat(AnnotationCalloutGeometry.Controls(item));
		double left = double.PositiveInfinity, top = double.PositiveInfinity;
		double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
		foreach (var point in points)
		{
			left = Math.Min(left, point.X);
			top = Math.Min(top, point.Y);
			right = Math.Max(right, point.X);
			bottom = Math.Max(bottom, point.Y);
		}
		if (!double.IsFinite(right - left) || !double.IsFinite(bottom - top))
			throw new InvalidDataException("Invalid annotation footprint.");
		return target.Frame.ToDisplay(new(left, top, right - left, bottom - top));
	}

	private void Reserve(int count, long metadata, long media)
	{
		_members += count;
		_metadata += metadata;
		_writable += media;
		if (_members > (_created.HasValue ? AnnotationPageApplyPlan.MaxAppliedCopies : AnnotationPageApplyPlan.MaxCopies))
			throw new AnnotationPageApplyLimitException("Copies", PageCount);
		if (_metadata > AnnotationPageApplyPlan.MaxSerializedBytes || _metadata + _writable > AnnotationPageApplyPlan.MaxLiveBytes)
			throw new AnnotationPageApplyLimitException("Memory", PageCount);
	}

	public AnnotationPageCopy[] Prepare(CancellationToken token = default, IProgress<int>? progress = null)
	{
		token.ThrowIfCancellationRequested();
		if (!CanCommit) throw new InvalidOperationException("No applicable pages or out-of-page annotations.");
		return Materialize(token, progress);
	}

	internal AnnotationPageCopy[] Materialize(CancellationToken token, IProgress<int>? progress = null)
	{
		var result = new AnnotationPageCopy[_recipes.Count];
		for (int i = 0; i < result.Length; i++)
		{
			token.ThrowIfCancellationRequested();
			var page = _recipes[i];
			var items = AnnotationClipboard.AssignCopyIdentifiers(AnnotationPageApplySource.ReadTemplate(page.Template), _created);
			page.Source.AttachMedia(items, page.Indices);
			result[i] = new(page.Page, page.Source, page.Template, items, page.Indices, mediaReady: true);
			if ((i + 1) % 16 == 0 || i + 1 == result.Length) progress?.Report(i + 1);
		}
		token.ThrowIfCancellationRequested();
		return result;
	}
}
