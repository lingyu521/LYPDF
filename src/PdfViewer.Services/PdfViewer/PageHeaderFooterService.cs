using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PdfViewer.Services.Annotations;

namespace PdfViewer;

public static class PageHeaderFooterService
{
	public static int Apply(PdfDocument document, IReadOnlyList<int> pages, HeaderFooterOptions options, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		options.Validate(document.PageCount);
		int[] array = options.FilterPages(pages, document.PageCount);
		if (array.Length == 0)
		{
			throw new ArgumentException("当前范围没有符合起始页和奇偶条件的页面。");
		}
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(options.SourceFileName ?? document.FilePath);
		DateTime today = DateTime.Today;
		Dictionary<string, (IReadOnlyList<IReadOnlyList<PdfPoint>>, double, double)> dictionary = new Dictionary<string, (IReadOnlyList<IReadOnlyList<PdfPoint>>, double, double)>(StringComparer.Ordinal);
		int[] array2;
		if (options.ReplaceExisting)
		{
			array2 = array;
			foreach (int pageIndex in array2)
			{
				cancellation.ThrowIfCancellationRequested();
				PageDecorationTags.ValidateRemoval(document, pageIndex, "LYPDF_HeaderFooter");
			}
		}
		int num = 0;
		int num2 = 0;
		progress?.Invoke(0, array.Length);
		array2 = array;
		foreach (int num3 in array2)
		{
			cancellation.ThrowIfCancellationRequested();
			if (options.ReplaceExisting)
			{
				PageDecorationTags.Remove(document, num3, "LYPDF_HeaderFooter");
			}
			(double, double) pageSize = document.GetPageSize(num3);
			for (int j = 0; j < 6; j++)
			{
				string text = options.Expand(options.Templates[j], num3, document.PageCount, fileNameWithoutExtension, today);
				if (string.IsNullOrWhiteSpace(text))
				{
					continue;
				}
				if (!dictionary.TryGetValue(text, out var value))
				{
					TextOutline shape = TextOutlineProvider.Get(text, options.FontFamily, (float)options.FontSize);
					if (shape == null || shape.Polys.Count == 0 || shape.Width <= 0.0 || shape.Height <= 0.0)
					{
						throw new ArgumentException("页眉页脚字体无法生成文字轮廓，请更换字体。");
					}
					value = (dictionary[text] = (((IEnumerable<List<PdfPoint>>)shape.Polys).Select((Func<List<PdfPoint>, IReadOnlyList<PdfPoint>>)((List<PdfPoint> poly) => poly.Select((PdfPoint p) => new PdfPoint(p.X - shape.MinX, p.Y - shape.MinY)).ToArray())).ToArray(), shape.Width, shape.Height));
				}
				if (value.Item2 + 2.0 * options.HorizontalMargin > pageSize.Item1 || value.Item3 + 2.0 * options.VerticalMargin > pageSize.Item2)
				{
					throw new ArgumentException("页眉页脚文字超出页面，请缩短文字、减小字号或减小边距。");
				}
				PageWatermark.Apply(document, num3, options.Placement(j), value.Item1, value.Item2, value.Item3, null, 0, 0, null, "LYPDF_HeaderFooter");
				num2++;
			}
			progress?.Invoke(++num, array.Length);
		}
		return num2;
	}

	public static int Remove(PdfDocument document, IReadOnlyList<int> pages, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		int num = 0;
		int num2 = 0;
		foreach (int item in pages.Distinct())
		{
			cancellation.ThrowIfCancellationRequested();
			PageDecorationTags.ValidateRemoval(document, item, "LYPDF_HeaderFooter");
		}
		foreach (int item2 in pages.Distinct())
		{
			cancellation.ThrowIfCancellationRequested();
			num2 += PageDecorationTags.Remove(document, item2, "LYPDF_HeaderFooter");
			progress?.Invoke(++num, pages.Count);
		}
		return num2;
	}
}
