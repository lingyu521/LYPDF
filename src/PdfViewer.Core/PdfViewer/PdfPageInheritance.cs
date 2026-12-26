using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PdfViewer;

public static class PdfPageInheritance
{
	internal sealed record StructureProof(Dictionary<int, byte[]> Objects, (int Number, int Generation)[] Pages, HashSet<int> PageObjects, HashSet<int> TreeObjects, HashSet<int> UnreferencedEmptyDictionaries, HashSet<int> UnreferencedOutlineTypeShells, byte[] SemanticTrailer);

	internal sealed record PreparedSnapshot(byte[] Pdf, StructureProof Proof);

	internal sealed class SnapshotReader
	{
		internal readonly record struct Ref(int Number, int Generation);

		private readonly PdfBytes _bytes;

		private readonly StructureText _text;

		private readonly Dictionary<int, (int Offset, int Generation)> _offsets = new Dictionary<int, (int, int)>();

		private readonly Dictionary<string, string> _trailer;

		private readonly int _xref;

		private readonly int _size;

		internal Ref Root { get; }

		internal int NextObjectNumber => _size;

		internal SnapshotReader(PdfBytes bytes)
		{
			if (bytes.Length > 536870912)
			{
				throw Invalid();
			}
			_bytes = bytes;
			_text = new StructureText(bytes);
			int num = bytes.Span.LastIndexOf("startxref"u8);
			if (num < 0)
			{
				throw Invalid();
			}
			int position = num + 9;
			if (!int.TryParse(Token(ref position), NumberStyles.None, CultureInfo.InvariantCulture, out _xref) || _xref < 0 || _xref >= bytes.Length)
			{
				throw Invalid();
			}
			position = _xref;
			if (Token(ref position) != "xref")
			{
				throw Invalid();
			}
			while (true)
			{
				string text = Token(ref position);
				if (text == "trailer")
				{
					break;
				}
				if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || !int.TryParse(Token(ref position), NumberStyles.None, CultureInfo.InvariantCulture, out var result2) || result < 0 || result2 < 0 || result2 > 500000 || result > int.MaxValue - result2)
				{
					throw Invalid();
				}
				for (int i = 0; i < result2; i++)
				{
					if (!int.TryParse(Token(ref position), NumberStyles.None, CultureInfo.InvariantCulture, out var result3) || !int.TryParse(Token(ref position), NumberStyles.None, CultureInfo.InvariantCulture, out var result4))
					{
						throw Invalid();
					}
					string text2 = Token(ref position);
					if (text2 == "n")
					{
						if (result3 < 0 || result3 >= bytes.Length || result4 < 0 || result4 > 65535 || !_offsets.TryAdd(result + i, (result3, result4)))
						{
							throw Invalid();
						}
						if (_offsets.Count > 250000)
						{
							throw Invalid();
						}
					}
					else if (text2 != "f")
					{
						throw Invalid();
					}
				}
			}
			Skip(ref position);
			_trailer = ParseDictionary(ReadValue(ref position, 0));
			if (_trailer.ContainsKey("Encrypt") || _trailer.ContainsKey("Prev") || _trailer.ContainsKey("XRefStm"))
			{
				throw Invalid();
			}
			if (!int.TryParse(_trailer.GetValueOrDefault("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out _size) || _size <= 0 || _offsets.Keys.Any((int n) => n >= _size))
			{
				throw Invalid();
			}
			Root = Reference(_trailer.GetValueOrDefault("Root") ?? throw Invalid());
		}

		internal Dictionary<string, string> Dictionary(Ref reference)
		{
			return ParseDictionary(ObjectValue(reference));
		}

		internal byte[] SemanticTrailerFingerprint()
		{
			Dictionary<string, string> dictionary = new Dictionary<string, string>(_trailer);
			dictionary.Remove("Size");
			dictionary.Remove("ID");
			string text = Serialize(dictionary);
			if (text.Length > 67108864)
			{
				throw Integrity();
			}
			int tokens = 0;
			return SHA256.HashData(Encoding.Latin1.GetBytes(Canonical(text, 0, ref tokens)));
		}

		internal (int Number, int Generation)[] PageSequence(int expected, CancellationToken cancel)
		{
			Ref node = Reference(Dictionary(Root).GetValueOrDefault("Pages") ?? throw Integrity());
			List<(int, int)> pages = new List<(int, int)>();
			HashSet<int> visited = new HashSet<int>();
			if (Walk(node, null, 0) != expected)
			{
				throw Integrity();
			}
			return pages.ToArray();
			int Walk(Ref obj, Ref? parent, int depth)
			{
				cancel.ThrowIfCancellationRequested();
				if (depth > 128 || !visited.Add(obj.Number) || visited.Count > (long)expected * 3L + 256)
				{
					throw Integrity();
				}
				Dictionary<string, string> dictionary = Dictionary(obj);
				if (parent.HasValue && Reference(dictionary.GetValueOrDefault("Parent") ?? throw Integrity()) != parent.Value)
				{
					throw Integrity();
				}
				string text = Resolve(dictionary.GetValueOrDefault("Type") ?? "");
				if (text == "/Page")
				{
					pages.Add((obj.Number, obj.Generation));
					if (pages.Count > expected)
					{
						throw Integrity();
					}
					return 1;
				}
				if (text != "/Pages")
				{
					throw Integrity();
				}
				int num = 0;
				foreach (Ref item in References(dictionary.GetValueOrDefault("Kids") ?? throw Integrity()))
				{
					num = checked(num + Walk(item, obj, depth + 1));
				}
				if (!int.TryParse(Resolve(dictionary.GetValueOrDefault("Count") ?? ""), out var result) || result != num)
				{
					throw Integrity();
				}
				return num;
			}
		}

		internal Dictionary<int, byte[]> Fingerprints(SortedDictionary<int, Dictionary<string, string>> overrides, HashSet<int> pageObjects, HashSet<int> treeObjects, CancellationToken cancel, HashSet<int>? emptyOrphans = null, HashSet<int>? outlineShells = null)
		{
			Dictionary<int, byte[]> dictionary = new Dictionary<int, byte[]>(_offsets.Count);
			long num = 0L;
			int tokens = 0;
			int tokens2 = 0;
			HashSet<int> hashSet = ((emptyOrphans == null && outlineShells == null) ? null : new HashSet<int>());
			foreach (var (num3, tuple2) in _offsets)
			{
				cancel.ThrowIfCancellationRequested();
				int position;
				(position, _) = tuple2;
				if (Token(ref position) != num3.ToString(CultureInfo.InvariantCulture) || Token(ref position) != tuple2.Item2.ToString(CultureInfo.InvariantCulture) || Token(ref position) != "obj")
				{
					throw Integrity();
				}
				string text = ReadValue(ref position, 0);
				Skip(ref position);
				int num4 = -1;
				int result = 0;
				if (hashSet != null)
				{
					CollectReferences(text, 0, hashSet, ref tokens2);
				}
				if (_bytes.Span[position..].StartsWith("stream"u8))
				{
					Dictionary<string, string> dictionary2 = ParseDictionary(text);
					if (!int.TryParse(Resolve(dictionary2.GetValueOrDefault("Length") ?? ""), NumberStyles.None, CultureInfo.InvariantCulture, out result) || result < 0)
					{
						throw Integrity();
					}
					position += 6;
					if (position < _text.Length && _text[position] == '\r')
					{
						position++;
						if (position < _text.Length && _text[position] == '\n')
						{
							position++;
						}
					}
					else
					{
						if (position >= _text.Length || _text[position] != '\n')
						{
							throw Integrity();
						}
						position++;
					}
					num4 = position;
					if (result > _bytes.Length - position)
					{
						throw Integrity();
					}
					position += result;
					if (Token(ref position) != "endstream")
					{
						throw Integrity();
					}
					dictionary2["Length"] = result.ToString(CultureInfo.InvariantCulture);
					text = Serialize(dictionary2);
				}
				if (Token(ref position) != "endobj")
				{
					throw Integrity();
				}
				if (hashSet != null && num4 < 0 && text.StartsWith("<<", StringComparison.Ordinal))
				{
					Dictionary<string, string> dictionary3 = ParseDictionary(text);
					if (dictionary3.Count == 0)
					{
						emptyOrphans?.Add(num3);
					}
					else if (dictionary3.Count == 1 && dictionary3.GetValueOrDefault("Type") == "/Outlines")
					{
						outlineShells?.Add(num3);
					}
				}
				if (overrides.TryGetValue(num3, out Dictionary<string, string> value))
				{
					text = Serialize(value);
				}
				if (pageObjects.Contains(num3) || treeObjects.Contains(num3))
				{
					Dictionary<string, string> dictionary4 = ParseDictionary(text);
					if (pageObjects.Contains(num3))
					{
						dictionary4.Remove("Parent");
					}
					else
					{
						dictionary4.Remove("Kids");
						dictionary4.Remove("Count");
					}
					text = Serialize(dictionary4);
				}
				string text2 = Canonical(text, 0, ref tokens);
				num += text2.Length;
				if (num > 67108864 || tokens > 6000000)
				{
					throw Integrity();
				}
				using IncrementalHash incrementalHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
				incrementalHash.AppendData(Encoding.Latin1.GetBytes(text2));
				if (num4 >= 0)
				{
					incrementalHash.AppendData("\nSTREAM\n"u8);
					incrementalHash.AppendData(_bytes.Span.Slice(num4, result));
				}
				dictionary.Add(num3, incrementalHash.GetHashAndReset());
			}
			CollectReferences(Serialize(_trailer), 0, hashSet ?? new HashSet<int>(), ref tokens2);
			if (hashSet != null)
			{
				emptyOrphans?.ExceptWith(hashSet);
				outlineShells?.ExceptWith(hashSet);
			}
			return dictionary;
		}

		private void CollectReferences(string value, int depth, HashSet<int> referenced, ref int tokens)
		{
			if (depth > 128 || ++tokens > 6000000)
			{
				throw Integrity();
			}
			if (value.StartsWith("<<", StringComparison.Ordinal))
			{
				foreach (string value2 in ParseDictionary(value).Values)
				{
					CollectReferences(value2, depth + 1, referenced, ref tokens);
				}
				return;
			}
			if (value.StartsWith('['))
			{
				ValueReader valueReader = new ValueReader(value)
				{
					Position = 1
				};
				while (true)
				{
					valueReader.Skip();
					if (valueReader.Position == value.Length - 1)
					{
						return;
					}
					if (valueReader.Position >= value.Length - 1)
					{
						break;
					}
					CollectReferences(valueReader.Read(depth + 1), depth + 1, referenced, ref tokens);
				}
				throw Integrity();
			}
			if (!value.StartsWith('(') && !value.StartsWith('<') && !value.StartsWith('/') && TryReference(value, out var reference))
			{
				referenced.Add(reference.Number);
			}
		}

		private string Canonical(string value, int depth, ref int tokens)
		{
			if (depth > 128 || ++tokens > 6000000)
			{
				throw Integrity();
			}
			if (value.StartsWith("<<", StringComparison.Ordinal))
			{
				Dictionary<string, string> source = ParseDictionary(value);
				StringBuilder stringBuilder = new StringBuilder("<<");
				foreach (var (name, value2) in source.OrderBy((KeyValuePair<string, string> p) => p.Key, StringComparer.Ordinal))
				{
					stringBuilder.Append('/').Append(EncodeName(name)).Append(' ')
						.Append(Canonical(value2, depth + 1, ref tokens))
						.Append('\n');
				}
				return stringBuilder.Append(">>").ToString();
			}
			if (value.StartsWith('['))
			{
				ValueReader valueReader = new ValueReader(value)
				{
					Position = 1
				};
				StringBuilder stringBuilder2 = new StringBuilder("[");
				while (true)
				{
					valueReader.Skip();
					if (valueReader.Position == value.Length - 1)
					{
						break;
					}
					if (valueReader.Position >= value.Length - 1)
					{
						throw Integrity();
					}
					stringBuilder2.Append(Canonical(valueReader.Read(depth + 1), depth + 1, ref tokens)).Append(' ');
				}
				return stringBuilder2.Append(']').ToString();
			}
			if (value.StartsWith('/'))
			{
				return "/" + EncodeName(DecodeName(value.Substring(1)));
			}
			if (value.StartsWith('(') || value.StartsWith('<'))
			{
				return value;
			}
			if (TryReference(value, out var reference))
			{
				return $"{reference.Number} {reference.Generation} R";
			}
			bool flag;
			switch (value)
			{
			case "null":
			case "true":
			case "false":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				return value;
			}
			if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result))
			{
				return result.ToString("R", CultureInfo.InvariantCulture);
			}
			throw Integrity();
		}

