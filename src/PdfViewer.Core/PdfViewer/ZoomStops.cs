using System;

namespace PdfViewer;

public static class ZoomStops
{
	public static readonly double[] Table = new double[32]
	{
		0.05, 0.1, 0.15, 0.2, 0.25, 0.33, 0.5, 0.6, 0.75, 1.0,
		1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 3.5, 4.0, 4.5, 5.0,
		6.0, 7.0, 8.0, 10.0, 12.5, 15.0, 20.0, 25.0, 30.0, 40.0,
		50.0, 64.0
	};

	public static double Next(double current, int dir)
	{
		if (dir > 0)
		{
			double[] table = Table;
			foreach (double num in table)
			{
				if (num > current + 1E-09)
				{
					return RenderMath.ClampZoom(num);
				}
			}
			return RenderMath.ClampZoom(Table[^1]);
		}
		for (int num2 = Table.Length - 1; num2 >= 0; num2--)
		{
			if (Table[num2] < current - 1E-09)
			{
				return RenderMath.ClampZoom(Table[num2]);
			}
		}
		return RenderMath.ClampZoom(Table[0]);
	}

	public static double Nearest(double raw)
	{
		double z = Table[0];
		double num = double.MaxValue;
		double[] table = Table;
		foreach (double num2 in table)
		{
			double num3 = Math.Abs(num2 - raw);
			if (num3 < num)
			{
				num = num3;
				z = num2;
			}
		}
		return RenderMath.ClampZoom(z);
	}
}
