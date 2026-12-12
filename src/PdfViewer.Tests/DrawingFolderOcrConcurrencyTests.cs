using PdfViewer.Drawings;
using Xunit;

namespace PdfViewer.Tests;

public sealed class DrawingFolderOcrConcurrencyTests
{
	[Theory]
	[InlineData(1, 105, 3, 24, 1)]
	[InlineData(2, 105, 3, 24, 2)]
	[InlineData(4, 105, 3, 24, 4)]
	[InlineData(8, 105, 3, 24, 8)]
	[InlineData(8, 105, 13, 24, 7)]
	[InlineData(8, 105, 25, 24, 3)]
	[InlineData(8, 105, 48, 24, 2)]
	[InlineData(8, 105, 49, 24, 1)]
	[InlineData(8, 105, 3, 4, 4)]
	[InlineData(8, 1, 3, 24, 1)]
	[InlineData(8, 0, 3, 24, 1)]
	[InlineData(20, 105, 3, 24, 2)]
	public void BatchSelectionHonorsLimits(int requested, int rows, int largestMiB, int processors, int expected)
	{
		Assert.Equal(expected, DrawingFolderOcrConcurrency.SelectWorkerCount(requested, rows, largestMiB * 1024L * 1024, processors, 12L * 1024 * 1024 * 1024));
	}

	[Theory]
	[InlineData(800, 1)]
	[InlineData(3584, 2)]
	[InlineData(5120, 4)]
	[InlineData(8192, 8)]
	[InlineData(-1, 2)]
	public void AvailableMemoryCapsParallelBatches(int availableMiB, int expected)
	{
		long bytes = availableMiB < 0 ? -1 : availableMiB * 1024L * 1024;
		Assert.Equal(expected, DrawingFolderOcrConcurrency.SelectWorkerCount(8, 105, 3 * 1024 * 1024, 24, bytes));
	}
}