		internal string Resolve(string value)
		{
			HashSet<int> hashSet = new HashSet<int>();
			Ref reference;
			while (TryReference(value, out reference))
			{
				if (!hashSet.Add(reference.Number) || hashSet.Count > 128)
				{
					throw Invalid();
				}
				value = ObjectValue(reference);
			}
			return value;
		}

		internal Ref Reference(string value)
		{
			if (!TryReference(value, out var reference))
			{
				throw Invalid();
			}
			return reference;
		}

		internal bool TryReference(string value, out Ref reference)
		{
			reference = default;
			string[] array = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
			if (array.Length != 3 || array[2] != "R" || !int.TryParse(array[0], NumberStyles.None, CultureInfo.InvariantCulture, out var result) || !int.TryParse(array[1], NumberStyles.None, CultureInfo.InvariantCulture, out var result2))
			{
				return false;
			}
			if (!_offsets.TryGetValue(result, out (int, int) value2) || value2.Item2 != result2)
			{
				throw Invalid();
			}
			reference = new Ref(result, result2);
			return true;
		}

		internal IEnumerable<string> ArrayItems(string value)
		{
			string array = Resolve(value);
			if (array.Length < 2 || array[0] != '[' || array[^1] != ']')
			{
				throw Invalid();
			}
			ValueReader cursor = new ValueReader(array) { Position = 1 };
			while (true)
			{
				cursor.Skip();
				if (cursor.Position == array.Length - 1)
				{
					yield break;
				}
				if (cursor.Position > array.Length - 1)
				{
					throw Invalid();
				}
				yield return cursor.Read(0);
			}
		}

