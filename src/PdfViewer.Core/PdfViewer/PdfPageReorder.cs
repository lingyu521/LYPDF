using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PdfViewer;

public static class PdfPageReorder
{
	public static PdfPageReorderResult Move(PdfDocument source, IEnumerable<int> selected, int insertionBoundary)
	{
		return Move(source, selected, insertionBoundary, null);
	}

	public static PdfPageReorderResult Move(PdfDocument source, IEnumerable<int> selected, int insertionBoundary, byte[]? serializedSnapshot)
	{
		using var snapshot = MoveToSnapshot(source, selected, insertionBoundary, out var plan, out var metrics, serializedSnapshot);
		using var lease = snapshot.Retain();
		return new PdfPageReorderResult(lease.Bytes.Span.ToArray(), plan) { Metrics = metrics };
	}

	public static PdfEditSnapshot MoveToSnapshot(PdfDocument source, IEnumerable<int> selected, int insertionBoundary,
		out PdfPageMovePlan move, out PdfPageReorderMetrics? metrics, byte[]? serializedSnapshot = null) =>
		MoveCore(source, selected, insertionBoundary, out move, out metrics, serializedSnapshot, null);

	// Reopen the exact frame instead of trusting a potentially modified native handle.
	public static PdfEditSnapshot MoveFrozen(PdfEditSnapshot frame, string path, IEnumerable<int> selected,
		int insertionBoundary, out PdfPageReorderMetrics? metrics)
	{
		using var source = frame.Open(path);
		return MoveCore(source, selected, insertionBoundary, out _, out metrics, null,
			frame.Normalized && frame.IsMapped ? frame : null);
	}

	private static PdfEditSnapshot MoveCore(PdfDocument source, IEnumerable<int> selected, int insertionBoundary,
		out PdfPageMovePlan move, out PdfPageReorderMetrics? metrics, byte[]? serializedSnapshot, PdfEditSnapshot? frozen)
	{
		ArgumentNullException.ThrowIfNull(source);
		PdfSignatureProtection.RequireUnsignedForRewrite(source.DocPtr);
		var clock = Stopwatch.StartNew();
		double previous = 0;
		var plan = move = PdfPageOrder.PlanMove(source.PageCount, selected, insertionBoundary);
		metrics = null;
		if (!plan.HasChanges)
			return frozen != null ? new PdfEditSnapshot(frozen.Retain(), true)
				: serializedSnapshot != null ? PdfEditSnapshot.FromBytes(serializedSnapshot)
				: source.SavePageSnapshot("无法建立页面排序快照。");

		int length = 0;
		double saveBeforeMs = 0;
		PdfPageInheritance.StructureProof proof = null!;
		PdfEditSnapshot prepared;
		if (frozen == null && serializedSnapshot == null)
		{
			prepared = source.SaveCheckedSnapshot("无法建立页面排序快照。", null, 0, bytes =>
			{
				saveBeforeMs = Lap();
				length = bytes.Length;
				return PdfPageInheritance.PrepareIncrement(bytes, source.PageCount, out proof);
			}, preparingMove: true);
		}
		else
		{
			using var baseline = frozen != null ? new PdfEditSnapshot(frozen.Retain(), true)
				: PdfEditSnapshot.FromBytes(serializedSnapshot!);
			length = baseline.Length;
			saveBeforeMs = Lap();
			prepared = PdfPageInheritance.PrepareMove(baseline, source.PageCount, out proof);
		}
		double prepareMs = Lap();
		double nativeMoveMs, saveAfterMs = 0, integrityMs = 0, labelsMs;
		int verified = 0;
		PdfEditSnapshot? result = null;
		try
		{
			bool hasLabels = Enumerable.Range(0, source.PageCount).Any(page => !string.IsNullOrEmpty(source.GetPageLabel(page)));
			string ExpectedLabel(int old) => hasLabels && string.IsNullOrEmpty(source.GetPageLabel(old))
				? (old + 1).ToString(CultureInfo.InvariantCulture) : source.GetPageLabel(old);

			using (var working = prepared.Open(source.FilePath))
			{
				prepared.Dispose(); // working owns the remaining reference
				working.ReleasePageCache();
				if (PdfiumNative.FPDF_MovePages(working.DocPtr, plan.SelectedPages,
					(uint)plan.SelectedPages.Length, plan.DestinationIndex) == 0)
					throw new IOException("页面移动失败，原文档保留。");
				nativeMoveMs = Lap();
				var labels = hasLabels ? plan.NewOrder.Select((old, index) =>
					new PageLabelRule { PageIndex = index, Prefix = ExpectedLabel(old) }).ToList() : null;
				result = working.SaveCheckedSnapshot("页面排序保存失败。", labels, source.PageCount, bytes =>
				{
					saveAfterMs = Lap();
					verified = PdfPageInheritance.VerifyReordered(proof, bytes, plan.NewOrder);
					integrityMs = Lap();
					return null;
				});
			}
			labelsMs = Lap();
			using var check = result.Open(source.FilePath);
			if (check.PageCount != source.PageCount)
				throw new IOException("页面排序结果页数不符。");
			for (int index = 0; index < check.PageCount; index++)
			{
				int old = plan.NewOrder[index];
				var expected = source.GetPageSize(old);
				var actual = check.GetPageSize(index);
				if (Math.Abs(expected.Width - actual.Width) > 0.01 || Math.Abs(expected.Height - actual.Height) > 0.01 ||
					source.GetPageRotation(old) != check.GetPageRotation(index) || ExpectedLabel(old) != check.GetPageLabel(index))
					throw new IOException("页面尺寸、旋转或标签校验失败，原文档保留。");
			}
			metrics = new PdfPageReorderMetrics(clock.Elapsed.TotalMilliseconds, saveBeforeMs, prepareMs, nativeMoveMs,
				saveAfterMs, integrityMs, labelsMs, Lap(), serializedSnapshot == null && frozen == null ? 2 : 1, verified, source.PageCount, length);
			return result;
		}
		catch
		{
			result?.Dispose();
			throw;
		}
		finally { prepared.Dispose(); }

		double Lap()
		{
			double totalMilliseconds = clock.Elapsed.TotalMilliseconds;
			double result = totalMilliseconds - previous;
			previous = totalMilliseconds;
			return result;
		}
	}
}
