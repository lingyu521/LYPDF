using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public sealed class PdfPageMoveSelection
{
	private readonly int[] _pages;

	private readonly int _pageCount;

	private readonly bool _contiguous;

	public PdfPageMoveSelection(int pageCount, IEnumerable<int> pages)
	{
		ArgumentNullException.ThrowIfNull(pages, "pages");
		if (pageCount < 1)
		{
			throw new ArgumentOutOfRangeException("pageCount");
		}
		_pages = pages.Distinct().Order().ToArray();
		_pageCount = pageCount;
		if (_pages.Length == 0 || _pages.Any((int p) => p < 0 || p >= pageCount))
		{
			throw new ArgumentException("请选择有效页面。", "pages");
		}
		_contiguous = _pages[^1] - _pages[0] + 1 == _pages.Length;
	}

	public PdfPageMovePreview Preview(int boundary)
	{
		if (boundary < 0 || boundary > _pageCount)
		{
			throw new ArgumentOutOfRangeException("boundary");
		}
		int num = 0;
		int num2 = _pages.Length;
		while (num < num2)
		{
			int num3 = num + (num2 - num) / 2;
			if (_pages[num3] < boundary)
			{
				num = num3 + 1;
			}
			else
			{
				num2 = num3;
			}
		}
		int num4 = boundary - num;
		return new PdfPageMovePreview(num4, !_contiguous || num4 != _pages[0]);
	}
}
