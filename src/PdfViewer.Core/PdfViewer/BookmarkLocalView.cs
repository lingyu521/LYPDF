using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer;

public static class BookmarkLocalView
{
	public static OutlineItem Set(OutlineItem source, int page, double x, double y, double zoom)
	{
		ArgumentNullException.ThrowIfNull(source, "source");
		if (page < 0 || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(zoom) || zoom <= 0.0)
		{
			throw new ArgumentOutOfRangeException("page");
		}
		byte[] array = source.Payload?.Data ?? Empty(source);
		if (array.Length > 33554432)
		{
			throw new InvalidDataException("Bookmark view payload exceeds its budget.");
		}
		MemoryStream input = new MemoryStream(array, writable: false);
		BinaryReader reader;
		BinaryWriter writer;
		try
		{
			reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
			try
			{
				uint num = reader.ReadUInt32();
				uint num2 = reader.ReadUInt32();
				bool flag = num != 826429260;
				if (!flag)
				{
					bool flag2 = ((num2 > 99995 || num2 == 0));
					flag = flag2;
				}
				if (flag || reader.ReadUInt32() != 6)
				{
					throw new InvalidDataException("Invalid bookmark view payload.");
				}
				uint num3 = reader.ReadUInt32();
				if (num3 > 100000)
				{
					throw new InvalidDataException("Invalid bookmark dictionary.");
				}
				List<byte[]> list = new List<byte[]>();
				for (int i = 0; i < num3; i++)
				{
					long position = input.Position;
					string text = Encoding.UTF8.GetString(Bytes());
					SkipEdge();
					if ((!(text == "Dest") && !(text == "A")))
					{
						list.Add(array.AsSpan((int)position, (int)(input.Position - position)).ToArray());
					}
				}
				long position2 = input.Position;
				using MemoryStream memoryStream = new MemoryStream();
				writer = new BinaryWriter(memoryStream, Encoding.UTF8, leaveOpen: true);
				try
				{
					writer.Write(num);
					writer.Write(num2 + 5);
					writer.Write(6u);
					writer.Write((uint)(list.Count + 1));
					foreach (byte[] item in list)
					{
						writer.Write(item);
					}
					Text("Dest");
					Edge(0u, num2);
					writer.Write(array.AsSpan((int)position2));
					writer.Write(5u);
					writer.Write(5u);
					Edge(2u, (uint)page);
					Edge(0u, num2 + 1);
					Edge(0u, num2 + 2);
					Edge(0u, num2 + 3);
					Edge(0u, num2 + 4);
					writer.Write(4u);
					Text("XYZ");
					double[] array2 = new double[3] { x, y, zoom };
					foreach (double num4 in array2)
					{
						writer.Write(2u);
						Text(num4.ToString("0.#################", CultureInfo.InvariantCulture));
					}
					if (memoryStream.Length > 33554432)
					{
						throw new InvalidDataException("Bookmark view payload exceeds its budget.");
					}
					OutlineItem outlineItem = source.Clone();
					outlineItem.Page = page;
					outlineItem.ActionType = "";
					outlineItem.Destination = new BookmarkDestination
					{
						View = BookmarkView.XYZ,
						X = x,
						Y = y,
						Zoom = zoom,
						Parameters = new double[3] { x, y, zoom },
						NullableParameters = new double?[3] { x, y, zoom }
					};
					outlineItem.Payload = new BookmarkObjectPayload
					{
						Data = memoryStream.ToArray()
					};
					return outlineItem;
				}
				finally
				{
					if (writer != null)
					{
						((IDisposable)writer).Dispose();
					}
				}
			}
			finally
			{
				if (reader != null)
				{
					((IDisposable)reader).Dispose();
				}
			}
		}
		finally
		{
			if (input != null)
			{
				((IDisposable)input).Dispose();
			}
		}
		byte[] Bytes()
		{
			uint num5 = reader.ReadUInt32();
			if (num5 > input.Length - input.Position)
			{
				throw new InvalidDataException("Truncated bookmark graph.");
			}
			return reader.ReadBytes((int)num5);
		}
		void Edge(uint mode, uint id)
		{
			writer.Write(mode);
			writer.Write(id);
		}
		void SkipEdge()
		{
			switch (reader.ReadUInt32())
			{
			case 0u:
			case 1u:
			case 2u:
				reader.ReadUInt32();
				break;
			default:
				throw new InvalidDataException("Invalid bookmark graph edge.");
			case 3u:
			{
				uint num5 = reader.ReadUInt32();
				if (num5 > 128)
				{
					throw new InvalidDataException("Invalid bookmark catalog path.");
				}
				for (int k = 0; k < num5; k++)
				{
					switch (reader.ReadUInt32())
					{
					case 0u:
						Bytes();
						break;
					case 1u:
						reader.ReadUInt32();
						break;
					default:
						throw new InvalidDataException("Invalid bookmark catalog path.");
					}
				}
				break;
			}
			}
		}
		void Text(string value)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(value);
			writer.Write((uint)bytes.Length);
			writer.Write(bytes);
		}
	}

	private static byte[] Empty(OutlineItem source)
	{
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			float[] color = source.Color;
			bool flag = color != null && color.Length == 3 && color.All(float.IsFinite);
			writer.Write(826429260u);
			writer.Write(flag ? 6u : 2u);
			writer.Write(6u);
			writer.Write((!flag) ? 1u : 2u);
			Text("F");
			writer.Write(0u);
			writer.Write(1u);
			if (flag)
			{
				Text("C");
				writer.Write(0u);
				writer.Write(2u);
			}
			writer.Write(2u);
			Text(source.StyleFlags.ToString(CultureInfo.InvariantCulture));
			if (flag)
			{
				writer.Write(5u);
				writer.Write(3u);
				for (uint num = 3u; num < 6; num++)
				{
					writer.Write(0u);
					writer.Write(num);
				}
				float[] color2 = source.Color;
				foreach (float num2 in color2)
				{
					writer.Write(2u);
					Text(num2.ToString("0.#########", CultureInfo.InvariantCulture));
				}
			}
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Text(string value)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(value);
			writer.Write((uint)bytes.Length);
			writer.Write(bytes);
		}
	}
}
