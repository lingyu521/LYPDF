// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

// Imported sheets may use a distinct OCG dictionary for the same CAD layer.
// On the source page and whenever a selected OCG exists, identity wins.
// Never choose between two unselected namesakes on the same sheet.
internal sealed class LayerTintScope
{
	private readonly int[] _selected;
	private readonly PdfLayer[][] _families;
	internal PdfLayer[] Candidates { get; }

	internal LayerTintScope(IReadOnlyList<PdfLayer> layers, int[] selected)
	{
		_selected = selected;
		var ids = selected.ToHashSet();
		_families = layers.Where(l => !string.IsNullOrWhiteSpace(l.Name))
			.GroupBy(l => l.Name, StringComparer.Ordinal)
			.Where(g => g.Any(l => ids.Contains(l.Index) && !l.Locked) && g.Any(l => !ids.Contains(l.Index)))
			.Select(g => g.ToArray()).ToArray();
		Candidates = _families.SelectMany(g => g).ToArray();
	}

	internal int[] Resolve(IReadOnlySet<int>? used, out bool ambiguous)
	{
		ambiguous = used == null && Candidates.Length > 0;
		if (used == null || Candidates.Length == 0) return _selected;
		var result = _selected.ToHashSet();
		foreach (var family in _families)
		{
			var present = family.Where(l => used.Contains(l.Index)).ToArray();
			if (present.Length == 0 || present.Any(l => result.Contains(l.Index))) continue;
			if (present.Length != 1) { ambiguous = true; continue; }
			// The color engine skips locked objects (including ancestor forms).
			result.Add(present[0].Index);
		}
		return result.ToArray();
	}
}
