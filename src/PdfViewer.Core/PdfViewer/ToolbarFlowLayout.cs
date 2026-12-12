using System;
using System.Collections.Generic;

namespace PdfViewer;

public static class ToolbarFlowLayout
{
	public sealed record Result(IReadOnlyList<PdfRect> Slots, double Width, double Height);

	public static Result Pack(IReadOnlyList<(double Width, double Height)> sizes, double extent, double spacing, bool vertical)
	{
		extent = (double.IsFinite(extent) ? Math.Max(1.0, extent) : double.PositiveInfinity);
		spacing = (double.IsFinite(spacing) ? Math.Max(0.0, spacing) : 0.0);
		List<PdfRect> list = new List<PdfRect>(sizes.Count);
		double num = 0.0;
		double num2 = 0.0;
		double num3 = 0.0;
		double num4 = 0.0;
		foreach (var size in sizes)
		{
			double num5 = (double.IsFinite(size.Width) ? Math.Max(0.0, size.Width) : 0.0);
			double num6 = (double.IsFinite(size.Height) ? Math.Max(0.0, size.Height) : 0.0);
			double num7 = (vertical ? num6 : num5);
			double val = (vertical ? num5 : num6);
			if (num > 0.0 && num + spacing + num7 > extent + 0.01)
			{
				num2 += num3 + spacing;
				num = 0.0;
				num3 = 0.0;
			}
			if (num > 0.0)
			{
				num += spacing;
			}
			list.Add(vertical ? new PdfRect(num2, num, num5, num6) : new PdfRect(num, num2, num5, num6));
			num += num7;
			num4 = Math.Max(num4, num);
			num3 = Math.Max(num3, val);
		}
		return new Result(list, vertical ? (num2 + num3) : num4, vertical ? num4 : (num2 + num3));
	}
}
