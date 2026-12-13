using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace PdfViewer;

public static class PdfAssembly
{
	/// <summary>Imports pages and their layer configuration into a working copy.</summary>
	public static void ImportPages(PdfDocument destination, PdfAssemblyInput source, int position)
	{
		destination.ReleasePageCache();
		PdfAssemblyLayers.Import(destination.DocPtr, source, position, mergeSameNames: false);
	}

	public static int[] ParsePages(string value, int count)
	{
		bool flag = string.IsNullOrWhiteSpace(value);
		string text;
		if (!flag)
		{
			text = value.Trim();
			bool flag2 = ((text == "全部" || text == "all"));
			flag = flag2;
		}
		if (flag)
		{
			return Enumerable.Range(0, count).ToArray();
		}
		text = value.Trim();
		if ((text == "奇数" || text == "odd"))
		{
			return (from i in Enumerable.Range(0, count)
				where i % 2 == 0
				select i).ToArray();
		}
		text = value.Trim();
		if ((text == "偶数" || text == "even"))
		{
			return (from i in Enumerable.Range(0, count)
				where i % 2 == 1
				select i).ToArray();
		}
		List<int> list = new List<int>();
		string[] array = value.Replace('，', ',').Split(',');
		foreach (string text2 in array)
		{
			string[] array2 = text2.Trim().Split('-');
			if (array2.Length > 2 || !int.TryParse(array2[0], out var result) || result < 1 || result > count)
			{
				throw new FormatException("页范围无效：" + text2);
			}
			int result2 = result;
			if (array2.Length == 2 && (!int.TryParse(array2[1], out result2) || result2 < 1 || result2 > count))
			{
				throw new FormatException("页范围无效：" + text2);
			}
			int num2 = result;
			while (true)
			{
				list.Add(num2 - 1);
				if (list.Count > 100000)
				{
					throw new FormatException("选择页面过多。");
				}
				if (num2 == result2)
				{
					break;
				}
				num2 += ((result <= result2) ? 1 : (-1));
			}
		}
		if (list.Count == 0)
		{
			throw new FormatException("没有选择页面。");
		}
		return list.ToArray();
	}

	public static List<PdfSplitPart> ByRanges(int[] pages, int pageCount, string ranges)
	{
		var included = pages.ToHashSet();
		return ranges.Replace('；', ';').Split(';')
			.Select((range, index) => new PdfSplitPart((index + 1).ToString(),
				ParsePages(range, pageCount).Where(included.Contains).ToArray()))
			.Where(part => part.Pages.Length != 0).ToList();
	}

	public static List<PdfSplitPart> ByCount(int[] pages, int size)
	{
		if (size < 1)
		{
			throw new ArgumentOutOfRangeException("size");
		}
		return pages.Chunk(size).Select((int[] part, int i) => new PdfSplitPart((i + 1).ToString(), part)).ToList();
	}

	public static List<PdfSplitPart> ByLabels(int[] pages, IReadOnlyList<string> labels, bool groupIdentical)
	{
		if (groupIdentical)
		{
			return (from p in pages
				group p by labels[p] into g
				select new PdfSplitPart(string.IsNullOrWhiteSpace(g.Key) ? "未命名" : g.Key, g.ToArray())).ToList();
		}
		return pages.Select((int p) => new PdfSplitPart(string.IsNullOrWhiteSpace(labels[p]) ? (p + 1).ToString() : labels[p], new int[1] { p })).ToList();
	}

