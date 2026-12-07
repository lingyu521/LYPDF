using System;

namespace PdfViewer;

public static class FacingPages
{
	public static (int Left, int? Right) Pair(int current, int count)
	{
		if (count <= 0 || current < 0 || current >= count)
		{
			throw new ArgumentOutOfRangeException("current");
		}
		int num = current / 2 * 2;
		return (Left: num, Right: (num + 1 < count) ? new int?(num + 1) : ((int?)null));
	}

	public static int Next(int current, int count, int direction)
	{
		int num = Pair(current, count).Left + ((direction < 0) ? (-2) : 2);
		if (num >= 0 && num < count)
		{
			return num;
		}
		return current;
	}
}
