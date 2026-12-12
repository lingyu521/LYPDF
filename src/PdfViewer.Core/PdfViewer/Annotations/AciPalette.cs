using System.Collections.Generic;

namespace PdfViewer.Annotations;

public static class AciPalette
{
	private static readonly int[] Levels = new int[5] { 255, 204, 153, 127, 76 };

	private static readonly uint[] Basics = new uint[10] { 0u, 16711680u, 16776960u, 65280u, 65535u, 255u, 16711935u, 0u, 8421504u, 12632256u };

	private static readonly uint[] Grays = new uint[6] { 3355443u, 5987163u, 8684676u, 11382189u, 14079702u, 16777215u };

	public static int MaxIndex => 255;

	public static uint GetRgb(int index)
	{
		if (index < 1 || index > 255)
		{
			return 0u;
		}
		if (index < 10)
		{
			return Basics[index];
		}
		if (index >= 250)
		{
			return Grays[index - 250];
		}
		int num = (index - 10) / 10;
		int num2 = (index - 10) % 10;
		int num3 = Levels[num2 / 2];
		double num4 = ((num2 % 2 == 0) ? 1.0 : 0.5);
		double num5 = (double)(num % 4) / 4.0;
		int num6 = (int)((double)num3 * (1.0 - num4));
		int num7 = (int)((double)num3 * (1.0 - num4 * num5));
		int num8 = (int)((double)num3 * (1.0 - num4 * (1.0 - num5)));
		var (num9, num10, num11) = (num / 4) switch
		{
			0 => (num3, num8, num6), 
			1 => (num7, num3, num6), 
			2 => (num6, num3, num8), 
			3 => (num6, num7, num3), 
			4 => (num8, num6, num3), 
			_ => (num3, num6, num7), 
		};
		return (uint)((num9 << 16) | (num10 << 8) | num11);
	}

	public static bool TryGetRgb(int index, out uint rgb)
	{
		rgb = GetRgb(index);
		if (index >= 1)
		{
			return index <= 255;
		}
		return false;
	}

	public static int? FindIndex(uint color)
	{
		uint num = color & 0xFFFFFF;
		foreach (var item in All())
		{
			if (item.Rgb == num)
			{
				return item.Index;
			}
		}
		return null;
	}

	public static IEnumerable<(int Index, uint Rgb)> All()
	{
		for (int i = 1; i <= 255; i++)
		{
			yield return (Index: i, Rgb: GetRgb(i));
		}
	}

	public static IEnumerable<(int Index, int Row, int Column)> Cells()
	{
		int[] solid = new int[5] { 8, 6, 4, 2, 0 };
		int[] tint = new int[5] { 1, 3, 5, 7, 9 };
		for (int col = 0; col < 24; col++)
		{
			for (int row = 0; row < 5; row++)
			{
				yield return (Index: 10 + col * 10 + solid[row], Row: row, Column: col);
				yield return (Index: 10 + col * 10 + tint[row], Row: row + 6, Column: col);
			}
		}
		for (int col = 1; col <= 9; col++)
		{
			yield return (Index: col, Row: 12, Column: col - 1);
		}
		for (int col = 250; col <= 255; col++)
		{
			yield return (Index: col, Row: 13, Column: col - 250);
		}
	}
}
