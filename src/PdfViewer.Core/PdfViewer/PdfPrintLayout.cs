using System;
using System.Linq;

namespace PdfViewer;

public static class PdfPrintLayout
{
	public static int[] Pages(string range, int count, int parity = 0, bool reverse = false)
	{
		int[] array = (from p in PdfAssembly.ParsePages(range, count)
			where parity == 0 || (p + 1) % 2 == ((parity == 1) ? 1 : 0)
			select p).ToArray();
		if (array.Length == 0)
		{
			throw new FormatException("所选范围内没有要打印的页面。");
		}
		if (reverse)
		{
			Array.Reverse(array);
		}
		return array;
	}

	public static PrintPlacement Place(double pageW, double pageH, PrintPaper paper, bool fit, double percent = 100.0, bool rotate = true, bool center = true)
	{
		if (!(pageW > 0.0) || !(pageH > 0.0) || !(paper.Width > 0.0) || !(paper.Height > 0.0) || !(paper.PrintableWidth > 0.0) || !(paper.PrintableHeight > 0.0) || !(percent > 0.0) || !(percent <= 1000.0) || !double.IsFinite(pageW + pageH + percent))
		{
			throw new ArgumentException("页面、纸张或缩放尺寸无效。");
		}
		double num = Math.Min(paper.PrintableWidth / pageW, paper.PrintableHeight / pageH);
		double num2 = Math.Min(paper.PrintableWidth / pageH, paper.PrintableHeight / pageW);
		int num3 = ((rotate && num2 > num + 1E-08) ? 1 : 0);
		if (num3 == 1)
		{
			double num4 = pageH;
			pageH = pageW;
			pageW = num4;
		}
		double num5 = (fit ? Math.Min(paper.PrintableWidth / pageW, paper.PrintableHeight / pageH) : (percent / 100.0));
		double num6 = pageW * num5;
		double num7 = pageH * num5;
		return new PrintPlacement(paper.Left + (center ? ((paper.PrintableWidth - num6) / 2.0) : 0.0), paper.Top + (center ? ((paper.PrintableHeight - num7) / 2.0) : 0.0), num6, num7, num3, num5, num6 > paper.PrintableWidth + 0.01 || num7 > paper.PrintableHeight + 0.01);
	}
}
