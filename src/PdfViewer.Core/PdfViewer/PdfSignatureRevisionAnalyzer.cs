using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace PdfViewer;

public static class PdfSignatureRevisionAnalyzer
{
	private sealed class UnsupportedException(string code, string message) : Exception(message)
	{
		public string Code { get; } = code;
	}

	private enum Kind
	{
		Integer,
		Name,
		String,
		Array,
		Dictionary,
		Reference,
		Other
	}

	private sealed class Node
	{
		public Kind Kind;

		public int Start;

		public int End;

		public long Number;

		public string? Text;

		public byte[]? Bytes;

		public List<Node>? Items;

		public Dictionary<string, Node>? Dictionary;
	}

	private sealed record Entry(long Object, int Generation, int Kind, int Offset);

	private sealed record Tail(int Xref, int Start, int End);

	private sealed record Section(int Offset, Dictionary<long, Entry> Entries, int Previous);

	private sealed class Parser(ReadOnlyMemory<byte> memory, CancellationToken token)
	{
		private int _work;

		private int _entryCount;

		private int _decodedBytes;

		private ReadOnlySpan<byte> Data => memory.Span;

		private void Budget()
		{
			if ((++_work & 0x3FF) == 0)
			{
				token.ThrowIfCancellationRequested();
			}
			if (_work > 4000000)
			{
				throw new UnsupportedException("budget", "PDF revision syntax exceeds the bounded validation budget.");
			}
		}

		private static bool White(byte b)
		{
			switch (b)
			{
			case 0:
			case 9:
			case 10:
			case 12:
			case 13:
			case 32:
				return true;
			default:
				return false;
			}
		}

