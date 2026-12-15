using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Services.Annotations;

public static class EditableFontProvider
{
	public static string? Recommend(string originalFamily, string text)
	{
		string text2 = Regex.Replace(originalFamily, "^[A-Z]{6}\\+", "");
		bool flag = text.Any((char c) => c >= '⺀');
		foreach (string item in (from n in new string[2]
			{
				text2,
				text2.Replace("-", " ")
			}.Concat((!flag) ? new string[4] { "Arial", "Segoe UI", "SimSun", "Microsoft YaHei" } : new string[4] { "SimSun", "Microsoft YaHei", "SimHei", "Arial" })
			where !string.IsNullOrWhiteSpace(n)
			select n).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			try
			{
				Read(item, text);
				return item;
			}
			catch (ArgumentException)
			{
			}
			catch (InvalidOperationException)
			{
			}
			catch (IOException)
			{
			}
		}
		return null;
	}

	// Coverage is independent of font embedding permissions. Never read the font
	// file or keep an HDC alive beyond this run.
	internal static ushort[]? GlyphIndices(string family, string value)
	{
		nint dc = CreateCompatibleDC(0);
		if (dc == 0) return null;
		nint font = 0, previous = 0;
		try
		{
			font = CreateFontW(-24, 0, 0, 0, 400, 0, 0, 0, 1, 4, 0, 0, 0, family);
			if (font == 0) return null;
			previous = SelectObject(dc, font);
			if (previous == 0 || previous == -1) return null;
			var glyphs = new ushort[value.Length];
			return GetGlyphIndicesW(dc, value, value.Length, glyphs, 1) == uint.MaxValue ? null : glyphs;
		}
		finally
		{
			if (previous != 0 && previous != -1) SelectObject(dc, previous);
			if (font != 0) DeleteObject(font);
			DeleteDC(dc);
		}
	}

