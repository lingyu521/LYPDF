using System;
using System.Buffers.Binary;

namespace PdfViewer;

public static class FontGlyphCoverage
{
	public static bool? Contains(ReadOnlySpan<byte> data, int codePoint)
	{
		if (codePoint < 0 || codePoint > 1114111 || data.Length < 12)
		{
			return null;
		}
		return ContainsCore(data, codePoint);
	}

	private static bool? ContainsCore(ReadOnlySpan<byte> data, int codePoint)
	{
		try
		{
			uint num = BinaryPrimitives.ReadUInt32BigEndian(data);
			if ((num != 65536 && num != 1330926671 && num != 1953658213))
			{
				return null;
			}
			int num2 = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(4));
			if (num2 > 256 || 12 + 16L * (long)num2 > data.Length)
			{
				return null;
			}
			int num3 = -1;
			int num4 = 0;
			int num5 = 0;
			for (int i = 0; i < num2; i++)
			{
				ReadOnlySpan<byte> source = data.Slice(12 + i * 16, 16);
				uint num6 = BinaryPrimitives.ReadUInt32BigEndian(source);
				long num7 = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(8));
				long num8 = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(12));
				if (num7 + num8 <= data.Length)
				{
					if (num6 == 1668112752)
					{
						num3 = (int)num7;
						num4 = (int)num8;
					}
					if (num6 == 1835104368 && num8 >= 6)
					{
						num5 = BinaryPrimitives.ReadUInt16BigEndian(data.Slice((int)num7 + 4));
					}
				}
			}
			if (num3 < 0 || num4 < 4 || num5 <= 0)
			{
				return null;
			}
			ReadOnlySpan<byte> readOnlySpan = data.Slice(num3, num4);
			int num9 = BinaryPrimitives.ReadUInt16BigEndian(readOnlySpan.Slice(2));
			if (4 + (long)num9 * 8L > readOnlySpan.Length)
			{
				return null;
			}
			bool flag = false;
			for (int j = 0; j < num9; j++)
			{
				ReadOnlySpan<byte> source2 = readOnlySpan.Slice(4 + j * 8, 8);
				int num10 = BinaryPrimitives.ReadUInt16BigEndian(source2);
				int num11 = BinaryPrimitives.ReadUInt16BigEndian(source2.Slice(2));
				bool flag2 = num10 != 0;
				if (flag2)
				{
					bool flag3 = num10 == 3;
					if (flag3)
					{
						bool flag4 = ((num11 == 1 || num11 == 10));
						flag3 = flag4;
					}
					flag2 = !flag3;
				}
				if (flag2)
				{
					continue;
				}
				long num12 = BinaryPrimitives.ReadUInt32BigEndian(source2.Slice(4));
				if (num12 < 0 || num12 + 4 > readOnlySpan.Length)
				{
					continue;
				}
				ReadOnlySpan<byte> source3 = readOnlySpan.Slice((int)num12);
				int num13 = BinaryPrimitives.ReadUInt16BigEndian(source3);
				uint num14 = 0u;
				if (num13 == 12 && source3.Length >= 16)
				{
					long num15 = BinaryPrimitives.ReadUInt32BigEndian(source3.Slice(4));
					long num16 = BinaryPrimitives.ReadUInt32BigEndian(source3.Slice(12));
					if (num15 > source3.Length || 16 + num16 * 12 > num15 || num16 > 1000000)
					{
						continue;
					}
					flag = true;
					int num17 = 0;
					int num18 = (int)num16 - 1;
					while (num17 <= num18)
					{
						int num19 = num17 + (num18 - num17) / 2;
						ReadOnlySpan<byte> source4 = source3.Slice(16 + num19 * 12, 12);
						uint num20 = BinaryPrimitives.ReadUInt32BigEndian(source4);
						uint num21 = BinaryPrimitives.ReadUInt32BigEndian(source4.Slice(4));
						if (codePoint < num20)
						{
							num18 = num19 - 1;
							continue;
						}
						if (codePoint > num21)
						{
							num17 = num19 + 1;
							continue;
						}
						ulong num22 = (ulong)(BinaryPrimitives.ReadUInt32BigEndian(source4.Slice(8)) + codePoint - num20);
						num14 = (uint)((num22 < uint.MaxValue) ? num22 : 0u);
						break;
					}
				}
				else if (num13 == 4 && source3.Length >= 16)
				{
					int num23 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice(2));
					int num24 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice(6)) / 2;
					if (num23 > source3.Length || num24 < 1 || 16 + (long)num24 * 8L > num23)
					{
						continue;
					}
					flag = true;
					if (codePoint > 65535)
					{
						continue;
					}
					source3 = source3.Slice(0, num23);
					int num25 = 14;
					int num26 = 16 + num24 * 2;
					int num27 = 16 + num24 * 4;
					int num28 = 16 + num24 * 6;
					for (int k = 0; k < num24; k++)
					{
						int num29 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice(num25 + k * 2));
						int num30 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice(num26 + k * 2));
						if (codePoint < num30 || codePoint > num29)
						{
							continue;
						}
						int num31 = BinaryPrimitives.ReadInt16BigEndian(source3.Slice(num27 + k * 2));
						int num32 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice(num28 + k * 2));
						if (num32 == 0)
						{
							num14 = (uint)((codePoint + num31) & 0xFFFF);
							break;
						}
						long num33 = num28 + (long)k * 2L + num32 + (long)(codePoint - num30) * 2L;
						if (num33 + 2 <= num23)
						{
							num14 = BinaryPrimitives.ReadUInt16BigEndian(source3.Slice((int)num33));
							if (num14 != 0)
							{
								num14 = (uint)((num14 + num31) & 0xFFFF);
							}
						}
						break;
					}
				}
				if (num14 != 0 && num14 < num5)
				{
					return true;
				}
			}
			return flag ? new bool?(false) : ((bool?)null);
		}
		catch (ArgumentOutOfRangeException)
		{
			return null;
		}
	}
}