		private static bool Delimiter(byte b)
		{
			bool flag = White(b);
			if (!flag)
			{
				bool flag2;
				switch (b)
				{
				case 37:
				case 40:
				case 41:
				case 47:
				case 60:
				case 62:
				case 91:
				case 93:
				case 123:
				case 125:
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			return flag;
		}

		private void Space(ref int p, int limit)
		{
			while (p < limit)
			{
				if (White(Data[p]))
				{
					p++;
					Budget();
					continue;
				}
				if (Data[p] != 37)
				{
					break;
				}
				while (true)
				{
					bool flag = p < limit;
					if (flag)
					{
						byte b = Data[p];
						bool flag2 = ((b == 10 || b == 13));
						flag = !flag2;
					}
					if (!flag)
					{
						break;
					}
					p++;
					Budget();
				}
			}
		}

		private bool Word(ref int p, int limit, string word)
		{
			Space(ref p, limit);
			if (limit - p < word.Length)
			{
				return false;
			}
			for (int i = 0; i < word.Length; i++)
			{
				if (Data[p + i] != word[i])
				{
					return false;
				}
			}
			if (p + word.Length < limit && !Delimiter(Data[p + word.Length]))
			{
				return false;
			}
			p += word.Length;
			return true;
		}

		private void Require(ref int p, int limit, string word)
		{
			if (!Word(ref p, limit, word))
			{
				throw new InvalidDataException("Expected PDF token " + word + ".");
			}
		}

		private long Integer(ref int p, int limit)
		{
			Space(ref p, limit);
			int num = p;
			bool flag = p < limit;
			if (flag)
			{
				byte b = Data[p];
				bool flag2 = ((b == 43 || b == 45));
				flag = flag2;
			}
			if (flag)
			{
				p++;
			}
			int num2 = p;
			while (p < limit)
			{
				byte b = Data[p];
				if (b < 48 || b > 57)
				{
					break;
				}
				p++;
				if (p - num > 20)
				{
					throw new OverflowException();
				}
			}
			if (num2 == p || (p < limit && !Delimiter(Data[p])))
			{
				throw new InvalidDataException("Expected a bounded PDF integer.");
			}
			Encoding aSCII = Encoding.ASCII;
			ReadOnlySpan<byte> data = Data;
			int num3 = num;
			if (!long.TryParse(aSCII.GetString(data.Slice(num3, p - num3)), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var result))
			{
				throw new OverflowException();
			}
			return result;
		}

		private int Offset(long value, int limit)
		{
			if (value < 0 || value >= limit)
			{
				throw new InvalidDataException("PDF offset lies outside its revision.");
			}
			return checked((int)value);
		}

		public Tail ReadTail(int end)
		{
			int num = end;
			while (num > 0 && White(Data[num - 1]))
			{
				num--;
				Budget();
			}
			ReadOnlySpan<byte> other = "%%EOF"u8;
			if (num >= 5)
			{
				ReadOnlySpan<byte> data = Data;
				int num2 = num - 5;
				if (data.Slice(num2, num - num2).SequenceEqual(other))
				{
					int num3 = num - 5;
					if (num3 == 0 || !White(Data[num3 - 1]))
					{
						throw new InvalidDataException("The PDF EOF marker lacks a token boundary.");
					}
					int num4 = num3;
					while (num4 > 0 && White(Data[num4 - 1]))
					{
						num4--;
						Budget();
					}
					int num5 = num4;
					while (num5 > 0)
					{
						byte b = Data[num5 - 1];
						if (b < 48 || b > 57)
						{
							break;
						}
						num5--;
						Budget();
					}
					if (num5 == num4)
					{
						throw new InvalidDataException("The PDF revision has no startxref offset.");
					}
					int num6 = num5;
					while (num6 > 0 && White(Data[num6 - 1]))
					{
						num6--;
						Budget();
					}
					int num7 = num6 - 9;
					if (num7 >= 0)
					{
						ReadOnlySpan<byte> data2 = Data;
						num2 = num7;
						if (data2.Slice(num2, num6 - num2).SequenceEqual("startxref"u8) && (num7 <= 0 || Delimiter(Data[num7 - 1])))
						{
							int p = num5;
							long value = Integer(ref p, num4);
							if (p != num4)
							{
								throw new InvalidDataException("Malformed PDF startxref offset.");
							}
							return new Tail(Offset(value, num7), num7, end);
						}
					}
					throw new InvalidDataException("The PDF revision has no bounded startxref trailer.");
				}
			}
			throw new InvalidDataException("The covered revision does not end with a PDF EOF marker; trailing non-whitespace bytes are not accepted.");
		}

		public List<Section> ReadChain(Tail tail, int limit)
		{
			List<Section> list = new List<Section>();
			HashSet<int> hashSet = new HashSet<int>();
			int num = tail.Xref;
			while (true)
			{
				token.ThrowIfCancellationRequested();
				if (list.Count >= 256)
				{
					throw new UnsupportedException("budget", "More than 256 PDF revisions cannot be safely analyzed.");
				}
				if (!hashSet.Add(num))
				{
					throw new InvalidDataException("Cyclic PDF Prev cross-reference chain.");
				}
				Section section = ReadSection(num, limit, (list.Count == 0) ? tail : null);
				list.Add(section);
				if (section.Previous < 0)
				{
					break;
				}
				if (section.Previous >= num)
				{
					throw new InvalidDataException("The PDF Prev chain does not point backwards.");
				}
				num = section.Previous;
			}
			return list;
		}

		private Section ReadSection(int offset, int limit, Tail? requiredTail)
		{
			int p = offset;
			bool flag = Word(ref p, limit, "xref");
			Dictionary<long, Entry> dictionary = new Dictionary<long, Entry>();
			Node node;
			if (flag)
			{
				while (true)
				{
					Space(ref p, limit);
					int num = p;
					if (Word(ref p, limit, "trailer"))
					{
						break;
					}
					p = num;
					long num2 = Integer(ref p, limit);
					long num3 = Integer(ref p, limit);
					if (num2 < 0 || num3 < 0 || num3 > 250000 || num2 > 2000000000 - num3)
					{
						throw new UnsupportedException("budget", "PDF xref subsection exceeds the validation budget.");
					}
					ReserveEntries(num3);
					for (long num4 = 0L; num4 < num3; num4++)
					{
						Budget();
						long num5 = Integer(ref p, limit);
						long num6 = Integer(ref p, limit);
						if (num5 < 0 || num6 < 0 || num6 > 65535)
						{
							throw new InvalidDataException("Invalid PDF xref entry.");
						}
						Space(ref p, limit);
						bool flag2 = p >= limit;
						if (!flag2)
						{
							byte b = Data[p];
							bool flag3 = ((b == 102 || b == 110));
							flag2 = !flag3;
						}
						if (flag2)
						{
							throw new InvalidDataException("Invalid PDF xref entry type.");
						}
						int num7 = ((Data[p++] == 110) ? 1 : 0);
						if (p < limit && !Delimiter(Data[p]))
						{
							throw new InvalidDataException("Invalid PDF xref entry delimiter.");
						}
						int offset2 = ((num7 == 1) ? Offset(num5, offset) : 0);
						if (!dictionary.TryAdd(num2 + num4, new Entry(num2 + num4, (int)num6, num7, offset2)))
						{
							throw new InvalidDataException("Overlapping PDF xref subsections.");
						}
					}
				}
				node = Value(ref p, limit, 0);
			}
			else
			{
				p = offset;
				long num8 = Integer(ref p, limit);
				long num9 = Integer(ref p, limit);
				Require(ref p, limit, "obj");
				node = Value(ref p, limit, 0);
				if (node.Kind != Kind.Dictionary || Name(node, "Type") != "XRef")
				{
					throw new InvalidDataException("startxref does not point to a cross-reference table or stream.");
				}
				long num10 = Number(node, "Length", -1L);
				if (num10 < 0 || num10 > 16777216)
				{
					throw new UnsupportedException("xrefStreamLength", "Indirect or oversized xref stream lengths are not supported by the bounded validator.");
				}
				Require(ref p, limit, "stream");
				if (p < limit && Data[p] == 13)
				{
					p++;
					if (p < limit && Data[p] == 10)
					{
						p++;
					}
				}
				else
				{
					if (p >= limit || Data[p] != 10)
					{
						throw new InvalidDataException("PDF stream lacks its required line ending.");
					}
					p++;
				}
				int num11 = checked(p + (int)num10);
				if (num11 > limit)
				{
					throw new InvalidDataException("Cross-reference stream exceeds its revision.");
				}
				ReadOnlySpan<byte> data = Data;
				int num12 = p;
				byte[] decoded = DecodeXref(data.Slice(num12, num11 - num12), node);
				p = num11;
				Require(ref p, limit, "endstream");
				Require(ref p, limit, "endobj");
				AddStreamEntries(dictionary, decoded, node, limit);
				if (num8 < 0 || num9 < 0 || num9 > 65535)
				{
					throw new InvalidDataException("Invalid xref stream object identity.");
				}
				if (!dictionary.TryGetValue(num8, out var value) || value.Kind != 1 || value.Offset != offset || value.Generation != num9)
				{
					throw new InvalidDataException("Cross-reference stream has no matching self entry.");
				}
			}
			if (node.Kind != Kind.Dictionary)
			{
				throw new InvalidDataException("PDF trailer is not a dictionary.");
			}
			if (node.Dictionary.ContainsKey("Encrypt"))
			{
				throw new UnsupportedException("encrypted", "Encrypted PDF revision verification requires a security-handler-aware signature parser.");
			}
			if (node.Dictionary.ContainsKey("XRefStm"))
			{
				throw new UnsupportedException("hybridXref", "Hybrid cross-reference sections are not supported by this validator.");
			}
			long num13 = Number(node, "Prev", -1L);
			if (num13 < 0 && node.Dictionary.ContainsKey("Prev"))
			{
				throw new InvalidDataException("A PDF Prev offset cannot be negative.");
			}
			int previous = ((num13 < 0) ? (-1) : Offset(num13, offset));
			if ((object)requiredTail != null)
			{
				Space(ref p, limit);
				if (p != requiredTail.Start)
				{
					throw new InvalidDataException("Cross-reference section does not terminate at the signed revision trailer.");
				}
			}
			return new Section(offset, dictionary, previous);
		}

		private static string? Name(Node dictionary, string key)
		{
			if (!dictionary.Dictionary.TryGetValue(key, out Node value) || value.Kind != Kind.Name)
			{
				return null;
			}
			return value.Text;
		}

		private static long Number(Node dictionary, string key, long missing)
		{
			if (!dictionary.Dictionary.TryGetValue(key, out Node value))
			{
				return missing;
			}
			if (value.Kind != Kind.Integer)
			{
				throw new UnsupportedException("indirectStructure", "Indirect or noninteger PDF " + key + " values cannot be structurally verified.");
			}
			return value.Number;
		}

		private byte[] DecodeXref(ReadOnlySpan<byte> encoded, Node trailer)
		{
			if (trailer.Dictionary.ContainsKey("DecodeParms"))
			{
				throw new UnsupportedException("xrefPredictor", "Cross-reference stream predictors require additional validation.");
			}
			if (!trailer.Dictionary.TryGetValue("Filter", out Node value))
			{
				ReserveDecoded(encoded.Length);
				return encoded.ToArray();
			}
			if (value.Kind == Kind.Array && value.Items.Count == 1)
			{
				value = value.Items[0];
			}
			bool flag = value.Kind != Kind.Name;
			if (!flag)
			{
				string text = value.Text;
				bool flag2 = ((text == "FlateDecode" || text == "Fl"));
				flag = !flag2;
			}
			if (flag)
			{
				throw new UnsupportedException("xrefFilter", "This cross-reference stream filter is not supported.");
			}
			try
			{
				using MemoryStream stream = new MemoryStream(encoded.ToArray(), writable: false);
				using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
				using MemoryStream memoryStream = new MemoryStream();
				byte[] array = new byte[8192];
				while (true)
				{
					token.ThrowIfCancellationRequested();
					int num = zLibStream.Read(array);
					if (num == 0)
					{
						break;
					}
					if (memoryStream.Length + num > 16777216)
					{
						throw new UnsupportedException("budget", "Inflated xref stream exceeds the validation budget.");
					}
					ReserveDecoded(num);
					memoryStream.Write(array, 0, num);
				}
				return memoryStream.ToArray();
			}
			catch (InvalidDataException)
			{
				throw new InvalidDataException("The xref Flate stream is malformed.");
			}
		}

		private void ReserveEntries(long count)
		{
			if (count < 0 || count > 250000 - _entryCount)
			{
				throw new UnsupportedException("budget", "Aggregate cross-reference entries exceed the bounded validation budget.");
			}
			_entryCount += (int)count;
		}

		private void ReserveDecoded(int count)
		{
			if (count < 0 || count > 33554432 - _decodedBytes)
			{
				throw new UnsupportedException("budget", "Aggregate decoded cross-reference bytes exceed the validation budget.");
			}
			_decodedBytes += count;
		}

		private void AddStreamEntries(Dictionary<long, Entry> entries, byte[] decoded, Node trailer, int limit)
		{
			if (!trailer.Dictionary.TryGetValue("W", out Node value) || value.Kind != Kind.Array || value.Items.Count != 3 || value.Items.Any((Node x) => x.Kind != Kind.Integer || x.Number < 0 || x.Number > 8))
			{
				throw new InvalidDataException("Invalid xref stream field widths.");
			}
			int[] array = value.Items.Select((Node x) => (int)x.Number).ToArray();
			int num = array.Sum();
			if (num == 0)
			{
				throw new InvalidDataException("Empty xref stream records.");
			}
			long num2 = Number(trailer, "Size", -1L);
			if (num2 < 0 || num2 > 2000000000)
			{
				throw new UnsupportedException("budget", "Invalid or unsupported xref Size.");
			}
			List<long> list = new List<long> { 0L, num2 };
			if (trailer.Dictionary.TryGetValue("Index", out Node value2))
			{
				if (value2.Kind != Kind.Array || value2.Items.Count % 2 != 0 || value2.Items.Any((Node x) => x.Kind != Kind.Integer || x.Number < 0))
				{
					throw new InvalidDataException("Invalid xref stream Index.");
				}
				list = value2.Items.Select((Node x) => x.Number).ToList();
			}
			int p = 0;
			long num3 = 0L;
			for (int num4 = 0; num4 < list.Count; num4 += 2)
			{
				long num5 = list[num4];
				long num6 = list[num4 + 1];
				num3 += num6;
				if (num3 > 250000 || num5 > 2000000000 - num6 || checked(num6 * num) > decoded.Length - p)
				{
					throw new UnsupportedException("budget", "Xref stream record count exceeds bounds.");
				}
				ReserveEntries(num6);
				for (long num7 = 0L; num7 < num6; num7++)
				{
					Budget();
					ulong num8 = ((array[0] == 0) ? 1 : ReadField(array[0]));
					ulong num9 = ReadField(array[1]);
					ulong num10 = ReadField(array[2]);
					if (num8 > 2 || num9 > int.MaxValue || num10 > int.MaxValue)
					{
						throw new UnsupportedException("xrefEntry", "An xref entry exceeds the supported source-byte ABI.");
					}
					if (num8 == 1 && (num9 == 0L || num9 >= (ulong)limit || num10 > 65535))
					{
						throw new InvalidDataException("Invalid xref stream object offset or generation.");
					}
					if (!entries.TryAdd(num5 + num7, new Entry(num5 + num7, (int)num10, (int)num8, (int)num9)))
					{
						throw new InvalidDataException("Overlapping xref stream subsections.");
					}
				}
			}
			if (p != decoded.Length)
			{
				throw new InvalidDataException("Unexpected extra xref stream records.");
			}
			ulong ReadField(int width)
			{
				ulong num11 = 0uL;
				for (int i = 0; i < width; i++)
				{
					num11 = (num11 << 8) | decoded[checked(p++)];
				}
				return num11;
			}
		}

		public Node ReadObject(Entry entry, int limit)
		{
			int p = entry.Offset;
			long num = Integer(ref p, limit);
			long num2 = Integer(ref p, limit);
			if (num != entry.Object || num2 != entry.Generation)
			{
				throw new InvalidDataException("The signature container does not match its cross-reference object identity.");
			}
			Require(ref p, limit, "obj");
			Node result = Value(ref p, limit, 0);
			Require(ref p, limit, "endobj");
			return result;
		}

		public void CheckObjectEnvelopes(List<Section> chain, Dictionary<long, Entry> effective, Entry signature, int limit)
		{
			Dictionary<int, Entry> dictionary = new Dictionary<int, Entry>();
			foreach (Section item in chain)
			{
				foreach (Entry value4 in item.Entries.Values)
				{
					if (value4.Kind == 1 && value4.Offset <= signature.Offset)
					{
						if (dictionary.TryGetValue(value4.Offset, out var value) && (value.Object != value4.Object || value.Generation != value4.Generation))
						{
							throw new InvalidDataException("Two cross-reference identities share an object offset.");
						}
						dictionary.TryAdd(value4.Offset, value4);
					}
				}
			}
			int num = 0;
			foreach (Entry item2 in dictionary.Values.OrderBy((Entry x) => x.Offset))
			{
				token.ThrowIfCancellationRequested();
				if (item2.Offset < num)
				{
					throw new InvalidDataException("An object xref points inside another PDF object or stream.");
				}
				int p = item2.Offset;
				if (Integer(ref p, limit) != item2.Object || Integer(ref p, limit) != item2.Generation)
				{
					throw new InvalidDataException("An object header disagrees with its cross-reference identity.");
				}
				Require(ref p, limit, "obj");
				Node node = Value(ref p, limit, 0);
				int num2 = p;
				if (node.Kind == Kind.Dictionary && Word(ref p, limit, "stream"))
				{
					if (!node.Dictionary.TryGetValue("Length", out Node value2))
					{
						throw new InvalidDataException("A PDF stream lacks its length.");
					}
					long number;
					if (value2.Kind == Kind.Integer)
					{
						number = value2.Number;
					}
					else
					{
						if (value2.Kind != Kind.Reference)
						{
							throw new UnsupportedException("streamLength", "A complex stream length cannot be verified.");
						}
						string[] array = value2.Text.Split(' ');
						long key = long.Parse(array[0], CultureInfo.InvariantCulture);
						int num3 = int.Parse(array[1], CultureInfo.InvariantCulture);
						if (!effective.TryGetValue(key, out Entry value3) || value3.Kind != 1 || value3.Generation != num3)
						{
							throw new UnsupportedException("streamLength", "A compressed or unresolved stream length prevents object-envelope validation.");
						}
						Node node2 = ReadObject(value3, limit);
						if (node2.Kind != Kind.Integer)
						{
							throw new UnsupportedException("streamLength", "A noninteger indirect stream length cannot be verified.");
						}
						number = node2.Number;
					}
					if (number < 0 || number > limit)
					{
						throw new InvalidDataException("A PDF stream length exceeds its revision.");
					}
					if (p < limit && Data[p] == 13)
					{
						p++;
						if (p < limit && Data[p] == 10)
						{
							p++;
						}
					}
					else
					{
						if (p >= limit || Data[p] != 10)
						{
							throw new InvalidDataException("A PDF stream lacks its line ending.");
						}
						p++;
					}
					p = checked(p + (int)number);
					if (p > limit)
					{
						throw new InvalidDataException("A PDF stream exceeds its revision.");
					}
					Require(ref p, limit, "endstream");
				}
				else
				{
					p = num2;
				}
				Require(ref p, limit, "endobj");
				num = p;
			}
		}

		private Node Value(ref int p, int limit, int depth)
		{
			Budget();
			if (depth > 32)
			{
				throw new UnsupportedException("budget", "PDF dictionary nesting exceeds the validation budget.");
			}
			Space(ref p, limit);
			if (p >= limit)
			{
				throw new InvalidDataException("Truncated PDF object.");
			}
			int num = p;
			byte b = Data[p++];
			Node node;
			MemoryStream value;
			if (b == 60 && p < limit && Data[p] == 60)
			{
				p++;
				node = new Node
				{
					Kind = Kind.Dictionary,
					Dictionary = new Dictionary<string, Node>()
				};
				while (true)
				{
					Space(ref p, limit);
					if (p + 1 < limit && Data[p] == 62 && Data[p + 1] == 62)
					{
						break;
					}
					Node node2 = Value(ref p, limit, depth + 1);
					if (node2.Kind != Kind.Name || !node.Dictionary.TryAdd(node2.Text, Value(ref p, limit, depth + 1)))
					{
						throw new InvalidDataException("A PDF dictionary has a non-name or duplicate key.");
					}
				}
				p += 2;
			}
			else if (b == 91)
			{
				node = new Node
				{
					Kind = Kind.Array,
					Items = new List<Node>()
				};
				while (true)
				{
					Space(ref p, limit);
					if (p >= limit)
					{
						throw new InvalidDataException("Truncated PDF array.");
					}
					if (Data[p] == 93)
					{
						break;
					}
					if (node.Items.Count >= 1000000)
					{
						throw new UnsupportedException("budget", "PDF array exceeds the validation budget.");
					}
					node.Items.Add(Value(ref p, limit, depth + 1));
				}
				p++;
			}
			else if (b == 47)
			{
				StringBuilder stringBuilder = new StringBuilder();
				while (p < limit && !Delimiter(Data[p]))
				{
					Budget();
					byte b2 = Data[p++];
					if (b2 == 35 && p + 1 < limit && Hex(Data[p]) >= 0 && Hex(Data[p + 1]) >= 0)
					{
						b2 = (byte)((Hex(Data[p]) << 4) | Hex(Data[p + 1]));
						p += 2;
					}
					if (stringBuilder.Length > 1048576)
					{
						throw new UnsupportedException("budget", "PDF name exceeds the validation budget.");
					}
					stringBuilder.Append((char)b2);
				}
				node = new Node
				{
					Kind = Kind.Name,
					Text = stringBuilder.ToString()
				};
			}
			else if ((b == 40 || b == 60))
			{
				value = new MemoryStream();
				try
				{
					if (b == 60)
					{
						int num2 = -1;
						bool flag = false;
						while (p < limit)
						{
							Budget();
							byte b3 = Data[p++];
							if (White(b3))
							{
								continue;
							}
							if (b3 == 62)
							{
								if (num2 >= 0)
								{
									Append((byte)(num2 << 4));
								}
								flag = true;
								break;
							}
							int num3 = Hex(b3);
							if (num3 < 0)
							{
								throw new InvalidDataException("Invalid hexadecimal PDF string.");
							}
							if (num2 < 0)
							{
								num2 = num3;
								continue;
							}
							Append((byte)((num2 << 4) | num3));
							num2 = -1;
						}
						if (!flag)
						{
							throw new InvalidDataException("Unterminated hexadecimal PDF string.");
						}
					}
					else
					{
						int num4 = 1;
						while (p < limit && num4 > 0)
						{
							Budget();
							byte b4 = Data[p++];
							switch (b4)
							{
							case 92:
								if (p >= limit)
								{
									throw new InvalidDataException("Truncated literal PDF escape.");
								}
								b4 = Data[p++];
								switch (b4)
								{
								case 13:
									if (p < limit && Data[p] == 10)
									{
										p++;
									}
									break;
								case 48:
								case 49:
								case 50:
								case 51:
								case 52:
								case 53:
								case 54:
								case 55:
								{
									int num5 = b4 - 48;
									for (int i = 0; i < 2; i++)
									{
										if (p >= limit)
										{
											break;
										}
										byte b5 = Data[p];
										if (b5 < 48 || b5 > 55)
										{
											break;
										}
										num5 = (num5 << 3) + Data[p++] - 48;
									}
									Append((byte)num5);
									break;
								}
								default:
									Append(b4 switch
									{
										110 => (byte)10, 
										114 => (byte)13, 
										116 => (byte)9, 
										98 => (byte)8, 
										102 => (byte)12, 
										_ => b4, 
									});
									break;
								case 10:
									break;
								}
								break;
							case 40:
								if (++num4 > 32)
								{
									throw new UnsupportedException("budget", "PDF literal-string nesting exceeds the validation budget.");
								}
								Append(b4);
								break;
							case 41:
								if (--num4 > 0)
								{
									Append(b4);
								}
								break;
							case 13:
								if (p < limit && Data[p] == 10)
								{
									p++;
								}
								Append(10);
								break;
							default:
								Append(b4);
								break;
							}
						}
						if (num4 != 0)
						{
							throw new InvalidDataException("Unterminated literal PDF string.");
						}
					}
					node = new Node
					{
						Kind = Kind.String,
						Bytes = value.ToArray()
					};
				}
				finally
				{
					if (value != null)
					{
						((IDisposable)value).Dispose();
					}
				}
			}
			else
			{
				while (p < limit && !Delimiter(Data[p]))
				{
					p++;
					Budget();
				}
				if (p == num + 1 && Delimiter(b))
				{
					throw new InvalidDataException("Unexpected PDF object delimiter.");
				}
				Encoding aSCII = Encoding.ASCII;
				ReadOnlySpan<byte> data = Data;
				int num6 = num;
				string text = aSCII.GetString(data.Slice(num6, p - num6));
				node = (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var result) ? new Node
				{
					Kind = Kind.Integer,
					Number = result
				} : new Node
				{
					Kind = Kind.Other,
					Text = text
				});
				if (node.Kind == Kind.Integer)
				{
					int p2 = p;
					try
					{
						long num7 = Integer(ref p2, limit);
						if (node.Number >= 0 && num7 >= 0 && num7 <= 65535 && Word(ref p2, limit, "R"))
						{
							node.Kind = Kind.Reference;
							node.Text = $"{node.Number} {num7} R";
							p = p2;
						}
					}
					catch (InvalidDataException)
					{
					}
				}
			}
			node.Start = num;
			node.End = p;
			return node;
			void Append(byte v)
			{
				if (value.Length >= 16777216)
				{
					throw new UnsupportedException("budget", "PDF string exceeds the validation budget.");
				}
				value.WriteByte(v);
			}
		}

		private static int Hex(byte b)
		{
			switch (b)
			{
			case 48:
			case 49:
			case 50:
			case 51:
			case 52:
			case 53:
			case 54:
			case 55:
			case 56:
			case 57:
				return b - 48;
			case 65:
			case 66:
			case 67:
			case 68:
			case 69:
			case 70:
				return b - 65 + 10;
			case 97:
			case 98:
			case 99:
			case 100:
			case 101:
			case 102:
				return b - 97 + 10;
			default:
				return -1;
			}
		}
	}