		internal IEnumerable<Ref> References(string value) => ArrayItems(value).Select(Reference);

		internal string AdoptAnnotation(string value, Ref original, IReadOnlyDictionary<Ref, Ref> redirects,
			SortedDictionary<int, Dictionary<string, string>> changes)
		{
			Dictionary<string, string> annotation = ParseDictionary(Resolve(value));
			annotation["P"] = FormatReference(original);
			if (annotation.TryGetValue("Dest", out string? destination))
			{
				annotation["Dest"] = RemapDestination(destination);
			}
			if (annotation.TryGetValue("A", out string? action))
			{
				string resolved = Resolve(action);
				if (resolved.StartsWith("<<", StringComparison.Ordinal))
				{
					Dictionary<string, string> dictionary = ParseDictionary(resolved);
					if (dictionary.GetValueOrDefault("S") == "/GoTo" && dictionary.TryGetValue("D", out string? target))
					{
						string mapped = RemapDestination(target);
						if (mapped != target)
						{
							dictionary["D"] = mapped;
							annotation["A"] = Serialize(dictionary);
						}
					}
				}
			}
			if (!TryReference(value, out Ref reference))
			{
				return Serialize(annotation);
			}
			if (changes.TryGetValue(reference.Number, out Dictionary<string, string>? previous) &&
				previous.GetValueOrDefault("P") != annotation["P"])
			{
				throw Invalid();
			}
			changes[reference.Number] = annotation;
			return value;

			string RemapDestination(string destinationValue)
			{
				if (!Resolve(destinationValue).StartsWith("[", StringComparison.Ordinal))
				{
					return destinationValue;
				}
				string[] parts = ArrayItems(destinationValue).ToArray();
				if (parts.Length == 0 || !TryReference(parts[0], out Ref old) || !redirects.TryGetValue(old, out Ref updated))
				{
					return destinationValue;
				}
				parts[0] = FormatReference(updated);
				return "[" + string.Join(" ", parts) + "]";
			}
		}

