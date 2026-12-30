// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer.WinUI;
using Xunit;
using Cell = PdfViewer.WinUI.MainWindow.SharpCell;

namespace PdfViewer.Tests;

public sealed class SharpPlanTests
{
	[Fact]
	public void WheelQuietPeriodFollowsCadenceWithoutDelayingIsolatedInput()
	{
		var plan = new MainWindow.WheelCadence();
		int Tick(long ms, int direction = 1, double cost = 10) => plan.Next(ms, direction, 0, 0, 0, cost);
		Assert.Equal(0, Tick(1000));
		Assert.Equal(0, Tick(1200));
		Assert.Equal(44, Tick(1235));
		Assert.InRange(Tick(1245), 16, 35);
		Assert.InRange(Tick(1255), 16, 27);
		Assert.InRange(Tick(1315, -1), 16, 31);
		Assert.InRange(Tick(1375, -1, 150), 61, 68);
		Assert.Equal(0, Tick(1600));
		Assert.Equal(16, Tick(1600));
		Assert.Equal(0, plan.Next(1610, 1, 1, 0, 0, 0));
		Assert.Equal(0, plan.Next(1620, 1, 1, 1, 0, 0));
		Assert.Equal(0, plan.Next(1630, 1, 1, 1, 90, 0));
	}

	[Fact]
	public void OnlyDenseSweepArmsOneShortReversalGuard()
	{
		var plan = new MainWindow.WheelCadence();
		int Next(long ms, int sign) => plan.Next(ms, sign, 0, 0, 0, 12);
		Assert.Equal(0, Next(10, 1));
		Assert.Equal(0, Next(210, -1));
		Assert.Equal(44, Next(245, -1));
		Assert.Equal(44, Next(280, -1));
		Assert.Equal(45, Next(545, 1));
		Assert.Equal(0, Next(720, -1));
		Assert.Equal(29, Next(740, -1));
		Assert.Equal(29, Next(760, -1));
		Assert.Equal(0, Next(1100, 1));
	}

	[Theory]
	[InlineData(795, 701, false)]
	[InlineData(1024, 768, false)]
	[InlineData(768, 701, true)]
	[InlineData(795, 820, true)]
	public void WarmOnlyMatchingCellExtent(int pixels, int viewport, bool expected) =>
		Assert.Equal(expected, MainWindow.CanWarmFullGrid(pixels, viewport));

	[Fact]
	public void CenterBeforeEdgesWithNoAddedRenderOrOverlap()
	{
		var cells = (from row in Enumerable.Range(0, 4)
			from column in Enumerable.Range(0, 10)
			select new Cell(column * 256, row * 256, column == 9 ? 73 : 256, 256)).ToList();
		var groups = MainWindow.PlanSharpGroups([.. cells], 2200, 510, default);
		Assert.Equal(2, groups.Count);
		Assert.Contains(cells[8], groups[0]);
		Assert.Equal(cells, groups.SelectMany(g => g).OrderBy(c => c.Y).ThenBy(c => c.X));
		cells.RemoveAt(21);
		var misses = MainWindow.PlanSharpGroups([.. cells], 980, 500, default);
		Assert.Equal(cells, misses.SelectMany(g => g).OrderBy(c => c.Y).ThenBy(c => c.X));
		Assert.All(misses, g => Assert.Equal(g.Sum(c => c.Width * c.Height),
			(g[^1].X + g[^1].Width - g[0].X) * (g[^1].Y + g[^1].Height - g[0].Y)));
	}

	[Fact]
	public void SupersededWorkStopsBeforeFirstGroup()
	{
		Assert.Throws<OperationCanceledException>(() => MainWindow.PlanSharpGroups(
			[new Cell(0,0,256,256)], 128, 128, new CancellationToken(true)));
	}
}
