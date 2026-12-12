using System;
using System.Globalization;

namespace PdfViewer;

public static class PdfTextSelectionMap
{
	public static int SnapIndex(string text, int index, bool trailingBias = false)
	{
		ArgumentNullException.ThrowIfNull(text, "text");
		return Snap(Boundaries(text), Math.Clamp(index, 0, text.Length), trailingBias);
	}

	public static int MapIndex(string from, string to, int index, bool trailingBias = false)
	{
		ArgumentNullException.ThrowIfNull(from, "from");
		ArgumentNullException.ThrowIfNull(to, "to");
		int[] array = Boundaries(from);
		int[] array2 = Boundaries(to);
		index = Snap(array, Math.Clamp(index, 0, from.Length), trailingBias);
		int i;
		for (i = 0; i < array.Length - 1 && i < array2.Length - 1 && ElementEquals(from, array, i, to, array2, i); i++)
		{
		}
		int num = array.Length - 1;
		int num2 = array2.Length - 1;
		while (num > i && num2 > i && ElementEquals(from, array, num - 1, to, array2, num2 - 1))
		{
			num--;
			num2--;
		}
		int num3 = array[i];
		int num4 = array[num];
		int num5 = array2[num2];
		int index2;
		if (index < num3)
		{
			index2 = index;
		}
		else if (index > num4)
		{
			index2 = index + num5 - num4;
		}
		else if (num4 == num3)
		{
			index2 = (trailingBias ? num5 : num3);
		}
		else if (index == num3)
		{
			index2 = num3;
		}
		else if (index != num4)
		{
			index2 = (trailingBias ? num5 : num3);
		}
		else
		{
			index2 = num5;
		}
		return Snap(array2, index2, trailingBias);
	}

	public static (int Start, int Length) MapRange(string from, string to, int start, int length)
	{
		ArgumentNullException.ThrowIfNull(from, "from");
		ArgumentNullException.ThrowIfNull(to, "to");
		start = Math.Clamp(start, 0, from.Length);
		length = Math.Clamp(length, 0, from.Length - start);
		int num = MapIndex(from, to, start);
		if (length == 0)
		{
			return (Start: num, Length: 0);
		}
		int num2 = MapIndex(from, to, start + length, trailingBias: true);
		return (Start: num, Length: Math.Max(0, num2 - num));
	}

	private static int[] Boundaries(string text)
	{
		int[] array = StringInfo.ParseCombiningCharacters(text);
		int[] array2 = new int[array.Length + 1];
		array.CopyTo(array2, 0);
		array2[^1] = text.Length;
		return array2;
	}

	private static int Snap(int[] boundaries, int index, bool trailingBias)
	{
		int num = Array.BinarySearch(boundaries, index);
		if (num >= 0)
		{
			return boundaries[num];
		}
		int num2 = ~num;
		return boundaries[trailingBias ? num2 : (num2 - 1)];
	}

	private static bool ElementEquals(string from, int[] source, int sourceIndex, string to, int[] destination, int destinationIndex)
	{
		return from.AsSpan(source[sourceIndex], source[sourceIndex + 1] - source[sourceIndex]).SequenceEqual(to.AsSpan(destination[destinationIndex], destination[destinationIndex + 1] - destination[destinationIndex]));
	}
}
