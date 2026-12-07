using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PdfViewer.Cad;

namespace PdfViewer;

public static class PdfAssemblyRaster
{
	private sealed class OutputBuffer(long limit) : MemoryStream
	{
		public override long Position
		{
			get
			{
				return base.Position;
			}
			set
			{
				Check(value);
				base.Position = value;
			}
		}

		private void Check(long end)
		{
			if (end < 0 || end > limit)
			{
				throw new IOException("纯图合并输出超过 512 MiB，请减少页数或降低 DPI。");
			}
		}

		private void EnsureBoundedCapacity(long end)
		{
			Check(end);
			checked
			{
				if (end > Capacity)
				{
					Capacity = (int)Math.Min(limit, Math.Max(end, Math.Max(256L, unchecked((long)Capacity) * 2L)));
				}
			}
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			EnsureBoundedCapacity(Position + count);
			base.Write(buffer, offset, count);
		}

		public override void Write(ReadOnlySpan<byte> buffer)
		{
			EnsureBoundedCapacity(Position + buffer.Length);
			base.Write(buffer);
		}

		public override void WriteByte(byte value)
		{
			EnsureBoundedCapacity(Position + 1);
			base.WriteByte(value);
		}

		public override void SetLength(long value)
		{
			EnsureBoundedCapacity(value);
			base.SetLength(value);
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			Check(checked(origin switch
			{
				SeekOrigin.Current => Position, 
				SeekOrigin.Begin => 0L, 
				_ => Length, 
			} + offset));
			return base.Seek(offset, origin);
		}
	}

	public const int DefaultDpi = 300;

	public const int MinimumDpi = 72;

	public const int MaximumDpi = 1200;

	public const int MaximumOutputBytes = 536870912;

	private const string OutputLimitMessage = "纯图合并输出超过 512 MiB，请减少页数或降低 DPI。";

	public static RasterPagePlan Plan(int page, double widthPt, double heightPt, int dpi = 300)
	{
		if (dpi < 72 || dpi > 1200 || !double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0.0 || heightPt <= 0.0)
		{
			throw new ArgumentException("页面尺寸、DPI 或倍数无效。");
		}
		RasterPagePlan rasterPagePlan = checked(new RasterPagePlan(page, (int)Math.Ceiling(widthPt * (double)dpi / 72.0), (int)Math.Ceiling(heightPt * (double)dpi / 72.0), widthPt, heightPt));
		RasterExport.ImageSize([rasterPagePlan], joined: false, RasterFormat.Png);
		return rasterPagePlan;
	}