	public static PdfSignatureRevisionAnalysis Analyze(ReadOnlyMemory<byte> bytes, PdfSignatureData signature, CancellationToken cancellationToken = default(CancellationToken))
	{
		long signedEnd = 0L;
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			int[] byteRange = signature.ByteRange;
			if (byteRange.Length != 4 || byteRange[0] != 0 || byteRange.Any((int x) => x < 0))
			{
				return Result("invalid", "byteRange", "ByteRange must contain two nonnegative ranges, start at zero and exclude exactly one Contents token.");
			}
			long num = byteRange[1];
			long num2 = byteRange[2];
			signedEnd = num2 + byteRange[3];
			if (num < 1 || num2 <= num || byteRange[3] < 1 || signedEnd > bytes.Length)
			{
				return Result("invalid", "byteRangeBounds", "Signature byte ranges overlap, are empty or exceed the immutable source bytes.");
			}
			if (num2 - num > 33554432 || signature.Contents.Length > 16777216)
			{
				return Result("unsupported", "budget", "Signature Contents exceeds the bounded validation budget.");
			}
			Parser parser = new Parser(bytes, cancellationToken);
			Tail signedTail = parser.ReadTail((int)signedEnd);
			List<Section> list = parser.ReadChain(signedTail, (int)signedEnd);
			Entry entry = null;
			Dictionary<long, Entry> dictionary = new Dictionary<long, Entry>();
			foreach (Section item in list)
			{
				foreach (KeyValuePair<long, Entry> entry2 in item.Entries)
				{
					dictionary.TryAdd(entry2.Key, entry2.Value);
				}
			}
			foreach (Entry value4 in dictionary.Values)
			{
				if (value4.Kind == 1 && value4.Offset <= num && ((object)entry == null || value4.Offset > entry.Offset))
				{
					entry = value4;
				}
			}
			if ((object)entry == null)
			{
				return Result("invalid", "contentsObject", "The Contents exclusion is not inside a live, uncompressed xref object.");
			}
			parser.CheckObjectEnvelopes(list, dictionary, entry, (int)signedEnd);
			Node root = parser.ReadObject(entry, (int)signedEnd);
			int num3 = 0;
			foreach (Node item2 in DescendantDictionaries(root))
			{
				if (item2.Dictionary.TryGetValue("Contents", out Node value) && value.Kind == Kind.String && value.Start == num && value.End == num2 && ((ReadOnlySpan<byte>)value.Bytes.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)signature.Contents) && item2.Dictionary.TryGetValue("ByteRange", out Node value2) && value2.Kind == Kind.Array && value2.Items.Count == 4)
				{
					bool flag = true;
					for (int num4 = 0; num4 < 4; num4++)
					{
						flag &= value2.Items[num4].Kind == Kind.Integer && value2.Items[num4].Number == byteRange[num4];
					}
					bool flag2 = ((!item2.Dictionary.TryGetValue("SubFilter", out Node value3)) ? string.IsNullOrEmpty(signature.SubFilter) : (value3.Kind == Kind.Name && value3.Text == signature.SubFilter));
					if (flag & flag2)
					{
						num3++;
					}
				}
			}
			if (num3 != 1)
			{
				return Result("invalid", "contentsBinding", "The excluded token is not the unique matching Contents value of the signature dictionary in the signed revision.");
			}
			if (signedEnd < bytes.Length)
			{
				Tail tail = parser.ReadTail(bytes.Length);
				List<Section> list2 = parser.ReadChain(tail, bytes.Length);
				int num5 = list2.FindIndex((Section x) => x.Offset == signedTail.Xref);
				if (num5 < 1)
				{
					return Result("invalid", "revisionChain", "The current PDF does not append the signed revision through a valid Prev chain.");
				}
				if (list2.Take(num5).Any((Section x) => x.Offset < signedEnd))
				{
					return Result("invalid", "revisionOverlap", "A later cross-reference section points inside the signed revision.");
				}
				return Result("valid", "laterRevisionsNeedReview", "The signed byte envelope is intact; later revisions exist and their semantic changes have not been authorized or validated.");
			}
			return Result("valid", "currentRevision", "The signature excludes its exact Contents token and covers the current PDF revision. Cryptographic and certificate verification are separate.");
		}
		catch (UnsupportedException ex)
		{
			return Result("unsupported", ex.Code, ex.Message);
		}
		catch (InvalidDataException ex2)
		{
			return Result("invalid", "pdfStructure", ex2.Message);
		}
		catch (OverflowException)
		{
			return Result("invalid", "integerOverflow", "A PDF offset or length exceeds supported source-byte bounds.");
		}
		PdfSignatureRevisionAnalysis Result(string state, string code, string detail)
		{
			string status = state;
			string failureCode = code;
			string detail2 = detail;
			long signedRevisionLength = signedEnd;
			bool coversCurrentDocument = signedEnd > 0 && signedEnd == bytes.Length;
			bool hasLaterRevisions = signedEnd > 0 && signedEnd < bytes.Length;
			uint docMdpPermission = signature.DocMdpPermission;
			string modificationAssessment;
			if (state != "valid")
			{
				modificationAssessment = "unknown";
			}
			else
			{
				modificationAssessment = ((signedEnd < bytes.Length) ? "needsReview" : "noneAfterSigning");
			}
			return new PdfSignatureRevisionAnalysis(status, failureCode, detail2, signedRevisionLength, coversCurrentDocument, hasLaterRevisions, docMdpPermission, modificationAssessment);
		}
	}

	private static IEnumerable<Node> DescendantDictionaries(Node root)
	{
		Stack<Node> stack = new Stack<Node>();
		stack.Push(root);
		while (stack.Count > 0)
		{
			Node node = stack.Pop();
			if (node.Kind == Kind.Dictionary)
			{
				yield return node;
				foreach (Node value in node.Dictionary.Values)
				{
					stack.Push(value);
				}
			}
			else
			{
				if (node.Kind != Kind.Array)
				{
					continue;
				}
				foreach (Node item in node.Items)
				{
					stack.Push(item);
				}
			}
		}
	}
}