		internal static string FormatReference(Ref reference) =>
			FormattableString.Invariant($"{reference.Number} {reference.Generation} R");


		private string ObjectValue(Ref reference) => ObjectValue(reference, out _);

		private string ObjectValue(Ref reference, out int end)
		{
			if (!_offsets.TryGetValue(reference.Number, out (int, int) value) || value.Item2 != reference.Generation)
			{
				throw Invalid();
			}
			var (position, _) = value;
			if (Token(ref position) != reference.Number.ToString(CultureInfo.InvariantCulture) || Token(ref position) != reference.Generation.ToString(CultureInfo.InvariantCulture) || Token(ref position) != "obj")
			{
				throw Invalid();
			}
			string result = ReadValue(ref position, 0);
			end = position;
			return result;
		}

		// Only on PDFium-normalized snapshots. Never look for "endstream" in binary data.
		internal ReadOnlyMemory<byte> StreamBytes(Ref reference, out Dictionary<string, string> dictionary)
		{
			dictionary = ParseDictionary(ObjectValue(reference, out int offset));
			if (Token(ref offset) != "stream" || !dictionary.TryGetValue("Length", out string? raw) ||
				!int.TryParse(Resolve(raw), NumberStyles.None, CultureInfo.InvariantCulture, out int length))
				throw Invalid();
			if (offset < _text.Length && _text[offset] == '\r') offset++;
			if (offset >= _text.Length || _text[offset++] != '\n' || length > _bytes.Length - offset) throw Invalid();
			int end = offset + length;
			if (Token(ref end) != "endstream") throw Invalid();
			return _bytes.AsMemory(offset, length);
		}

		internal static Dictionary<string, string> ParseDictionary(string value)
		{
			if (!value.StartsWith("<<", StringComparison.Ordinal) || !value.EndsWith(">>", StringComparison.Ordinal))
			{
				throw Invalid();
			}
			ValueReader valueReader = new ValueReader(value)
			{
				Position = 2
			};
			Dictionary<string, string> dictionary = new Dictionary<string, string>();
			string text;
			do
			{
				valueReader.Skip();
				if (valueReader.Position == value.Length - 2)
				{
					return dictionary;
				}
				if (valueReader.Position >= value.Length - 2)
				{
					throw Invalid();
				}
				text = valueReader.Read(0);
			}
			while (text.StartsWith('/') && dictionary.TryAdd(DecodeName(text.Substring(1)), valueReader.Read(0)));
			throw Invalid();
		}

