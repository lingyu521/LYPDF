using System;

namespace PdfViewer.Drawings;

public static class DrawingFolderOcrConcurrency
{
	public const int SingleWorker = 1;
	public const int DefaultWorkers = 2;
	public const int MaximumWorkers = 8;
	private const long MaximumParallelSourceBytes = 48L * 1024 * 1024;
	private const long ParallelSourceBudgetBytes = 2 * MaximumParallelSourceBytes;
	private const long ReservedPhysicalMemory = 2L * 1024 * 1024 * 1024;
	private const long EstimatedWorkerMemory = 768L * 1024 * 1024;

	public static int Normalize(int requested) =>
		requested is SingleWorker or DefaultWorkers or 4 or MaximumWorkers ? requested : DefaultWorkers;

	public static int SelectWorkerCount(int requested, int eligibleRows, long largestSource, int logicalProcessors, long availablePhysicalBytes)
	{
		if (eligibleRows < 2 || largestSource > MaximumParallelSourceBytes)
		{
			return SingleWorker;
		}

		// Each active row can hold the original bytes and a separate native document copy.
		int fileBudget = largestSource > 0 ? (int)(ParallelSourceBudgetBytes / largestSource) : MaximumWorkers;
		int memoryBudget = availablePhysicalBytes < 0
			? DefaultWorkers
			: (int)Math.Clamp((availablePhysicalBytes - ReservedPhysicalMemory) / EstimatedWorkerMemory, SingleWorker, MaximumWorkers);
		int count = Math.Min(Normalize(requested), Math.Min(eligibleRows, Math.Min(logicalProcessors, Math.Min(fileBudget, memoryBudget))));
		return Math.Max(SingleWorker, count);
	}
}
