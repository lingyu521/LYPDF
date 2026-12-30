// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using PdfViewer.Annotations;

namespace PdfViewer.Drawings;

public enum RevisionMatch { Paired, Added, Unmatched, Blank, Duplicate, Skipped, Released }
public enum RevisionDifference { Unchecked, Suspected, SampleMatches, Failed }

public sealed record DrawingRevisionRow(int? Old, int? New, string Number, RevisionMatch Match,
	bool Manual = false, bool Confirmed = false, PdfPoint Offset = default,
	RevisionDifference Difference = RevisionDifference.Unchecked)
{
	public MigrationPair Pair => Match == RevisionMatch.Paired && Old is int from && New is int to
		? new(from, to, Number) { Offset = Offset } : throw new InvalidOperationException("Missing revision pair.");
}

// Only page identities and review decisions live for the whole book. Every change
// replaces the row so that a late comparison or preview cannot confirm another pair.
public sealed class DrawingRevisionBook
{
	private readonly DrawingRevisionRow[] _old, _new;
	private readonly int?[] _used;
	private readonly RevisionMatch[] _unpaired, _available;
	private readonly Dictionary<int, DrawingRevisionRow> _skipped = [];
	public int OldCount => _old.Length;
	public int NewCount => _new.Length;
	public IEnumerable<DrawingRevisionRow> Rows => _old.Concat(_new.Where((_, i) => !_used[i].HasValue));
	public MigrationPair[] Confirmed => _old.Where(row => row.Confirmed).Select(row => row.Pair).ToArray();
	public DrawingRevisionRow this[int page] => _old[page];

	public DrawingRevisionBook(IReadOnlyList<string> oldNumbers, IReadOnlyList<string> newNumbers)
	{
		var matches = AnnotationMigration.ByNumber(Enumerable.Range(0, oldNumbers.Count), oldNumbers, newNumbers);
		_old = matches.Select(p => new DrawingRevisionRow(p.Source, p.Target, p.Number, Classify(p.Match, false))).ToArray();
		_unpaired = _old.Select(row => row.New.HasValue ? RevisionMatch.Unmatched : row.Match).ToArray();
		_used = new int?[newNumbers.Count];
		foreach (var pair in matches)
			if (pair.Target is int page) _used[page] = pair.Source;
		_new = AnnotationMigration.ByNumber(Enumerable.Range(0, newNumbers.Count), newNumbers, oldNumbers)
			.Select(p => new DrawingRevisionRow(null, p.Source, p.Number, Classify(p.Match, true))).ToArray();
		_available = _new.Select(row => row.Match).ToArray();
	}

	private static RevisionMatch Classify(MigrationMatch match, bool newer) => match switch
	{
		MigrationMatch.Ready => newer ? RevisionMatch.Released : RevisionMatch.Paired,
		MigrationMatch.MissingNumber => RevisionMatch.Blank,
		MigrationMatch.NoTarget => newer ? RevisionMatch.Added : RevisionMatch.Unmatched,
		_ => RevisionMatch.Duplicate
	};

	public string NewNumber(int page) => _new[page].Number;
	public bool NewSkipped(int page) => _new[page].Match == RevisionMatch.Skipped;
	public int? AssignedTo(int page) => _used[page];

	public void Remap(DrawingRevisionRow row, int target)
	{
		int page = Verify(row);
		if ((uint)target >= _new.Length) throw new ArgumentOutOfRangeException(nameof(target));
		if (_used[target] is int other && other != page) throw new InvalidOperationException("Page already paired.");
		if (NewSkipped(target)) throw new InvalidOperationException("Destination explicitly skipped.");
		if (row.New == target) return;
		if (row.New is int previous) Release(previous);
		_used[target] = page;
		_skipped.Remove(page);
		_old[page] = new(page, target, row.Number, RevisionMatch.Paired, Manual: true);
	}

	private void Release(int target)
	{
		_used[target] = null;
		_new[target] = new(null, target, _new[target].Number, _available[target]);
	}

	public void Skip(DrawingRevisionRow row)
	{
		if (row.Old == null && row.New is int index && !_used[index].HasValue && ReferenceEquals(_new[index], row))
		{
			_new[index] = row with { Match = row.Match == RevisionMatch.Skipped ? _available[index] : RevisionMatch.Skipped };
			return;
		}
		int page = Verify(row);
		if (_skipped.Remove(page, out var prior))
		{
			// Restoring must never displace a newer mapping or revive a previous approval.
			if (prior.New is int to && (_used[to].HasValue || NewSkipped(to)))
				_old[page] = new(page, null, row.Number, _unpaired[page]);
			else
			{
				if (prior.New is int dest) _used[dest] = page;
				_old[page] = prior with { Confirmed = false };
			}
			return;
		}
		_skipped.Add(page, row);
		if (row.New is int previous) Release(previous);
		_old[page] = new(page, null, row.Number, RevisionMatch.Skipped);
	}

	public void Confirm(DrawingRevisionRow row, bool confirmed, PdfPoint? offset = null)
	{
		int page = Verify(row);
		if (row.New == null || offset is PdfPoint p && (!double.IsFinite(p.X) || !double.IsFinite(p.Y)))
			throw new InvalidOperationException("Invalid calibration.");
		_old[page] = row with { Confirmed = confirmed, Offset = offset ?? row.Offset };
	}

	public void SetDifference(DrawingRevisionRow row, RevisionDifference result)
	{
		int page = Verify(row);
		if (row.New == null) throw new InvalidOperationException("No destination page.");
		_old[page] = row with { Difference = result };
	}

	private int Verify(DrawingRevisionRow row) => row.Old is int index && (uint)index < _old.Length &&
		ReferenceEquals(_old[index], row) ? index : throw new InvalidOperationException("Revision pairing changed.");
}
