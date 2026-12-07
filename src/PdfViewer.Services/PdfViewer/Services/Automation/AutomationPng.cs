using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace PdfViewer.Services.Automation;

internal static class AutomationPng
{
	public static byte[] Encode(byte[] bgra, int width, int height)
	{
		if (width < 1 || height < 1 || bgra.LongLength != (long)width * (long)height * 4)
		{
			throw new ArgumentException("无效预览像素。");
		}
		using MemoryStream memoryStream = new MemoryStream();
		memoryStream.Write(new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 });
		byte[] array = new byte[13];
		BinaryPrimitives.WriteInt32BigEndian(array, width);
		BinaryPrimitives.WriteInt32BigEndian(array.AsSpan(4), height);
		array[8] = 8;
		array[9] = 2;
		Chunk(memoryStream, "IHDR", array);
		using MemoryStream memoryStream2 = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream2, CompressionLevel.Fastest, leaveOpen: true))
		{
			byte[] array2 = new byte[width * 3 + 1];
			for (int i = 0; i < height; i++)
			{
				for (int j = 0; j < width; j++)
				{
					int num = (i * width + j) * 4;
					int num2 = 1 + j * 3;
					array2[num2] = bgra[num + 2];
					array2[num2 + 1] = bgra[num + 1];
					array2[num2 + 2] = bgra[num];
				}
				zLibStream.Write(array2);
			}
		}
		Chunk(memoryStream, "IDAT", memoryStream2.ToArray());
		Chunk(memoryStream, "IEND", Array.Empty<byte>());
		return memoryStream.ToArray();
	}

	private static void Chunk(Stream output, string type, byte[] data)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32BigEndian(array, data.Length);
		output.Write(array);
		byte[] bytes = Encoding.ASCII.GetBytes(type);
		output.Write(bytes);
		output.Write(data);
		uint num = uint.MaxValue;
		foreach (byte item in bytes.Concat(data))
		{
			num ^= item;
			for (int i = 0; i < 8; i++)
			{
				num = (num >> 1) ^ (uint)(((num & 1) != 0) ? (-306674912) : 0);
			}
		}
		BinaryPrimitives.WriteUInt32BigEndian(array, ~num);
		output.Write(array);
	}
}
