using System;
using System.Collections.Generic;

namespace PdfViewer.Annotations;

public static class SquigglyMarkupGeometry
{
	public static double Amplitude(double thickness)
	{
		return Math.Max(1.2, Math.Max(0.6, thickness) * 1.6);
	}

	public static double Padding(double thickness)
	{
		return Amplitude(thickness) + Math.Max(0.6, thickness) / 2.0 + 0.5;
	}

	public static List<WaveBezier> Create(double left, double right, double baseline, double thickness)
	{
		List<WaveBezier> list = new List<WaveBezier>();
		double num = right - left;
		if (num <= 0.0)
		{
			return list;
		}
		double num2 = Amplitude(thickness);
		int num3 = Math.Clamp(2 * (int)Math.Max(1.0, Math.Round(num / Math.Max(6.0, num2 * 4.8))), 2, 16000);
		double num4 = num / (double)num3;
		for (int i = 0; i < num3; i++)
		{
			double num5 = left + (double)i * num4;
			double num6 = (double)((i % 2 == 0) ? 1 : (-1)) * num2 * 4.0 / 3.0;
			list.Add(new WaveBezier(new PdfPoint(num5, baseline), new PdfPoint(num5 + num4 / 3.0, baseline + num6), new PdfPoint(num5 + 2.0 * num4 / 3.0, baseline + num6), new PdfPoint(left + (double)(i + 1) * num4, baseline)));
		}
		return list;
	}
}