	public static byte[] Combine(IReadOnlyList<PdfAssemblyInput> inputs, int dpi = 300, bool keepLabels = true, bool keepBookmarks = true, bool sourceBookmarks = true, bool separators = false, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null, Action<int, int>? blockProgress = null)
	{
		ArgumentNullException.ThrowIfNull(inputs, "inputs");
		if (dpi < 72 || dpi > 1200)
		{
			throw new ArgumentOutOfRangeException("dpi");
		}
		cancellation.ThrowIfCancellationRequested();
		PdfAssemblyInput[] array = inputs.Where((PdfAssemblyInput pdfAssemblyInput3) => pdfAssemblyInput3.Pages.Length != 0).ToArray();
		if (array.Length == 0)
		{
			throw new IOException("没有可导出的页面。");
		}
		PdfAssemblyInput[] array2 = array;
		foreach (PdfAssemblyInput input in array2)
		{
			ObjectDisposedException.ThrowIf(input.Document.IsDisposed, input.Document);
			if (input.Document.HasSignatures)
			{
				throw new SignedDocumentProtectedException();
			}
			if (input.Pages.Any((int page) => page < 0 || page >= input.Document.PageCount))
			{
				throw new ArgumentOutOfRangeException("inputs");
			}
		}
		int arg = checked(array.Sum((PdfAssemblyInput pdfAssemblyInput3) => pdfAssemblyInput3.Pages.Length) + (separators ? (array.Length - 1) : 0));
		progress?.Invoke(0, arg);
		cancellation.ThrowIfCancellationRequested();
		Dictionary<PdfDocument, RasterRenderSource> dictionary = new Dictionary<PdfDocument, RasterRenderSource>(ReferenceEqualityComparer.Instance);
		Dictionary<PdfDocument, byte[]> dictionary2 = new Dictionary<PdfDocument, byte[]>(ReferenceEqualityComparer.Instance);
		Dictionary<PdfDocument, double[]> dictionary3 = new Dictionary<PdfDocument, double[]>(ReferenceEqualityComparer.Instance);
		List<RasterPdfSourcePage> list = new List<RasterPdfSourcePage>();
		List<PageLabelRule> list2 = new List<PageLabelRule>();
		List<OutlineItem> list3 = new List<OutlineItem>();
		string text = Path.Combine(Path.GetTempPath(), "lypdf-raster-assembly-" + Guid.NewGuid().ToString("N") + ".pdf");
		try
		{
			array2 = array;
			foreach (PdfAssemblyInput pdfAssemblyInput in array2)
			{
				cancellation.ThrowIfCancellationRequested();
				if (dictionary.ContainsKey(pdfAssemblyInput.Document))
				{
					continue;
				}
				if (keepBookmarks && PdfiumNative.FPDFBookmark_CanMapPageOnlyTree(pdfAssemblyInput.Document.DocPtr) == 0)
				{
					throw new IOException("源文件含复杂书签，合并/拆分暂不能安全映射其跨文档目标。请关闭保留书签后导出；源文档的书签编辑和保存不受影响。");
				}
				using MemoryStream memoryStream = new MemoryStream();
				if (!PdfiumSave.SaveTo(pdfAssemblyInput.Document.DocPtr, memoryStream).ok)
				{
					throw new IOException("无法读取源文档。");
				}
				byte[] array3 = memoryStream.ToArray();
				dictionary2.Add(pdfAssemblyInput.Document, array3);
				dictionary3.Add(pdfAssemblyInput.Document, CadPdfPageUnits.Parse(array3, pdfAssemblyInput.Document.PageCount));
				dictionary.Add(pdfAssemblyInput.Document, new RasterRenderSource(pdfAssemblyInput.Document));
			}
			for (int num2 = 0; num2 < array.Length; num2++)
			{
				PdfAssemblyInput pdfAssemblyInput2 = array[num2];
				Dictionary<int, int> dictionary4 = new Dictionary<int, int>();
				int count = list.Count;
				int[] pages = pdfAssemblyInput2.Pages;
				foreach (int num4 in pages)
				{
					cancellation.ThrowIfCancellationRequested();
					int rotation = pdfAssemblyInput2.RotationForPage(num4);
					dictionary4.TryAdd(num4, list.Count);
					(double Width, double Height) pageSize = pdfAssemblyInput2.Document.GetPageSize(num4);
					double item = pageSize.Width;
					double item2 = pageSize.Height;
					double num5 = dictionary3[pdfAssemblyInput2.Document][num4];
					item *= num5;
					item2 *= num5;
					if (rotation % 2 != 0)
					{
						double num6 = item2;
						item2 = item;
						item = num6;
					}
					RasterPagePlan plan = Plan(num4, item, item2, dpi);
					list.Add(new RasterPdfSourcePage(dictionary[pdfAssemblyInput2.Document], plan, rotation * 90));
					string pageLabel = pdfAssemblyInput2.Document.GetPageLabel(num4);
					list2.Add(new PageLabelRule
					{
						PageIndex = list.Count - 1,
						Prefix = (string.IsNullOrEmpty(pageLabel) ? (num4 + 1).ToString() : pageLabel)
					});
				}
				List<OutlineItem> list4 = (keepBookmarks ? PdfAssembly.RemapBookmarks(PdfOutlineWriter.ReadPageOutlines(dictionary2[pdfAssemblyInput2.Document]), dictionary4) : new List<OutlineItem>());
				if (sourceBookmarks)
				{
					list3.Add(new OutlineItem
					{
						Title = pdfAssemblyInput2.Name,
						Page = count,
						Children = list4
					});
				}
				else
				{
					list3.AddRange(list4);
				}
				if (separators && num2 < array.Length - 1)
				{
					RasterPagePlan plan2 = list[list.Count - 1].Plan;
					list.Add(new RasterPdfSourcePage(null, Plan(-1, plan2.WidthPt, plan2.HeightPt, dpi)));
					list2.Add(new PageLabelRule
					{
						PageIndex = list.Count - 1,
						Prefix = "分隔页"
					});
				}
			}
			using (OutputBuffer outputBuffer = new OutputBuffer(536870912L))
			{
				RasterExport.WritePdfPages(outputBuffer, list, RasterColor.Color, cancellation, progress, blockProgress);
				cancellation.ThrowIfCancellationRequested();
				using FileStream fileStream = File.Create(text);
				outputBuffer.Position = 0L;
				byte[] array4 = new byte[65536];
				int count2;
				while ((count2 = outputBuffer.Read(array4, 0, array4.Length)) > 0)
				{
					cancellation.ThrowIfCancellationRequested();
					fileStream.Write(array4, 0, count2);
				}
			}
			if (keepLabels && !PdfPageLabels.WritePageLabels(text, list2, list.Count))
			{
				throw new IOException("输出页标签失败。");
			}
			cancellation.ThrowIfCancellationRequested();
			if (list3.Count > 0 && !PdfOutlineWriter.WriteOutlines(text, list3, list.Count))
			{
				throw new IOException("输出书签失败。");
			}
			cancellation.ThrowIfCancellationRequested();
			if (new FileInfo(text).Length > 536870912)
			{
				throw new IOException("纯图合并输出超过 512 MiB，请减少页数或降低 DPI。");
			}
			byte[] array5 = File.ReadAllBytes(text);
			using PdfDocument pdfDocument = new PdfDocument(array5);
			if (pdfDocument.PageCount != list.Count)
			{
				throw new IOException("输出页数验证失败。");
			}
			cancellation.ThrowIfCancellationRequested();
			return array5;
		}
		finally
		{
			foreach (RasterRenderSource value in dictionary.Values)
			{
				value.Dispose();
			}
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}
}
