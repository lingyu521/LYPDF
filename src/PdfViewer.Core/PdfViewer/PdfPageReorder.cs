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
		ArgumentNullException.ThrowIfNull(source, "source");
		PdfSignatureProtection.RequireUnsignedForRewrite(source.DocPtr);
		Stopwatch clock = Stopwatch.StartNew();
		double previous = 0.0;
		PdfPageMovePlan pdfPageMovePlan = PdfPageOrder.PlanMove(source.PageCount, selected, insertionBoundary);
		int num = 0;
		byte[] array;
		if (serializedSnapshot != null)
		{
			array = serializedSnapshot;
		}
		else
		{
			using MemoryStream memoryStream = new MemoryStream();
			if (!PdfiumSave.SaveTo(source.DocPtr, memoryStream).ok)
			{
				throw new IOException("无法建立页面排序快照。");
			}
			array = memoryStream.ToArray();
			num++;
		}
		double saveBeforeMs = Lap();
		if (!pdfPageMovePlan.HasChanges)
		{
			return new PdfPageReorderResult((byte[])array.Clone(), pdfPageMovePlan);
		}
		PdfPageInheritance.PreparedSnapshot preparedSnapshot = PdfPageInheritance.Prepare(array, source.PageCount);
		double prepareMs = Lap();
		string text = Path.Combine(Path.GetTempPath(), "lypdf-page-order-" + Guid.NewGuid().ToString("N") + ".pdf");
		try
		{
			double nativeMoveMs;
			byte[] array2;
			double saveAfterMs;
			using (PdfDocument pdfDocument = new PdfDocument(preparedSnapshot.Pdf, source.FilePath))
			{
				pdfDocument.ReleasePageCache();
				if (PdfiumNative.FPDF_MovePages(pdfDocument.DocPtr, pdfPageMovePlan.SelectedPages, (uint)pdfPageMovePlan.SelectedPages.Length, pdfPageMovePlan.DestinationIndex) == 0)
				{
					throw new IOException("页面移动失败，原文档保留。");
				}
				nativeMoveMs = Lap();
				using MemoryStream memoryStream2 = new MemoryStream();
				if (!PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream2).ok)
				{
					throw new IOException("页面排序保存失败。");
				}
				array2 = memoryStream2.ToArray();
				num++;
				saveAfterMs = Lap();
			}
			int verifiedObjects = PdfPageInheritance.VerifyReordered(preparedSnapshot.Proof, array2, pdfPageMovePlan.NewOrder);
			double integrityMs = Lap();
			bool hasLabels = Enumerable.Range(0, source.PageCount).Any((int page) => !string.IsNullOrEmpty(source.GetPageLabel(page)));
			if (hasLabels)
			{
				List<PageLabelRule> rules = pdfPageMovePlan.NewOrder.Select((int old, int index) => new PageLabelRule
				{
					PageIndex = index,
					Prefix = ExpectedLabel(old)
				}).ToList();
				AtomicFile.Write(text, array2);
				if (!PdfPageLabels.WritePageLabels(text, rules, source.PageCount))
				{
					throw new IOException("页面标签排序失败。");
				}
				array2 = File.ReadAllBytes(text);
			}
			double labelsMs = Lap();
			using (PdfDocument pdfDocument2 = new PdfDocument(array2, source.FilePath))
			{
				if (pdfDocument2.PageCount != source.PageCount)
				{
					throw new IOException("页面排序结果页数不符。");
				}
				for (int num2 = 0; num2 < pdfDocument2.PageCount; num2++)
				{
					int num3 = pdfPageMovePlan.NewOrder[num2];
					(double, double) pageSize = source.GetPageSize(num3);
					(double, double) pageSize2 = pdfDocument2.GetPageSize(num2);
					if (Math.Abs(pageSize.Item1 - pageSize2.Item1) > 0.01 || Math.Abs(pageSize.Item2 - pageSize2.Item2) > 0.01 || source.GetPageRotation(num3) != pdfDocument2.GetPageRotation(num2) || ExpectedLabel(num3) != pdfDocument2.GetPageLabel(num2))
					{
						throw new IOException("页面尺寸、旋转或标签校验失败，原文档保留。");
					}
				}
			}
			double metadataMs = Lap();
			return new PdfPageReorderResult(array2, pdfPageMovePlan)
			{
				Metrics = new PdfPageReorderMetrics(clock.Elapsed.TotalMilliseconds, saveBeforeMs, prepareMs, nativeMoveMs, saveAfterMs, integrityMs, labelsMs, metadataMs, num, verifiedObjects, source.PageCount, array.Length)
			};
			string ExpectedLabel(int old)
			{
				if (!hasLabels || !string.IsNullOrEmpty(source.GetPageLabel(old)))
				{
					return source.GetPageLabel(old);
				}
				return (old + 1).ToString(CultureInfo.InvariantCulture);
			}
		}
		finally
		{
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch (IOException)
			{
			}
		}
		double Lap()
		{
			double totalMilliseconds = clock.Elapsed.TotalMilliseconds;
			double result = totalMilliseconds - previous;
			previous = totalMilliseconds;
			return result;
		}
	}
}
