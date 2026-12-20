// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationSaveUpgradeTests
{
	[Fact]
	public void FailedAttemptRestoresLegacyFlagsAndCachedDimensions()
	{
		var cloud = new AnnotSpec { Type = "rect", LineStyle = LineStyles.RevisionCloud, RequiresSharedMarkupSave = true };
		var ink = new AnnotSpec { Type = "line", HasLegacyInkLine = true };
		var dimension = new AnnotSpec { Type = "line", Pts = [new(1,1),new(8,8)],
			Measurement = new() { Version = 2, Kind = MeasurementKind.Length, LabelOutline = [[new(1,1)]] } };
		dimension.Measurement.LabelCacheKey = MeasurementGeometry.LabelCacheKey(dimension);
		var upgrade = new AnnotationSaveUpgrades();
		upgrade.Apply([cloud,ink,dimension]);
		Assert.True(cloud.HasOutlineOnlyCloudAppearance);
		Assert.False(cloud.RequiresSharedMarkupSave);
		Assert.False(ink.HasLegacyInkLine);
		Assert.Equal(MeasurementSpec.AlignedDimensionVersion, dimension.Measurement.Version);
		upgrade.Rollback();
		Assert.False(cloud.HasOutlineOnlyCloudAppearance);
		Assert.True(cloud.RequiresSharedMarkupSave);
		Assert.True(ink.HasLegacyInkLine);
		Assert.Equal(2, dimension.Measurement.Version);
		dimension.Measurement.LabelCacheKey = "outdated";
		upgrade.Apply([dimension]);
		Assert.Equal(2, dimension.Measurement.Version);
	}

	[Fact]
	public void RedrawRequiresIndependentGeometry()
	{
		var item = new AnnotSpec { Type = "rect" };
		Assert.True(AnnotationStylePolicy.CanRedrawIndividually(item));
		item.GroupId = "group";
		Assert.False(AnnotationStylePolicy.CanRedrawIndividually(item));
		item.GroupId = null;
		item.LineStyle = LineStyles.RevisionCloud;
		Assert.False(AnnotationStylePolicy.CanRedrawIndividually(item));
		item.LineStyle = LineStyles.Solid;
		item.Measurement = new();
		Assert.False(AnnotationStylePolicy.CanRedrawIndividually(item));
		item.Measurement = null;
		item.Type = "snapshot";
		Assert.False(AnnotationStylePolicy.CanRedrawIndividually(item));
	}
}
