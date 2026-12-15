// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace PdfViewer.Cad;

internal static partial class CadPdfPageUnits
{
	// Optional reader-only shortcut. Decode just the index and the object
	// streams reached from the page tree. Never inspect page content here.
	private sealed partial class Parser
	{
		private sealed record ObjectStream(byte[] Data, int[] Ids, int[] Offsets);
		private readonly Dictionary<int, (int Stream, int Slot)> _packed = new();
		private readonly Dictionary<int, ObjectStream> _decoded = new();
		private int _remainingBytes = 16 * 1024 * 1024;

		private static int Positive(object? value, int limit) =>
			value is double n && n > 0 && n <= limit && n == (int)n ? (int)n :
				throw new IOException("Invalid PDF index size.");

		private ZLibStream OpenFlate(Dictionary<string, object?> dict)
		{
			if (!_streams.TryGetValue(dict, out var slice) || slice.Length is <= 0 or > 4 * 1024 * 1024 ||
				Get(dict, "Filter") is not Name { Value: "FlateDecode" } || dict.ContainsKey("F"))
				throw new IOException("Unsupported PDF index encoding.");
			return new ZLibStream(new MemoryStream(bytes, slice.Offset, slice.Length, writable: false),
				CompressionMode.Decompress);
		}

		private void ReadPackedIndex(int position)
		{
			_pos = position;
			if (!int.TryParse(Token(), out int id) || id <= 0)
				throw new IOException("Missing PDF cross-reference stream.");
			_offsets.Add(id, position);
			var index = Dict(Resolve(new Ref(id, 0)));
			int size = Positive(Get(index, "Size"), 200_000);
			if (id >= size || Get(index, "Type") is not Name { Value: "XRef" } ||
				index.ContainsKey("Prev") || index.ContainsKey("XRefStm") || index.ContainsKey("Encrypt") ||
				Get(index, "W") is not List<object?> { Count: 3 } widths || widths is not [1.0, 4.0, 2.0] ||
				(index.ContainsKey("Index") && (Get(index, "Index") is not List<object?> ranges ||
					ranges is not [0.0, double end] || end != size)) ||
				Get(index, "DecodeParms") is not Dictionary<string, object?> parameters ||
				Get(parameters, "Predictor") is not 12.0 || Get(parameters, "Columns") is not 7.0 ||
				Get(parameters, "Colors") is not (null or 1.0) || Get(parameters, "BitsPerComponent") is not (null or 8.0))
				throw new IOException("Unsupported PDF cross-reference layout.");
			_root = Get(index, "Root") as Ref ?? throw new IOException("Missing PDF catalog.");
			_offsets.Clear();
			using var input = OpenFlate(index);
			Span<byte> row = stackalloc byte[8];
			Span<byte> previous = stackalloc byte[7];
			previous.Clear();
			for (int i = 0; i < size; i++)
			{
				input.ReadExactly(row);
				// PNG rows carry their own filter, even with /Predictor 12.
				int upperLeft = 0;
				for (int j = 0; j < previous.Length; j++)
				{
					int up = previous[j], left = j == 0 ? 0 : previous[j - 1];
					int predicted = row[0] switch
					{
						0 => 0, 1 => left, 2 => up, 3 => (left + up) / 2,
						4 => Paeth(left, up, upperLeft),
						_ => throw new IOException("Invalid PDF cross-reference predictor.")
					};
					previous[j] = unchecked((byte)(predicted + row[j + 1]));
					upperLeft = up;
				}
				int field = BinaryPrimitives.ReadInt32BigEndian(previous[1..]);
				int slot = BinaryPrimitives.ReadUInt16BigEndian(previous[5..]);
				switch (previous[0])
				{
					case 0: break;
					case 1 when field > 0 && field < bytes.Length:
						_offsets.Add(i, field);
						break;
					case 2 when field > 0 && field < size && field != i:
						_packed.Add(i, (field, slot));
						break;
					default: throw new IOException("Invalid PDF cross-reference entry.");
				}
			}
			if (input.ReadByte() != -1 || !_offsets.TryGetValue(id, out int start) || start != position)
				throw new IOException("Inconsistent PDF cross-reference stream.");
		}

		private static int Paeth(int left, int up, int upperLeft)
		{
			int p = left + up - upperLeft;
			int a = Math.Abs(p - left), b = Math.Abs(p - up), c = Math.Abs(p - upperLeft);
			return a <= b && a <= c ? left : b <= c ? up : upperLeft;
		}

		private ObjectStream DecodeObjects(int number)
		{
			if (_decoded.Count >= 64 || !_offsets.ContainsKey(number))
				throw new IOException("Invalid PDF object stream reference.");
			var dict = Dict(Resolve(new Ref(number, 0)));
			if (Get(dict, "Type") is not Name { Value: "ObjStm" } || Get(dict, "DecodeParms") != null ||
				dict.ContainsKey("Extends"))
				throw new IOException("Unsupported PDF object stream.");
			int count = Positive(Get(dict, "N"), 4096);
			using var input = OpenFlate(dict);
			using var output = new MemoryStream();
			var buffer = new byte[8192];
			int read;
			while ((read = input.Read(buffer)) > 0)
			{
				if (output.Length + read > 2 * 1024 * 1024 || (_remainingBytes -= read) < 0)
					throw new IOException("PDF page index exceeds its decoding budget.");
				output.Write(buffer, 0, read);
			}

			byte[] data = output.ToArray();
			int first = Positive(Get(dict, "First"), data.Length - 1);
			var header = new Parser(data[..first], true) { _probeTokensRemaining = _probeTokensRemaining };
			var ids = new int[count];
			var offsets = new int[count + 1];
			for (int i = 0; i < count; i++)
			{
				if (!int.TryParse(header.Token(), out ids[i]) || ids[i] <= 0 ||
					!int.TryParse(header.Token(), out int offset) || offset < 0 || offset >= data.Length - first ||
					(i == 0 ? offset != 0 : first + offset <= offsets[i - 1]))
					throw new IOException("Invalid PDF object stream header.");
				offsets[i] = first + offset;
			}
			if (header.Token() != "")
				throw new IOException("Excess PDF object stream header data.");
			_probeTokensRemaining = header._probeTokensRemaining;
			offsets[count] = data.Length;
			return new ObjectStream(data, ids, offsets);
		}

		private object? ReadPackedObject(Ref reference, int stream, int slot)
		{
			if (!_decoded.TryGetValue(stream, out var block))
				_decoded.Add(stream, block = DecodeObjects(stream));
			if (reference.Generation != 0 || slot >= block.Ids.Length || block.Ids[slot] != reference.Number)
				throw new IOException("PDF object stream index mismatch.");
			var member = new Parser(block.Data[block.Offsets[slot]..block.Offsets[slot + 1]], true)
				{ _probeTokensRemaining = _probeTokensRemaining };
			object? value = member.Value(0);
			if (member.Token() != "")
				throw new IOException("Invalid PDF object boundary.");
			_probeTokensRemaining = member._probeTokensRemaining;
			return value;
		}
	}
}