	public static List<PdfSplitPart> ByBookmarks(int[] pages, List<OutlineItem> tree, int level)
	{
		if (level < 1)
		{
			throw new FormatException("书签层级必须大于零。");
		}
		OutlineItem[] selected = (from b in At(tree, level)
			where b.Page >= 0
			orderby b.Page
			group b by b.Page into g
			select g.First()).ToArray();
		if (selected.Length == 0)
		{
			throw new InvalidOperationException("指定层级没有指向页面的书签。");
		}
		// Bucket 0 precedes the first bookmark. Walk pages in selection order so
		// reversed ranges and duplicates survive within each bookmark interval.
		var starts = Array.ConvertAll(selected, item => item.Page);
		var buckets = new List<int>?[starts.Length + 1];
		foreach (int page in pages)
		{
			int position = Array.BinarySearch(starts, page);
			int bucket = position >= 0 ? position + 1 : ~position;
			(buckets[bucket] ??= new List<int>()).Add(page);
		}
		var parts = new List<PdfSplitPart>();
		for (int i = 0; i < buckets.Length; i++)
		{
			if (buckets[i] is { } bucket)
				parts.Add(new PdfSplitPart(i == 0 ? "书签前页面" : selected[i - 1].Title, bucket.ToArray()));
		}
		return parts;

		static IEnumerable<OutlineItem> At(IEnumerable<OutlineItem> nodes, int depth)
		{
			if (depth > 1)
			{
				return nodes.SelectMany((OutlineItem n) => At(n.Children, depth - 1));
			}
			return nodes;
		}
	}

	public static string SafeFileName(string name)
	{
		name = Regex.Replace(name, "[<>:\"/\\\\|?*\\x00-\\x1f]", "_").Trim(new char[2] { ' ', '.' });
		if (name.Length == 0)
		{
			name = "未命名";
		}
		if (Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\\.|$)", RegexOptions.IgnoreCase))
		{
			name = "_" + name;
		}
		if (name.Length <= 100)
		{
			return name;
		}
		int end = char.IsHighSurrogate(name[99]) ? 99 : 100;
		return name[..end].TrimEnd(' ', '.');
	}

	public static List<OutlineItem> RemapBookmarks(IEnumerable<OutlineItem> tree, Dictionary<int, int> pages)
	{
		List<OutlineItem> list = new List<OutlineItem>();
		foreach (OutlineItem item in tree)
		{
			List<OutlineItem> list2 = RemapBookmarks(item.Children, pages);
			bool flag = pages.TryGetValue(item.Page, out var value);
			if (flag || list2.Count > 0)
			{
				list.Add(new OutlineItem
				{
					Title = item.Title,
					Page = (flag ? value : (-1)),
					Children = list2
				});
			}
		}
		return list;
	}