	public static byte[] Read(string family, string text)
	{
		text = text.Replace("\r", "").Replace("\n", "");
		if (string.IsNullOrWhiteSpace(family) || family.Length > 31)
		{
			throw new ArgumentException("Select an installed TrueType font.");
		}
		nint num = CreateCompatibleDC(IntPtr.Zero);
		nint num2 = IntPtr.Zero;
		nint num3 = IntPtr.Zero;
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to read the selected font.");
		}
		try
		{
			num2 = CreateFontW(-24, 0, 0, 0, 400, 0u, 0u, 0u, 1u, 4u, 0u, 0u, 0u, family);
			if (num2 == IntPtr.Zero)
			{
				throw new IOException("Unable to read the selected font.");
			}
			num3 = SelectObject(num, num2);
			StringBuilder stringBuilder = new StringBuilder(64);
			GetTextFaceW(num, stringBuilder.Capacity, stringBuilder);
			bool flag = string.Equals(stringBuilder.ToString(), family, StringComparison.OrdinalIgnoreCase);
			if (!flag)
			{
				try
				{
					using FontFamily fontFamily = new FontFamily(family);
					using FontFamily fontFamily2 = new FontFamily(stringBuilder.ToString());
					flag = fontFamily.GetName(1033) == fontFamily2.GetName(1033);
				}
				catch (ArgumentException)
				{
				}
			}
			if (!flag)
			{
				throw new InvalidOperationException("The selected font is unavailable; automatic substitution was refused.");
			}
			byte[] array = new byte[10];
			if (GetFontData(num, 841962319u, 0u, array, (uint)array.Length) != 10)
			{
				throw new InvalidOperationException("The font embedding permission could not be verified.");
			}
			if (((array[8] * 256 + array[9]) & 0x206) != 0)
			{
				throw new InvalidOperationException("The selected font does not permit editable outline embedding.");
			}
			ushort[] array2 = new ushort[text.Length];
			if (text.Any(char.IsSurrogate))
			{
				throw new InvalidOperationException("Supplementary-plane characters are not supported by this text editor.");
			}
			if (GetGlyphIndicesW(num, text, text.Length, array2, 1u) == uint.MaxValue || array2.Any((ushort g) => g == ushort.MaxValue))
			{
				throw new InvalidOperationException("The selected font is missing one or more characters.");
			}
			byte[] array3 = new byte[12];
			if (GetFontData(num, 0u, 0u, array3, 12u) != 12 || BinaryPrimitives.ReadUInt32BigEndian(array3) != 65536)
			{
				throw new IOException("Unable to read the selected font.");
			}
			int num4 = BinaryPrimitives.ReadUInt16BigEndian(array3.AsSpan(4));
			if ((num4 < 1 || num4 > 256))
			{
				throw new IOException("Unable to read the selected font.");
			}
			byte[] array4 = new byte[12 + num4 * 16];
			if (GetFontData(num, 0u, 0u, array4, (uint)array4.Length) != array4.Length)
			{
				throw new IOException("Unable to read the selected font.");
			}
			List<(byte[], byte[])> list = new List<(byte[], byte[])>();
			long num5 = 12L;
			for (int num6 = 0; num6 < num4; num6++)
			{
				byte[] array5 = array4.AsSpan(12 + num6 * 16, 16).Slice(0, 4).ToArray();
				if (!((ReadOnlySpan<byte>)array5.AsSpan()).SequenceEqual("DSIG"u8))
				{
					uint fontData = GetFontData(num, BinaryPrimitives.ReadUInt32LittleEndian(array5), 0u, null, 0u);
					if (fontData == uint.MaxValue || (num5 += 16 + (((long)fontData + 3L) & -4)) > 67108864)
					{
						throw new IOException("Unable to read the selected font.");
					}
					byte[] array6 = new byte[fontData];
					if (GetFontData(num, BinaryPrimitives.ReadUInt32LittleEndian(array5), 0u, array6, fontData) != fontData)
					{
						throw new IOException("Unable to read the selected font.");
					}
					if (((ReadOnlySpan<byte>)array5.AsSpan()).SequenceEqual("head"u8) && array6.Length >= 12)
					{
						array6.AsSpan(8, 4).Clear();
					}
					list.Add((array5, array6));
				}
			}
			byte[] array7 = new byte[(int)num5];
			array3.CopyTo(array7, 0);
			int count = list.Count;
			int num7 = 1;
			int num8 = 0;
			while (num7 * 2 <= count)
			{
				num7 *= 2;
				num8++;
			}
			BinaryPrimitives.WriteUInt16BigEndian(array7.AsSpan(4), (ushort)count);
			BinaryPrimitives.WriteUInt16BigEndian(array7.AsSpan(6), (ushort)(num7 * 16));
			BinaryPrimitives.WriteUInt16BigEndian(array7.AsSpan(8), (ushort)num8);
			BinaryPrimitives.WriteUInt16BigEndian(array7.AsSpan(10), (ushort)(count * 16 - num7 * 16));
			int num9 = 12 + count * 16;
			int num10 = -1;
			for (int num11 = 0; num11 < count; num11++)
			{
				(byte[], byte[]) tuple = list[num11];
				byte[] item = tuple.Item1;
				byte[] item2 = tuple.Item2;
				Span<byte> destination = array7.AsSpan(12 + num11 * 16, 16);
				item.CopyTo(destination);
				item2.CopyTo(array7, num9);
				BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4), Checksum(array7.AsSpan(num9, (item2.Length + 3) & -4)));
				BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(8), (uint)num9);
				BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(12), (uint)item2.Length);
				if (((ReadOnlySpan<byte>)item.AsSpan()).SequenceEqual("head"u8))
				{
					num10 = num9;
				}
				num9 += (item2.Length + 3) & -4;
			}
			if (num10 < 0)
			{
				throw new IOException("Unable to read the selected font.");
			}
			BinaryPrimitives.WriteUInt32BigEndian(array7.AsSpan(num10 + 8), 2981146554u - Checksum(array7));
			return array7;
		}
		finally
		{
			if (num3 != IntPtr.Zero)
			{
				SelectObject(num, num3);
			}
			if (num2 != IntPtr.Zero)
			{
				DeleteObject(num2);
			}
			DeleteDC(num);
		}
	}

	private static uint Checksum(ReadOnlySpan<byte> bytes)
	{
		uint num = 0u;
		for (int i = 0; i + 4 <= bytes.Length; i += 4)
		{
			num += BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(i));
		}
		return num;
	}

	[DllImport("gdi32.dll")]
	private static extern nint CreateCompatibleDC(nint dc);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
	private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);

	[DllImport("gdi32.dll")]
	private static extern nint SelectObject(nint dc, nint obj);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(nint obj);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteDC(nint dc);

	[DllImport("gdi32.dll")]
	private static extern uint GetFontData(nint dc, uint table, uint offset, [Out] byte[]? data, uint length);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
	private static extern uint GetGlyphIndicesW(nint dc, string text, int count, [Out] ushort[] glyphs, uint flags);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetTextFaceW(nint dc, int length, StringBuilder name);
}