		internal static string DecodeName(string name)
		{
			StringBuilder stringBuilder = new StringBuilder();
			for (int i = 0; i < name.Length; i++)
			{
				if (name[i] == '#')
				{
					if (i + 2 >= name.Length || !byte.TryParse(name.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
					{
						throw Invalid();
					}
					stringBuilder.Append((char)result);
					i += 2;
				}
				else
				{
					stringBuilder.Append(name[i]);
				}
			}
			return stringBuilder.ToString();
		}

		private static string EncodeName(string name)
		{
			return string.Concat(name.Select((char c) => (c > ' ' && c < '\u007f' && !"()<>[]{}/%#".Contains(c)) ? c.ToString() : ("#" + ((byte)c).ToString("X2", CultureInfo.InvariantCulture))));
		}

		internal static string Serialize(Dictionary<string, string> value)
		{
			return "<<\n" + string.Join("\n", value.Select((KeyValuePair<string, string> p) => "/" + EncodeName(p.Key) + " " + p.Value)) + "\n>>";
		}

		internal byte[] Append(SortedDictionary<int, Dictionary<string, string>> changes,
			IReadOnlyDictionary<int, byte[]>? newStreams = null, Stream? destination = null, bool suffixOnly = false)
		{
			MemoryStream output = new MemoryStream();
			try
			{
				// Accumulate only the incremental section. Offsets still refer to the whole file.
				output.WriteByte(10);
				SortedDictionary<int, long> sortedDictionary = new SortedDictionary<int, long>();
				int key;
				foreach (KeyValuePair<int, Dictionary<string, string>> change in changes)
				{
					change.Deconstruct(out key, out var value);
					int num = key;
					Dictionary<string, string> value2 = value;
					sortedDictionary[num] = (long)_bytes.Length + output.Position;
					Write(FormattableString.Invariant($"{num} {Generation(num)} obj\n{Serialize(value2)}\n"));
					if (newStreams != null && newStreams.TryGetValue(num, out var data))
					{
						if (num < _size || value2["Length"] != data.Length.ToString(CultureInfo.InvariantCulture)) throw Invalid();
						Write("stream\n");
						output.Write(data);
						Write("\nendstream\n");
					}
					Write("endobj\n");
				}
				long position = (long)_bytes.Length + output.Position;
				Write("xref\n");
				foreach (KeyValuePair<int, long> item in sortedDictionary)
				{
					item.Deconstruct(out key, out var value3);
					int num2 = key;
					long value4 = value3;
					Write(FormattableString.Invariant($"{num2} 1\n{value4:0000000000} {Generation(num2):00000} n \n"));
				}
				Dictionary<string, string> value5 = new Dictionary<string, string>(_trailer)
				{
					["Prev"] = _xref.ToString(CultureInfo.InvariantCulture),
					["Size"] = Math.Max(_size, checked(changes.Keys.LastOrDefault() + 1)).ToString(CultureInfo.InvariantCulture)
				};
				Write(FormattableString.Invariant($"trailer\n{Serialize(value5)}\nstartxref\n{position}\n%%EOF\n"));
				if (suffixOnly) return output.ToArray();
				if (destination != null)
				{
					_bytes.WriteTo(destination);
					output.WriteTo(destination);
					return Array.Empty<byte>();
				}
				byte[] result = GC.AllocateUninitializedArray<byte>(checked(_bytes.Length + (int)output.Length));
				_bytes.Span.CopyTo(result);
				output.GetBuffer().AsSpan(0, (int)output.Length).CopyTo(result.AsSpan(_bytes.Length));
				return result;
			}
			finally
			{
				if (output != null)
				{
					((IDisposable)output).Dispose();
				}
			}
			int Generation(int number) => number >= _size ? 0 : _offsets[number].Generation;

			void Write(string s)
			{
				output.Write(Encoding.Latin1.GetBytes(s));
			}
		}

		private void Skip(ref int position)
		{
			ValueReader valueReader = new ValueReader(_text)
			{
				Position = position
			};
			valueReader.Skip();
			position = valueReader.Position;
		}

		private string Token(ref int position)
		{
			Skip(ref position);
			int num = position;
			while (position < _text.Length && !ValueReader.Delimiter(_text[position]))
			{
				position++;
			}
			if (num == position)
			{
				throw Invalid();
			}
			var text = _text;
			int num2 = num;
			return text.Substring(num2, position - num2);
		}

		private string ReadValue(ref int position, int depth)
		{
			ValueReader valueReader = new ValueReader(_text)
			{
				Position = position
			};
			string result = valueReader.Read(depth);
			position = valueReader.Position;
			return result;
		}
	}

	// A Latin-1 token has one character per input byte. Keep offsets in bytes
	// and decode only requested structure values, never the whole PDF.
	internal readonly struct StructureText
	{
		private readonly PdfBytes _source;
		private readonly string? _value;
		internal StructureText(PdfBytes source) => _source = source;
		internal StructureText(string value) => _value = value;
		internal int Length => _value?.Length ?? _source.Length;
		internal char this[int index] => _value != null ? _value[index] : (char)_source[index];
		internal string Substring(int index, int length) => _value != null
			? _value.Substring(index, length) : Encoding.Latin1.GetString(_source.Span.Slice(index, length));
		internal bool IsInteger(int start, int length) => _value != null
			? int.TryParse(_value.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture, out _)
			: int.TryParse(_source.Span.Slice(start, length), NumberStyles.None, CultureInfo.InvariantCulture, out _);
	}

	internal sealed class ValueReader(StructureText text)
	{
		internal ValueReader(string value) : this(new StructureText(value)) { }
		internal int Position;

		internal static bool Delimiter(char c)
		{
			switch (c)
			{
			case '\0':
			case '\t':
			case '\n':
			case '\f':
			case '\r':
			case ' ':
			case '%':
			case '(':
			case ')':
			case '/':
			case '<':
			case '>':
			case '[':
			case ']':
			case '{':
			case '}':
				return true;
			default:
				return false;
			}
		}

		internal void Skip()
		{
			while (Position < text.Length)
			{
				char c = text[Position];
				bool flag;
				switch (c)
				{
				case '\0':
				case '\t':
				case '\n':
				case '\f':
				case '\r':
				case ' ':
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					Position++;
					continue;
				}
				if (c != '%')
				{
					break;
				}
				while (true)
				{
					flag = Position < text.Length;
					if (flag)
					{
						char c2 = text[Position];
						bool flag2 = ((c2 == '\n' || c2 == '\r'));
						flag = !flag2;
					}
					if (!flag)
					{
						break;
					}
					Position++;
				}
			}
		}

		internal string Read(int depth)
		{
			if (depth > 128)
			{
				throw Invalid();
			}
			Skip();
			int position = Position;
			if (Position >= text.Length)
			{
				throw Invalid();
			}
			var text2 = text;
			int result = Position++;
			char c = text2[result];
			if (c == '(')
			{
				int num = 1;
				while (Position < text.Length && num > 0)
				{
					switch (text[Position++])
					{
					case '\\':
						if (Position < text.Length)
						{
							Position++;
						}
						break;
					case '(':
						num++;
						break;
					case ')':
						num--;
						break;
					}
				}
				if (num != 0)
				{
					throw Invalid();
				}
			}
			else if (c == '<' && Position < text.Length && text[Position] == '<')
			{
				Position++;
				while (true)
				{
					Skip();
					if (Position + 1 >= text.Length)
					{
						throw Invalid();
					}
					if (text[Position] == '>' && text[Position + 1] == '>')
					{
						break;
					}
					Read(depth + 1);
				}
				Position += 2;
			}
			else if (c == '<')
			{
				while (Position < text.Length && text[Position] != '>')
				{
					Position++;
				}
				if (Position >= text.Length)
				{
					throw Invalid();
				}
				Position++;
			}
			else if (c == '[')
			{
				while (true)
				{
					Skip();
					if (Position >= text.Length)
					{
						throw Invalid();
					}
					if (text[Position] == ']')
					{
						break;
					}
					Read(depth + 1);
				}
				Position++;
			}
			else if (c == '/')
			{
				while (Position < text.Length && !Delimiter(text[Position]))
				{
					Position++;
				}
			}
			else
			{
				if (Delimiter(c))
				{
					throw Invalid();
				}
				while (Position < text.Length && !Delimiter(text[Position]))
				{
					Position++;
				}
				if (text.IsInteger(position, Position - position))
				{
					int position2 = Position;
					Skip();
					int position3 = Position;
					while (Position < text.Length && !Delimiter(text[Position]))
					{
						Position++;
					}
					if (text.IsInteger(position3, Position - position3))
					{
						Skip();
						if (Position < text.Length && text[Position] == 'R' && (Position + 1 == text.Length || Delimiter(text[Position + 1])))
						{
							Position++;
						}
						else
						{
							Position = position2;
						}
					}
					else
					{
						Position = position2;
					}
				}
			}
			var text3 = text;
			result = position;
			return text3.Substring(result, Position - result);
		}
	}

	private static readonly string[] InheritedKeys = new string[4] { "Resources", "MediaBox", "CropBox", "Rotate" };

	private const int MaxSnapshotBytes = 536870912;

	private const int MaxObjects = 250000;

	private const int MaxCanonicalCharacters = 67108864;

	private const int MaxTokens = 6000000;

	public static byte[] Materialize(byte[] snapshot, int expectedPageCount)
	{
		return Prepare(snapshot, expectedPageCount).Pdf;
	}

	internal static byte[] AdoptImportedPages(byte[] snapshot, int originalPageCount, int[] targets)
	{
		SnapshotReader reader = new SnapshotReader(snapshot);
		var pages = reader.PageSequence(checked(originalPageCount + targets.Length), CancellationToken.None)
			.Select(page => new SnapshotReader.Ref(page.Number, page.Generation)).ToArray();
		Dictionary<SnapshotReader.Ref, SnapshotReader.Ref> redirects = new();
		for (int i = 0; i < targets.Length; i++)
		{
			redirects.Add(pages[originalPageCount + i], pages[targets[i]]);
		}
		SortedDictionary<int, Dictionary<string, string>> changes = new();
		foreach (var (imported, original) in redirects)
		{
			Dictionary<string, string> incoming = reader.Dictionary(imported);
			Dictionary<string, string> current = reader.Dictionary(original);
			foreach (string key in ReplacementPageKeys)
			{
				if (incoming.TryGetValue(key, out string? value))
				{
					current[key] = value;
				}
				else
				{
					current.Remove(key);
				}
			}
			// The importer makes inherited source attributes explicit. The
			// destination's parent must not supply missing crop or rotation.
			current["MediaBox"] = incoming.GetValueOrDefault("MediaBox") ?? throw Invalid();
			current.TryAdd("CropBox", current["MediaBox"]);
			current.TryAdd("Rotate", "0");
			current.TryAdd("Resources", "<< >>");

			if (incoming.TryGetValue("Annots", out string? newAnnots) && reader.Resolve(newAnnots) != "null")
			{
				List<string> annotations = current.TryGetValue("Annots", out string? existing) && reader.Resolve(existing) != "null"
					? reader.ArrayItems(existing).ToList() : new List<string>();
				foreach (string importedAnnotation in reader.ArrayItems(newAnnots))
				{
					annotations.Add(reader.AdoptAnnotation(importedAnnotation, original, redirects, changes));
				}
				current["Annots"] = "[" + string.Join(" ", annotations) + "]";
			}
			changes.Add(original.Number, current);
		}
		return reader.Append(changes);
	}

	internal static byte[] ChangeLinkEntry(byte[] snapshot, int pageCount, int page, int? index,
		PdfiumNative.FS_RECTF? rectangle, PdfLinkTarget? target, bool delete)
	{
		var reader = new SnapshotReader(snapshot);
		var pages = reader.PageSequence(pageCount, CancellationToken.None)
			.Select(item => new SnapshotReader.Ref(item.Number, item.Generation)).ToArray();
		var pageRef = pages[page];
		Dictionary<string, string> pageDictionary = reader.Dictionary(pageRef);
		var entries = ReadLinkPageEntries(reader, pageDictionary);
		var changes = new SortedDictionary<int, Dictionary<string, string>>();
		SnapshotReader.Ref? existingRef = null;
		Dictionary<string, string> link;
		if (index is int i)
		{
			if (i < 0 || i >= entries.Count)
			{
				throw Invalid();
			}
			link = SnapshotReader.ParseDictionary(reader.Resolve(entries[i]));
			if (reader.Resolve(link.GetValueOrDefault("Subtype") ?? "") != "/Link")
			{
				throw Invalid();
			}
			if (reader.TryReference(entries[i], out var reference))
			{
				existingRef = reference;
			}
		}
		else
		{
			link = new Dictionary<string, string>
			{
				["Type"] = "/Annot",
				["Subtype"] = "/Link",
				["P"] = SnapshotReader.FormatReference(pageRef),
				["Border"] = "[0 0 0]",
				["H"] = "/I"
			};
		}

		if (delete)
		{
			entries.RemoveAt(index!.Value);
		}
		else
		{
			if (rectangle is { } rect)
			{
				link["Rect"] = FormattableString.Invariant($"[{rect.left:0.########} {rect.bottom:0.########} {rect.right:0.########} {rect.top:0.########}]");
				link.Remove("QuadPoints");
			}
			if (target is { Kind: PdfLinkKind.Page })
			{
				link.Remove("A");
				link["Dest"] = "[" + SnapshotReader.FormatReference(pages[target.Page]) + " /Fit]";
			}
			else if (target is { Kind: PdfLinkKind.Uri })
			{
				link.Remove("Dest");
				link["A"] = "<< /S /URI /URI <" + Convert.ToHexString(Encoding.UTF8.GetBytes(target.Address!)) + "> >>";
			}

			if (existingRef is { } existing)
			{
				changes.Add(existing.Number, link);
				return reader.Append(changes);
			}

			var added = new SnapshotReader.Ref(reader.NextObjectNumber, 0);
			changes.Add(added.Number, link);
			if (index.HasValue)
			{
				entries[index.Value] = SnapshotReader.FormatReference(added);
			}
			else
			{
				entries.Add(SnapshotReader.FormatReference(added));
			}
		}

		SetLinkPageEntries(pageDictionary, entries);
		changes.Add(pageRef.Number, pageDictionary);
		return reader.Append(changes);
	}

	internal static byte[] DeleteLinkEntries(byte[] snapshot, int pageCount, IReadOnlyDictionary<int, int[]> byPage)
	{
		var reader = new SnapshotReader(snapshot);
		var pages = reader.PageSequence(pageCount, CancellationToken.None)
			.Select(item => new SnapshotReader.Ref(item.Number, item.Generation)).ToArray();
		var changes = new SortedDictionary<int, Dictionary<string, string>>();
		foreach (var (page, indices) in byPage)
		{
			var pageRef = pages[page];
			var pageDictionary = reader.Dictionary(pageRef);
			var entries = ReadLinkPageEntries(reader, pageDictionary);
			foreach (int index in indices)
			{
				if (index < 0 || index >= entries.Count ||
					reader.Resolve(SnapshotReader.ParseDictionary(reader.Resolve(entries[index])).GetValueOrDefault("Subtype") ?? "") != "/Link")
				{
					throw Invalid();
				}
			}
			// The indices belong to the original /Annots array.
			foreach (int index in indices)
			{
				entries.RemoveAt(index);
			}
			SetLinkPageEntries(pageDictionary, entries);
			changes.Add(pageRef.Number, pageDictionary);
		}
		return reader.Append(changes);
	}

	private static List<string> ReadLinkPageEntries(SnapshotReader reader, Dictionary<string, string> page) =>
		page.TryGetValue("Annots", out string? annotations) && reader.Resolve(annotations) != "null"
			? reader.ArrayItems(annotations).ToList() : new List<string>();

	private static void SetLinkPageEntries(Dictionary<string, string> page, List<string> entries)
	{
		if (entries.Count == 0)
		{
			page.Remove("Annots");
		}
		else
		{
			page["Annots"] = "[" + string.Join(" ", entries) + "]";
		}
	}

	private static readonly string[] ReplacementPageKeys =
	{
		"Contents", "Resources", "MediaBox", "CropBox", "Rotate", "BleedBox", "TrimBox", "ArtBox", "Group", "UserUnit"
	};


	internal static PreparedSnapshot Prepare(byte[] snapshot, int expectedPageCount, CancellationToken cancel = default(CancellationToken), bool privateInput = false)
	{
		ArgumentNullException.ThrowIfNull(snapshot, "snapshot");
		var (reader, changes, proof) = Inspect(snapshot, expectedPageCount, cancel);
		return new PreparedSnapshot(changes.Count == 0 ? (privateInput ? snapshot : (byte[])snapshot.Clone()) : reader.Append(changes), proof);
	}

	internal static byte[]? PrepareIncrement(PdfBytes snapshot, int count, out StructureProof proof)
	{
		var plan = Inspect(snapshot, count, default);
		proof = plan.Proof;
		return plan.Changes.Count == 0 ? null : plan.Reader.Append(plan.Changes, suffixOnly: true);
	}

	internal static PdfEditSnapshot PrepareMove(PdfEditSnapshot input, int count, out StructureProof proof)
	{
		using var lease = input.Retain();
		var plan = Inspect(lease.Bytes, count, default);
		proof = plan.Proof;
		if (plan.Changes.Count == 0) return new PdfEditSnapshot(input.Retain());
		if (!input.IsMapped) return new PdfEditSnapshot(new PdfInput(plan.Reader.Append(plan.Changes)));
		return new PdfEditSnapshot(PdfInput.Edited(output => plan.Reader.Append(plan.Changes, destination: output), null, 0, expected: (ulong)input.Length));
	}

	private static (SnapshotReader Reader, SortedDictionary<int, Dictionary<string, string>> Changes, StructureProof Proof)
		Inspect(PdfBytes snapshot, int expectedPageCount, CancellationToken cancel)
	{
		if (expectedPageCount < 1)
		{
			throw new ArgumentOutOfRangeException("expectedPageCount");
		}
		SnapshotReader reader = new SnapshotReader(snapshot);
		Dictionary<string, string> dictionary = reader.Dictionary(reader.Root);
		SnapshotReader.Ref node = reader.Reference(dictionary.GetValueOrDefault("Pages") ?? throw Invalid());
		HashSet<int> visited = new HashSet<int>();
		SortedDictionary<int, Dictionary<string, string>> changes = new SortedDictionary<int, Dictionary<string, string>>();
		List<(int Number, int Generation)> pageReferences = new List<(int, int)>();
		HashSet<int> treeObjects = new HashSet<int>();
		int pages = 0;
		if (Visit(node, new Dictionary<string, string>(), 0) != expectedPageCount || pages != expectedPageCount)
		{
			throw Invalid();
		}
		HashSet<int> pageObjects = pageReferences.Select(((int Number, int Generation) p) => p.Number).ToHashSet();
		HashSet<int> hashSet = new HashSet<int>();
		HashSet<int> hashSet2 = new HashSet<int>();
		Dictionary<int, byte[]> objects = reader.Fingerprints(changes, pageObjects, treeObjects, cancel, hashSet, hashSet2);
		return (reader, changes, new StructureProof(objects, pageReferences.ToArray(), pageObjects, treeObjects, hashSet, hashSet2, reader.SemanticTrailerFingerprint()));
		int Visit(SnapshotReader.Ref reference, Dictionary<string, string> inherited, int depth)
		{
			cancel.ThrowIfCancellationRequested();
			if (depth > 128 || !visited.Add(reference.Number) || visited.Count > (long)expectedPageCount * 3L + 256)
			{
				throw Invalid();
			}
			Dictionary<string, string> dictionary2 = reader.Dictionary(reference);
			Dictionary<string, string> dictionary3 = new Dictionary<string, string>(inherited);
			string[] inheritedKeys = InheritedKeys;
			foreach (string key in inheritedKeys)
			{
				if (dictionary2.TryGetValue(key, out var value) && reader.Resolve(value) != "null")
				{
					dictionary3[key] = value;
				}
			}
			string text = reader.Resolve(dictionary2.GetValueOrDefault("Type") ?? "");
			if (text == "/Page")
			{
				pages++;
				pageReferences.Add((reference.Number, reference.Generation));
				if (pages > expectedPageCount || !dictionary3.ContainsKey("MediaBox"))
				{
					throw Invalid();
				}
				dictionary3.TryAdd("CropBox", dictionary3["MediaBox"]);
				dictionary3.TryAdd("Rotate", "0");
				dictionary3.TryAdd("Resources", "<< >>");
				bool flag = false;
				foreach (var (key2, value2) in dictionary3)
				{
					if (!dictionary2.TryGetValue(key2, out var value3) || reader.Resolve(value3) == "null")
					{
						dictionary2[key2] = value2;
						flag = true;
					}
				}
				if (flag)
				{
					changes.Add(reference.Number, dictionary2);
				}
				return 1;
			}
			if (text != "/Pages")
			{
				throw Invalid();
			}
			treeObjects.Add(reference.Number);
			int num = 0;
			foreach (SnapshotReader.Ref item in reader.References(dictionary2.GetValueOrDefault("Kids") ?? throw Invalid()))
			{
				num = checked(num + Visit(item, dictionary3, depth + 1));
			}
			if (!int.TryParse(reader.Resolve(dictionary2.GetValueOrDefault("Count") ?? ""), NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result != num)
			{
				throw Invalid();
			}
			return num;
		}
	}

	internal static int VerifyReordered(StructureProof proof, PdfBytes snapshot, int[] order, CancellationToken cancel = default(CancellationToken))
	{
		SnapshotReader snapshotReader = new SnapshotReader(snapshot);
		Dictionary<int, byte[]> actual = snapshotReader.Fingerprints(new SortedDictionary<int, Dictionary<string, string>>(), proof.PageObjects, proof.TreeObjects, cancel);
		if (!((ReadOnlySpan<byte>)snapshotReader.SemanticTrailerFingerprint().AsSpan()).SequenceEqual((ReadOnlySpan<byte>)proof.SemanticTrailer))
		{
			throw Integrity();
		}
		if (actual.Keys.Any((int number) => !proof.Objects.ContainsKey(number)) || proof.Objects.Any((KeyValuePair<int, byte[]> p) => (!actual.TryGetValue(p.Key, out byte[] value)) ? (!proof.UnreferencedEmptyDictionaries.Contains(p.Key) && !proof.UnreferencedOutlineTypeShells.Contains(p.Key)) : (!((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)p.Value))))
		{
			throw Integrity();
		}
		(int, int)[] array = snapshotReader.PageSequence(order.Length, cancel);
		for (int num = 0; num < order.Length; num++)
		{
			(int, int) tuple = array[num];
			(int, int) tuple2 = proof.Pages[order[num]];
			if (tuple.Item1 != tuple2.Item1 || tuple.Item2 != tuple2.Item2)
			{
				throw Integrity();
			}
		}
		return actual.Count;
	}

	private static IOException Invalid()
	{
		return new IOException("页面树或继承属性无法安全读取，未更改页面顺序。");
	}

	private static IOException Integrity()
	{
		return new IOException("页面对象完整性校验失败，原文档保留。");
	}
}
