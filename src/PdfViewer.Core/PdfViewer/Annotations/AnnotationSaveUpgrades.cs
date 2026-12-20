// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace PdfViewer.Annotations;

// Only explicit saves upgrade old appearances. Each attempt owns its rollback data.
public sealed class AnnotationSaveUpgrades
{
	private readonly record struct Change(AnnotSpec Item, bool Ink, bool Shared, bool Cloud,
		MeasurementSpec? Measurement, int? OldDimensionVersion, bool Path);

	private readonly List<Change> _changes = new();

	private static Change? Plan(AnnotSpec item)
	{
		bool cloud = RevisionCloudGeometry.IsCloud(item) && !item.HasOutlineOnlyCloudAppearance;
		int? dimension = null;
		bool path = false;
		if (item.Measurement is { } m)
		{
			bool oldDimension = m.Version < MeasurementSpec.AlignedDimensionVersion &&
				MeasurementGeometry.IsLinearDimension(m.Kind);
			bool oldPath = !m.HasStyledPathAppearance && (m.Kind switch
			{
				MeasurementKind.Area => item.HasFillContent || item.LineStyle != LineStyles.Solid,
				MeasurementKind.Polylength => item.Arrow != ArrowStyles.None || item.ArrowTail != ArrowStyles.None ||
					item.LineStyle != LineStyles.Solid,
				_ => false
			});
			if ((oldDimension || oldPath) && m.LabelOutline is { Count: > 0 } &&
				MeasurementGeometry.Valid(item.Pts, m.Kind) && m.LabelCacheKey == MeasurementGeometry.LabelCacheKey(item))
			{
				if (oldDimension) dimension = m.Version;
				path = oldPath;
			}
		}
		if (!item.HasLegacyInkLine && !item.RequiresSharedMarkupSave && !cloud && dimension == null && !path)
			return null;
		return new(item, item.HasLegacyInkLine, item.RequiresSharedMarkupSave, cloud, item.Measurement, dimension, path);
	}

	public void Apply(IEnumerable<AnnotSpec> items)
	{
		foreach (var item in items)
		{
			if (Plan(item) is not { } change) continue;
			_changes.Add(change);
			if (change.Ink) item.HasLegacyInkLine = false;
			if (change.Shared) item.RequiresSharedMarkupSave = false;
			if (change.Cloud) item.HasOutlineOnlyCloudAppearance = true;
			if (change.OldDimensionVersion != null) change.Measurement!.Version = MeasurementSpec.AlignedDimensionVersion;
			if (change.Path) change.Measurement!.HasStyledPathAppearance = true;
		}
	}

	public void Rollback()
	{
		for (int i = _changes.Count - 1; i >= 0; --i)
		{
			var change = _changes[i];
			if (change.Ink) change.Item.HasLegacyInkLine = true;
			if (change.Shared) change.Item.RequiresSharedMarkupSave = true;
			if (change.Cloud) change.Item.HasOutlineOnlyCloudAppearance = false;
			if (change.OldDimensionVersion is int version) change.Measurement!.Version = version;
			if (change.Path) change.Measurement!.HasStyledPathAppearance = false;
		}
		_changes.Clear();
	}
}