	public static byte[] Combine(IReadOnlyList<PdfAssemblyInput> inputs, bool keepLabels = true, bool keepBookmarks = true, bool sourceBookmarks = true, bool separators = false, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		bool mergeSameNames = Enumerable.Count(inputs, (PdfAssemblyInput pdfAssemblyInput) => pdfAssemblyInput.Pages.Length != 0) > 1;
		int arg = inputs.Sum((PdfAssemblyInput pdfAssemblyInput) => pdfAssemblyInput.Pages.Length) + (separators ? Math.Max(0, Enumerable.Count(inputs, (PdfAssemblyInput pdfAssemblyInput) => pdfAssemblyInput.Pages.Length != 0) - 1) : 0);
		progress?.Invoke(0, arg);
		if (inputs.Any((PdfAssemblyInput pdfAssemblyInput) => pdfAssemblyInput.Document.HasSignatures))
		{
			throw new SignedDocumentProtectedException();
		}
		nint num = PdfiumNative.FPDF_CreateNewDocument();
		if (num == IntPtr.Zero)
		{
			throw new IOException("创建合并文档失败。");
		}
		List<PageLabelRule> list = new List<PageLabelRule>();
		List<OutlineItem> list2 = new List<OutlineItem>();
		int num2 = 0;
		bool ownsTemporary = false;
		string text = Path.Combine(Path.GetTempPath(), "lypdf-assembly-" + Guid.NewGuid().ToString("N") + ".pdf");
		try
		{
			foreach (PdfAssemblyInput input in inputs)
			{
				cancellation.ThrowIfCancellationRequested();
				if (input.Pages.Length == 0)
				{
					continue;
				}
				if (input.Pages.Any((int p) => p < 0 || p >= input.Document.PageCount))
				{
					throw new ArgumentOutOfRangeException("pages");
				}
				foreach (int item in input.Pages.Distinct())
				{
					nint page = input.Document.OpenPage(item);
					try
					{
						for (int num3 = 0; num3 < PdfiumNative.FPDFPage_GetAnnotCount(page); num3++)
						{
							nint annot = PdfiumNative.FPDFPage_GetAnnot(page, num3);
							try
							{
								if (PdfiumNative.FPDFAnnot_GetSubtype(annot) == 20)
								{
									throw new IOException("源文件含交互表单或签名域，请先使用静态 PDF 副本。");
								}
							}
							finally
							{
								PdfiumNative.FPDFPage_CloseAnnot(annot);
							}
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
				}
				using MemoryStream memoryStream = new MemoryStream();
				if (!PdfiumSave.SaveTo(input.Document.DocPtr, memoryStream).ok)
				{
					throw new IOException("无法读取源文档。");
				}
				if (keepBookmarks && PdfiumNative.FPDFBookmark_CanMapPageOnlyTree(input.Document.DocPtr) == 0)
				{
					throw new IOException("源文件含复杂书签，合并/拆分暂不能安全映射其跨文档目标。请关闭保留书签后导出；源文档的书签编辑和保存不受影响。");
				}
				PdfAssemblyLayers.Import(num, input, num2, mergeSameNames);
				Dictionary<int, int> dictionary = new Dictionary<int, int>();
				int page2 = num2;
				int[] pages = input.Pages;
				foreach (int num5 in pages)
				{
					dictionary.TryAdd(num5, num2);
					string pageLabel = input.Document.GetPageLabel(num5);
					list.Add(new PageLabelRule
					{
						PageIndex = num2,
						Prefix = (string.IsNullOrEmpty(pageLabel) ? (num5 + 1).ToString() : pageLabel)
					});
					int rotation = input.RotationForPage(num5);
					if (rotation != 0)
					{
						nint page3 = PdfiumNative.FPDF_LoadPage(num, num2);
						try
						{
							int num6 = PdfiumNative.FPDFPage_GetRotation(page3);
							PdfiumNative.FPDFPage_SetRotation(page3, (num6 + rotation) % 4);
						}
						finally
						{
							PdfiumNative.FPDF_ClosePage(page3);
						}
					}
					num2++;
					progress?.Invoke(num2, arg);
				}
				List<OutlineItem> list3 = (keepBookmarks ? RemapBookmarks(PdfOutlineWriter.ReadPageOutlines(memoryStream.ToArray()), dictionary) : new List<OutlineItem>());
				if (sourceBookmarks)
				{
					list2.Add(new OutlineItem
					{
						Title = input.Name,
						Page = page2,
						Children = list3
					});
				}
				else
				{
					list2.AddRange(list3);
				}
				if (separators && (object)input != inputs.Last((PdfAssemblyInput entry) => entry.Pages.Length != 0))
				{
					var (width, height) = input.Document.GetMediaBox(input.Pages[^1]);
					PdfiumNative.FPDF_ClosePage(PdfiumNative.FPDFPage_New(num, num2, width, height));
					list.Add(new PageLabelRule
					{
						PageIndex = num2,
						Prefix = "分隔页"
					});
					num2++;
					progress?.Invoke(num2, arg);
				}
			}
			if (num2 == 0)
			{
				throw new IOException("没有可导出的页面。");
			}
			using MemoryStream memoryStream2 = new MemoryStream();
			if (!PdfiumSave.SaveTo(num, memoryStream2).ok)
			{
				throw new IOException("导出失败。");
			}
			using (var file = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				ownsTemporary = true;
				memoryStream2.WriteTo(file);
			}
			if (keepLabels && !PdfPageLabels.WritePageLabels(text, list, num2))
			{
				throw new IOException("输出页标签失败。");
			}
			if (list2.Count > 0 && !PdfOutlineWriter.WriteOutlines(text, list2, num2))
			{
				throw new IOException("输出书签失败。");
			}
			byte[] array = File.ReadAllBytes(text);
			using PdfDocument pdfDocument = new PdfDocument(array);
			if (pdfDocument.PageCount != num2)
			{
				throw new IOException("输出页数验证失败。");
			}
			return array;
		}
		finally
		{
			PdfiumNative.FPDF_CloseDocument(num);
			if (ownsTemporary && File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	public static List<OutlineItem> MapTree(IEnumerable<OutlineItem> nodes)
	{
		return nodes.Select((OutlineItem b) => b.Clone()).ToList();
	}
}
