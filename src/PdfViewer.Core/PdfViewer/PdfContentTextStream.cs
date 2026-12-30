// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Ref = PdfViewer.PdfPageInheritance.SnapshotReader.Ref;

namespace PdfViewer;

public static partial class PdfContentEditing
{
	private const int MaxOperatorBytes = 8 * 1024 * 1024;

	private static IOException UnsafeRewrite() => new("LYPDF_EDIT_UNSAFE_REWRITE");

	// Visit only the page-tree branch containing this index. Compare the
	// original and edited native objects as a separate check on this mapping.
	private static Ref SelectPage(Reader reader, int index, int pageCount)
	{
		var node = reader.Reference(reader.Dictionary(reader.Root)["Pages"]);
		int remaining = pageCount;
		int budget = 4096;
		for (int depth = 0; depth < 64; depth++)
		{
			var branch = reader.Dictionary(node);
			if (branch["Type"] == "/Page")
			{
				if (remaining != 1 || index != 0) throw UnsafeRewrite();
				return node;
			}
			if (branch["Type"] != "/Pages" || Size(branch["Count"]) != remaining) throw UnsafeRewrite();
			Ref? found = null;
			foreach (var kid in reader.References(branch["Kids"]))
			{
				if (--budget < 0) throw UnsafeRewrite();
				var child = reader.Dictionary(kid);
				if (reader.Reference(child["Parent"]) != node) throw UnsafeRewrite();
				int count = child["Type"] == "/Page" ? 1 : Size(child["Count"]);
				if (count > remaining) throw UnsafeRewrite();
				if (index < count)
				{
					found = kid;
					remaining = count;
					break;
				}
				index -= count;
				remaining -= count;
			}
			node = found ?? throw UnsafeRewrite();
		}
		throw UnsafeRewrite();

		static int Size(string raw) =>
			int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int result) && result > 0 ? result : throw UnsafeRewrite();
	}

	private sealed record OriginalTextStream(Reader Reader, Ref Page, Dictionary<string, string> PageDictionary,
		Ref[] Streams, int StreamIndex, MemoryStream Content, int Start, int End, TextOperand[] Parts, int Unit, bool Inline)
	{
		internal byte[] Suffix(string original, string text)
		{
			ReadOnlySpan<byte> stream = Content.GetBuffer().AsSpan(0, checked((int)Content.Length));
			byte[] operand = EncodeOperand(stream[Start..End], Parts, Unit, original, text);
			using var compressed = new MemoryStream();
			using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
			{
				z.Write(stream[..Start]);
				z.Write(operand);
				z.Write(stream[End..]);
			}
			var replacement = new Ref(Reader.NextObjectNumber, 0);
			Streams[StreamIndex] = replacement;
			PageDictionary["Contents"] = Streams.Length == 1 ? Reader.FormatReference(replacement) :
				"[" + string.Join(" ", Streams.Select(Reader.FormatReference)) + "]";
			return Reader.Append(new()
			{
				[Page.Number] = PageDictionary,
				[replacement.Number] = new()
				{
					["Length"] = compressed.Length.ToString(CultureInfo.InvariantCulture),
					["Filter"] = "/FlateDecode"
				}
			}, new Dictionary<int, byte[]> { [replacement.Number] = compressed.ToArray() }, suffixOnly: true);
		}
	}

	private static OriginalTextStream LocateText(PdfDocument doc, int index, string original, int ordinal)
	{
		if (!doc.CanSharePageBaseline || PdfiumNative.FPDF_GetFormType(doc.DocPtr) != 0 ||
			original.Length is 0 or > MaxTextLength || ordinal < 0) throw UnsafeRewrite();
		using var lease = doc.LeaseInput();
		var reader = new Reader(lease.Bytes);
		var page = SelectPage(reader, index, doc.PageCount);
		var dict = reader.Dictionary(page);
		string contents = dict["Contents"];
		Ref[] streams = reader.Resolve(contents).StartsWith('[')
			? reader.References(contents).Take(257).ToArray() : [reader.Reference(contents)];
		if (streams.Length is 0 or > 256) throw UnsafeRewrite();

		int budget = 64 * 1024 * 1024;
		for (int i = 0; i < streams.Length; i++)
		{
			var content = DecodeOperators(reader, streams[i], ref budget);
			if (content == null) continue;
			var span = content.GetBuffer().AsSpan(0, checked((int)content.Length));
			var parser = new TextOperators(span);
			var position = parser.Find(ref ordinal);
			if (position == null) continue;
			var (start, end) = position.Value;
			if (end - start > 256 * 1024) throw UnsafeRewrite();
			var parts = TextOperators.Operands(span[start..end]).ToArray();
			int total = parts.Sum(p => p.Bytes.Length);
			int unit = total / original.Length;
			if (unit is not (1 or 2) || total != unit * original.Length || parts.Any(p => p.Bytes.Length % unit != 0))
				throw UnsafeRewrite();
			return new OriginalTextStream(reader, page, dict, streams, i, content, start, end, parts, unit, parser.InlineImage);
		}
		throw UnsafeRewrite();
	}

	// A large CAD stream before the label can contain only drawing commands.
	// Stream over it with a bounded buffer, retaining no copy of those paths.
	private static MemoryStream? DecodeOperators(Reader reader, Ref reference, ref int budget)
	{
		var info = reader.Dictionary(reference);
		if (info.Keys.Any(k => k is not ("Length" or "Filter" or "DecodeParms")) ||
			!int.TryParse(reader.Resolve(info["Length"]), NumberStyles.None, CultureInfo.InvariantCulture, out int size) ||
			size > 16 * 1024 * 1024) throw UnsafeRewrite();
		var filter = info.GetValueOrDefault("Filter");
		if (filter is not (null or "/FlateDecode" or "/Fl")) throw UnsafeRewrite();
		if (info.GetValueOrDefault("DecodeParms") is { } param && param != "null")
		{
			var values = Reader.ParseDictionary(reader.Resolve(param));
			if (values.Count > 0 && (values.Count != 1 || values.GetValueOrDefault("Predictor") != "1")) throw UnsafeRewrite();
		}
		var bytes = reader.StreamBytes(reference, out _);
		if (!MemoryMarshal.TryGetArray(bytes, out var seg) || seg.Array == null) throw UnsafeRewrite();
		using var source = new MemoryStream(seg.Array, seg.Offset, seg.Count, writable: false);
		using var z = filter == null ? null : new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true);
		Stream input = z ?? (Stream)source;
		var buffer = ArrayPool<byte>.Shared.Rent(65536);
		try
		{
			// First determine whether a text operator is present. Include the
			// previous byte to catch operators straddling a decompression block.
			int length = 0;
			bool relevant = false;
			buffer[0] = 32;
			while (true)
			{
				int read = input.Read(buffer, 1, buffer.Length - 1);
				if (read == 0) break;
				if ((budget -= read) < 0) throw UnsafeRewrite();
				length += read;
				var chunk = buffer.AsSpan(0, read + 1);
				relevant |= chunk.IndexOf("BT"u8) >= 0 || chunk.IndexOf("Tj"u8) >= 0 || chunk.IndexOf("TJ"u8) >= 0 ||
					chunk.IndexOf("ET"u8) >= 0 || chunk.IndexOfAny((byte)'\'', (byte)'"') >= 0;
				buffer[0] = buffer[read];
			}
			if (!relevant) return null;
			if (length > MaxOperatorBytes) throw UnsafeRewrite();
			source.Position = 0;
			using var second = filter == null ? null : new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true);
			var content = new MemoryStream(length);
			content.SetLength(length);
			(second ?? (Stream)source).ReadExactly(content.GetBuffer().AsSpan(0, length));
			return content;
		}
		finally { ArrayPool<byte>.Shared.Return(buffer); }
	}

	// Reuse the PDF character codes, not glyph indices or guessed Unicode CIDs.
	// The candidate must independently map the result back to the requested text.
	internal static byte[] EncodeOperand(ReadOnlySpan<byte> operand, TextOperand[] parts, int unit, string original, string text)
	{
		int[] codes = new int[original.Length];
		var gaps = new (int Start, int Length)[original.Length];
		int position = 0;
		bool ascii = unit == 1;
		for (int p = 0; p < parts.Length; p++)
		{
			var part = parts[p];
			if (p != 0) gaps[position - 1] = (parts[p - 1].End, part.Start - parts[p - 1].End);
			for (int i = 0; i < part.Bytes.Length; i += unit)
			{
				int code = unit == 1 ? part.Bytes[i] : part.Bytes[i] * 256 + part.Bytes[i + 1];
				char ch = original[position];
				codes[position++] = code;
				ascii &= ch == code && ch is >= ' ' and <= '~';
			}
		}

		int[] encoded = MatchGlyphs(original, codes, text, ascii);
		using var output = new MemoryStream();
		if (text.Length == original.Length)
		{
			int previous = 0;
			position = 0;
			foreach (var part in parts)
			{
				output.Write(operand[previous..part.Start]);
				var slice = text.AsSpan(position, part.Bytes.Length / unit);
				if (original.AsSpan(position, slice.Length).SequenceEqual(slice)) output.Write(operand[part.Start..part.End]);
				else WriteCodes(encoded.AsSpan(position, slice.Length));
				position += slice.Length;
				previous = part.End;
			}
			output.Write(operand[previous..]);
		}
		else if (operand[0] != '[') WriteCodes(encoded);
		else
		{
			var map = EditMapping(original, text);
			output.WriteByte((byte)'[');
			for (int i = 0; i < text.Length; i++)
			{
				WriteCodes(encoded.AsSpan(i, 1));
				if (i == text.Length - 1) break;
				int from = i < map.Prefix ? i : i >= map.NewEnd ? i + map.OldEnd - map.NewEnd : Math.Max(0, map.Prefix - 1);
				var gap = gaps[from];
				if (gap.Length > 0)
				{
					if (gap.Length > 64) throw UnsafeRewrite();
					output.Write(operand.Slice(gap.Start, gap.Length));
				}
			}
			output.WriteByte((byte)']');
		}
		return output.ToArray();

		void WriteCodes(ReadOnlySpan<int> value)
		{
			output.WriteByte((byte)'<');
			foreach (int code in value)
			{
				for (int shift = unit * 8 - 4; shift >= 0; shift -= 4)
					output.WriteByte("0123456789ABCDEF"u8[(code >> shift) & 15]);
			}
			output.WriteByte((byte)'>');
		}
	}

	// CAD subset fonts can assign several glyph codes to the same Unicode
	// character. Preserve unchanged occurrences and move changed codes in order.
	// Never select an arbitrary alternate glyph for an ambiguous new insertion.
	internal static int[] MatchGlyphs(string original, int[] source, string text, bool ascii)
	{
		var map = EditMapping(original, text);
		var result = new int[text.Length];
		source.AsSpan(0, map.Prefix).CopyTo(result);
		source.AsSpan(map.OldEnd).CopyTo(result.AsSpan(map.NewEnd));
		var unique = new Dictionary<char, int>();
		var changed = new Dictionary<char, Queue<int>>();
		for (int i = 0; i < original.Length; i++)
		{
			char ch = original[i];
			if (!unique.TryAdd(ch, source[i]) && unique[ch] != source[i]) unique[ch] = -1;
			if (i < map.Prefix || i >= map.OldEnd) continue;
			if (!changed.TryGetValue(ch, out var queue)) changed[ch] = queue = new();
			queue.Enqueue(source[i]);
		}
		for (int i = map.Prefix; i < map.NewEnd; i++)
		{
			char ch = text[i];
			if (changed.TryGetValue(ch, out var queue) && queue.TryDequeue(out int code)) result[i] = code;
			else if (unique.TryGetValue(ch, out code) && code >= 0) result[i] = code;
			else if (ascii && ch is >= ' ' and <= '~') result[i] = ch;
			else throw UnsafeRewrite();
		}
		return result;
	}
}
