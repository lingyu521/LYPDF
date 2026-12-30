// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer;

public static partial class PdfContentEditing
{
	internal readonly record struct TextOperand(int Start, int End, byte[] Bytes);
	private sealed class InlineExtentException : IOException;

	// Match the ordinal of the page's top-level text object, never the first
	// occurrence of its string. PDF strings, names, comments and inline image
	// payloads are opaque. An unknown image extent must never be guessed by EI.
	internal ref struct TextOperators(ReadOnlySpan<byte> data)
	{
		private readonly ReadOnlySpan<byte> _data = data;
		private int _pos;
		internal bool InlineImage { get; private set; }

		private static bool Space(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;
		private static bool Boundary(byte c) => Space(c) || "()<>[]{}/%"u8.Contains(c);

		private void Skip()
		{
			while (_pos < _data.Length)
			{
				if (_data[_pos] == '%')
				{
					while (_pos < _data.Length && _data[_pos] is not (10 or 13)) _pos++;
				}
				else if (Space(_data[_pos])) _pos++;
				else return;
			}
		}

		private ReadOnlySpan<byte> Next(int depth = 0)
		{
			Skip();
			if (_pos == _data.Length || depth > 32) throw UnsafeRewrite();
			int start = _pos++;
			byte c = _data[start];
			if (c == '(')
			{
				int nested = 1;
				while (nested != 0)
				{
					if (_pos >= _data.Length) throw UnsafeRewrite();
					byte next = _data[_pos++];
					if (next == '\\') _pos++;
					else if (next == '(') nested++;
					else if (next == ')') nested--;
				}
			}
			else if (c == '[' || c == '<' && _pos < _data.Length && _data[_pos] == '<')
			{
				if (c == '<') _pos++;
				while (true)
				{
					Skip();
					if (_pos >= _data.Length) throw UnsafeRewrite();
					if (c == '[' && _data[_pos] == ']') { _pos++; break; }
					if (c == '<' && _data[_pos..].StartsWith(">>"u8)) { _pos += 2; break; }
					Next(depth + 1);
				}
			}
			else if (c == '<')
			{
				int end = _data[_pos..].IndexOf((byte)'>');
				if (end < 0) throw UnsafeRewrite();
				_pos += end + 1;
			}
			else
			{
				if (c != '/' && Boundary(c)) throw UnsafeRewrite();
				while (_pos < _data.Length && !Boundary(_data[_pos])) _pos++;
			}
			return _data[start.._pos];
		}

		private void Image()
		{
			InlineImage = true;
			int width = 0, height = 0, bits = 0, channels = 0;
			for (int n = 0; ; n++)
			{
				if (n > 8) throw UnsafeRewrite();
				var key = Next();
				if (key.SequenceEqual("ID"u8)) break;
				var value = Next();
				if (key.SequenceEqual("/W"u8) && width == 0) width = Positive(value);
				else if (key.SequenceEqual("/H"u8) && height == 0) height = Positive(value);
				else if (key.SequenceEqual("/BPC"u8) && bits == 0) bits = Positive(value);
				else if (key.SequenceEqual("/CS"u8) && channels == 0)
					channels = value.SequenceEqual("/G"u8) ? 1 : value.SequenceEqual("/RGB"u8) ? 3 : throw UnsafeRewrite();
				else throw UnsafeRewrite();
			}
			if (width == 0 || height == 0 || bits != 8 || channels == 0 ||
				_pos >= _data.Length || !Space(_data[_pos])) throw UnsafeRewrite();
			if (_data[_pos++] == 13 && _pos < _data.Length && _data[_pos] == 10) _pos++;
			_pos = checked(_pos + width * height * channels);
			if (_pos >= _data.Length || !Space(_data[_pos]) || !Next().SequenceEqual("EI"u8)) throw UnsafeRewrite();

			static int Positive(ReadOnlySpan<byte> bytes) =>
				Utf8Parser.TryParse(bytes, out int n, out int used) && used == bytes.Length && n > 0 ? n : throw UnsafeRewrite();
		}

		internal (int Start, int End)? Find(ref int ordinal)
		{
			int lastStart = -1, lastEnd = -1;
			bool text = false;
			(int, int)? result = null;
			while (true)
			{
				Skip();
				if (_pos == _data.Length) break;
				int start = _pos;
				var token = Next();
				if (token.SequenceEqual("BI"u8))
				{
					if (text) throw UnsafeRewrite();
					try { Image(); }
					catch (Exception ex) when (ex is IOException or OverflowException) { throw new InlineExtentException(); }
				}
				else if (token.SequenceEqual("BT"u8))
				{
					if (text) throw UnsafeRewrite();
					text = true;
				}
				else if (token.SequenceEqual("ET"u8))
				{
					if (!text) throw UnsafeRewrite();
					text = false;
				}
				else if (token.SequenceEqual("Tj"u8) || token.SequenceEqual("TJ"u8))
				{
					if (!text || lastStart < 0) throw UnsafeRewrite();
					var arg = _data[lastStart..lastEnd];
					if (token[1] == 'J' ? arg[0] != '[' : arg[0] != '<' && arg[0] != '(') throw UnsafeRewrite();
					if (ordinal-- == 0) result = (lastStart, lastEnd);
				}
				else if (token.SequenceEqual("'"u8) || token.SequenceEqual("\""u8)) throw UnsafeRewrite();
				lastStart = start;
				lastEnd = _pos;
			}
			if (text) throw UnsafeRewrite();
			return result;
		}

		internal static List<TextOperand> Operands(ReadOnlySpan<byte> value)
		{
			var parts = new List<TextOperand>();
			bool array = value[0] == '[';
			var scan = new TextOperators(array ? value[1..^1] : value);
			bool number = false;
			while (true)
			{
				scan.Skip();
				if (scan._pos == scan._data.Length) break;
				int start = scan._pos + (array ? 1 : 0);
				var token = scan.Next();
				if (token[0] is (byte)'<' or (byte)'(')
				{
					if (parts.Count >= MaxTextLength) throw UnsafeRewrite();
					var bytes = Decode(token);
					if (bytes.Length == 0) throw UnsafeRewrite();
					parts.Add(new TextOperand(start, start + token.Length, bytes));
					number = false;
				}
				else
				{
					if (!array || parts.Count == 0 || number ||
						!Utf8Parser.TryParse(token, out double adjust, out int used) ||
						used != token.Length || !double.IsFinite(adjust)) throw UnsafeRewrite();
					number = true;
				}
			}
			if (number || parts.Count == 0) throw UnsafeRewrite();
			return parts;
		}

		private static byte[] Decode(ReadOnlySpan<byte> token)
		{
			if (token.Length > MaxTextLength * 8 + 2) throw UnsafeRewrite();
			using var bytes = new MemoryStream();
			if (token[0] == '<')
			{
				int high = -1;
				foreach (byte c in token[1..^1])
				{
					if (Space(c)) continue;
					int digit = c >= '0' && c <= '9' ? c - '0' :
						(c | 32) >= 'a' && (c | 32) <= 'f' ? (c | 32) - 'a' + 10 : throw UnsafeRewrite();
					if (high < 0) high = digit;
					else { bytes.WriteByte((byte)(high * 16 + digit)); high = -1; }
				}
				if (high != -1) throw UnsafeRewrite();
			}
			else
			{
				for (int i = 1; i < token.Length - 1; i++)
				{
					byte c = token[i];
					if (c == '\\')
					{
						if (++i >= token.Length - 1) throw UnsafeRewrite();
						c = token[i];
						if (c >= '0' && c <= '7')
						{
							int n = c - '0';
							for (int j = 0; j < 2 && token[i + 1] >= '0' && token[i + 1] <= '7'; j++)
								n = n * 8 + token[++i] - '0';
							c = (byte)n;
						}
						else if (c != '(' && c != ')' && c != '\\') throw UnsafeRewrite();
					}
					else if (c is 10 or 13) throw UnsafeRewrite();
					bytes.WriteByte(c);
				}
			}
			return bytes.ToArray();
		}
	}
}
