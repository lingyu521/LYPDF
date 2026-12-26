using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Cad;

internal static partial class CadPdfPageUnits
{
	private sealed record Cache(int Revision, double[] Units, Dictionary<int, bool> Patterns, PdfRect?[] MediaBoxes);

	private sealed record Ref(int Number, int Generation);

	private sealed record Name(string Value);

	private sealed partial class Parser(PdfBytes bytes, bool inspectVectorPlot = false, bool packedGeometry = false)
	{
		private const int ProbeTokenLimit = 1_000_000;
		private const int ProbeTokenBytes = 64 * 1024;

		private readonly Dictionary<int, int> _offsets = new Dictionary<int, int>();

		private readonly Dictionary<Ref, object?> _objects = new Dictionary<Ref, object>();

		private readonly HashSet<int> _reading = new HashSet<int>();

		private readonly List<object?> _pageResources = new List<object>();

		private readonly List<object?> _pageContents = new List<object>();

		private readonly Dictionary<object, (int Offset, int Length)> _streams = new Dictionary<object, (int, int)>(ReferenceEqualityComparer.Instance);

		private int _pos;

		private Ref? _root;

		private int _probeTokensRemaining = ProbeTokenLimit;

		public List<PdfRect?> MediaBoxes { get; } = new List<PdfRect?>();

		public double[] ReadPages()
		{
			string text = Encoding.ASCII.GetString(bytes.Span[Math.Max(0, bytes.Length - 4096)..]);
			int num = text.LastIndexOf("startxref", StringComparison.Ordinal);
			if (num < 0)
			{
				throw new IOException("CAD page-unit inspection requires a valid PDF cross-reference table.");
			}
			string text2 = text.Substring(num + 9).TrimStart();
			int i;
			for (i = 0; i < text2.Length && char.IsAsciiDigit(text2[i]); i++)
			{
			}
			if (!int.TryParse(text2.Substring(0, i), out var result))
			{
				throw new IOException("Invalid PDF cross-reference offset.");
			}
			ReadXref(result, new HashSet<int>());
			Dictionary<string, object> d = Dict(Resolve(_root));
			List<double> list = new List<double>();
			Walk(Get(d, "Pages"), list, new HashSet<int>(), 0, null, null);
			return list.ToArray();
		}

		public VectorPlotDpi.Page? ReadPlotPage(int page, double userUnit)
		{
			if (MediaBoxes[page] is not PdfRect paper)
				return null;
			object? contents = Resolve(_pageContents[page]);
			if (contents is List<object> { Count: > 0 } streams)
				contents = Resolve(streams[0]);
			if (contents is not Dictionary<string, object?> stream || !_streams.TryGetValue(stream, out var slice))
				return null;
			object? filter = Resolve(Get(stream, "Filter"));
			if (filter is List<object> { Count: 1 } filters)
				filter = Resolve(filters[0]);
			if (filter != null && filter is not Name { Value: "FlateDecode" or "Fl" })
				return null;
			object? parameters = Resolve(Get(stream, "DecodeParms"));
			if (parameters is List<object> { Count: 1 } parameterList)
				parameters = Resolve(parameterList[0]);
			// FlateDecode omits the predictor or uses 1 when the decompressed bytes are the original operators.
			if (parameters != null && (parameters is not Dictionary<string, object?> dictionary ||
				Resolve(Get(dictionary, "Predictor")) is not (null or 1.0)))
				return null;
			return new VectorPlotDpi.Page(slice.Offset, slice.Length, filter != null, paper, userUnit);
		}

		public bool PageHasPatternResources(int page)
		{
			if (page < 0 || page >= _pageResources.Count)
			{
				throw new ArgumentOutOfRangeException("page");
			}
			if (!HasPatternResources(_pageResources[page], new HashSet<object>(ReferenceEqualityComparer.Instance), 0))
			{
				return false;
			}
			long budget = 67108864L;
			return ContentUsesPattern(_pageContents[page], _pageResources[page], new HashSet<object>(ReferenceEqualityComparer.Instance), 0, ref budget);
		}

		private bool ContentUsesPattern(object? contents, object? resourceValue, HashSet<object> active, int depth, ref long budget)
		{
			if (depth > 64)
			{
				throw new IOException("CAD PDF content inspection exceeds its nesting safety budget.");
			}
			if (resourceValue == null || contents == null)
			{
				return false;
			}
			Dictionary<string, object> dictionary = Dict(Resolve(resourceValue));
			bool flag;
			using (MemoryStream memoryStream = new MemoryStream())
			{
				object obj = Resolve(contents);
				List<object> list2;
				if (!(obj is List<object> list))
				{
					list2 = [obj];
				}
				else
				{
					list2 = list;
				}
				foreach (object item in list2)
				{
					Dictionary<string, object> stream = Dict(Resolve(item));
					byte[] array = DecodeContent(stream);
					budget -= array.Length;
					if (budget < 0 || memoryStream.Length + array.Length > 16777216)
					{
						throw new IOException("CAD PDF decoded content exceeds its safety budget.");
					}
					memoryStream.Write(array);
					memoryStream.WriteByte(10);
				}
				Parser parser = new Parser(memoryStream.ToArray());
				List<string> list3 = new List<string>();
				while (true)
				{
					string text = parser.Token();
					if (text.Length != 0)
					{
						if (text.StartsWith('/'))
						{
							list3.Add(text.Substring(1));
							if (list3.Count > 100000)
							{
								throw new IOException("CAD PDF content operands exceed their safety budget.");
							}
							continue;
						}
						flag = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var _);
						if (!flag)
						{
							bool flag2 = ((text == "(string)" || text == "<string>"));
							flag = flag2;
						}
						if (flag)
						{
							continue;
						}
						flag = ((text == "scn" || text == "SCN"));
						if (flag && list3.Count > 0 && Resolve(Get(dictionary, "Pattern")) is Dictionary<string, object> dictionary2)
						{
							if (dictionary2.ContainsKey(list3[list3.Count - 1]))
							{
								flag = true;
								break;
							}
						}
						if (text == "Do" && list3.Count > 0 && Resolve(Get(dictionary, "XObject")) is Dictionary<string, object> dictionary3)
						{
							if (dictionary3.TryGetValue(list3[list3.Count - 1], out var value))
							{
								Dictionary<string, object> dictionary4 = Dict(Resolve(value));
								if (Get(dictionary4, "Subtype") is Name { Value: "Form" })
								{
									if (!active.Add(dictionary4))
									{
										throw new IOException("Cyclic PDF Form content cannot be inspected for CAD export.");
									}
									try
									{
										if (ContentUsesPattern(dictionary4, Get(dictionary4, "Resources") ?? dictionary, active, depth + 1, ref budget))
										{
											flag = true;
											break;
										}
									}
									finally
									{
										active.Remove(dictionary4);
									}
								}
							}
						}
						if (text == "Tf" && list3.Count > 0 && Resolve(Get(dictionary, "Font")) is Dictionary<string, object> dictionary5)
						{
							if (dictionary5.TryGetValue(list3[list3.Count - 1], out var value2))
							{
								Dictionary<string, object> d = Dict(Resolve(value2));
								if (Get(d, "Subtype") is Name { Value: "Type3" } && HasPatternResources(Get(d, "Resources") ?? dictionary, new HashSet<object>(ReferenceEqualityComparer.Instance), 0))
								{
									flag = true;
									break;
								}
							}
						}
						if (text == "BI")
						{
							parser.SkipInlineImage();
						}
						list3.Clear();
						continue;
					}
					flag = false;
					break;
				}
			}
			return flag;
		}

		private byte[] DecodeContent(Dictionary<string, object?> stream)
		{
			if (!_streams.TryGetValue(stream, out (int, int) value))
			{
				throw new IOException("CAD PDF page/Form content is not a valid stream.");
			}
			if (value.Item2 > 16777216)
			{
				throw new IOException("CAD PDF encoded content exceeds its safety budget.");
			}
			byte[] array = bytes.Span.Slice(value.Item1, value.Item2).ToArray();
			object obj = Resolve(Get(stream, "Filter"));
			List<object> list2;
			if (obj is List<object> list)
			{
				list2 = list;
			}
			else
			{
				list2 = ((obj == null) ? new List<object>() : new List<object> { obj });
			}
			foreach (object item in list2)
			{
				if (Resolve(item) is not Name { Value: "FlateDecode" or "Fl" })
					throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
				using MemoryStream stream2 = new MemoryStream(array, writable: false);
				using ZLibStream zLibStream = new ZLibStream(stream2, CompressionMode.Decompress);
				using MemoryStream memoryStream = new MemoryStream();
				byte[] array2 = new byte[8192];
				int num;
				while ((num = zLibStream.Read(array2)) > 0)
				{
					if (memoryStream.Length + num > 16777216)
					{
						throw new IOException("CAD PDF decoded content exceeds its safety budget.");
					}
					memoryStream.Write(array2, 0, num);
				}
				array = memoryStream.ToArray();
			}
			object obj2 = Resolve(Get(stream, "DecodeParms"));
			if (obj2 != null && (!(obj2 is Dictionary<string, object> d) || (Resolve(Get(d, "Predictor")) is double num2 && num2 > 1.0)))
			{
				throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
			}
			return array;
		}

		private void SkipInlineImage()
		{
			Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
			while (true)
			{
				string text = Token();
				if (text == "ID")
				{
					break;
				}
				if (!text.StartsWith('/'))
				{
					throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
				}
				string text2 = Token();
				if (text2.Length == 0)
				{
					throw new IOException("Unterminated PDF inline image.");
				}
				values[text] = text2;
			}
			if (Item("/F", "/Filter") != null)
			{
				throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
			}
			bool flag = Item("/IM", "/ImageMask") == "true";
			int num;
			if (flag)
			{
				num = 1;
			}
			else
			{
				int num2;
				switch (Item("/CS", "/ColorSpace"))
				{
				case "/G":
				case "/DeviceGray":
					num2 = 1;
					break;
				case "/RGB":
				case "/DeviceRGB":
					num2 = 3;
					break;
				case "/CMYK":
				case "/DeviceCMYK":
					num2 = 4;
					break;
				default:
					num2 = 0;
					break;
				}
				num = num2;
			}
			int num3 = num;
			if (!int.TryParse(Item("/W", "/Width"), out var result) || !int.TryParse(Item("/H", "/Height"), out var result2) || result <= 0 || result2 <= 0 || num3 == 0)
			{
				throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
			}
			int result3 = 1;
			bool flag2 = !flag;
			if (flag2)
			{
				bool flag3 = !int.TryParse(Item("/BPC", "/BitsPerComponent"), out result3);
				if (!flag3)
				{
					bool flag4;
					switch (result3)
					{
					case 1:
					case 2:
					case 4:
					case 8:
					case 16:
						flag4 = true;
						break;
					default:
						flag4 = false;
						break;
					}
					flag3 = !flag4;
				}
				flag2 = flag3;
			}
			if (flag2)
			{
				throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
			}
			long num4 = ((long)result * (long)num3 * result3 + 7) / 8 * result2;
			if (_pos >= bytes.Length || !IsSpace(bytes[_pos]))
			{
				throw new IOException("Invalid PDF inline-image data boundary.");
			}
			if (bytes[_pos++] == 13 && _pos < bytes.Length && bytes[_pos] == 10)
			{
				_pos++;
			}
			if (num4 > bytes.Length - _pos)
			{
				throw new IOException("Truncated PDF inline image.");
			}
			_pos += checked((int)num4);
			if (Token() != "EI")
			{
				throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
			}
			string? Item(string a, string b)
			{
				return values.GetValueOrDefault(a) ?? values.GetValueOrDefault(b);
			}
		}

		private bool HasPatternResources(object? value, HashSet<object> visited, int depth)
		{
			if (depth > 64 || visited.Count > 20000)
			{
				throw new IOException("CAD PDF resource inspection exceeds its safety budget.");
			}
			if (value == null)
			{
				return false;
			}
			Dictionary<string, object> dictionary = Dict(Resolve(value));
			if (!visited.Add(dictionary))
			{
				return false;
			}
			if (Resolve(Get(dictionary, "Pattern")) is Dictionary<string, object> { Count: >0 })
			{
				return true;
			}
			if (Resolve(Get(dictionary, "XObject")) is Dictionary<string, object> dictionary3)
			{
				foreach (object value2 in dictionary3.Values)
				{
					Dictionary<string, object> d = Dict(Resolve(value2));
					if (Get(d, "Subtype") is Name { Value: "Form" } && HasPatternResources(Get(d, "Resources") ?? dictionary, visited, depth + 1))
					{
						return true;
					}
				}
			}
			if (Resolve(Get(dictionary, "Font")) is Dictionary<string, object> dictionary4)
			{
				foreach (object value3 in dictionary4.Values)
				{
					Dictionary<string, object> d2 = Dict(Resolve(value3));
					if (Get(d2, "Subtype") is Name { Value: "Type3" } && HasPatternResources(Get(d2, "Resources") ?? dictionary, visited, depth + 1))
					{
						return true;
					}
				}
			}
			return false;
		}

		private void ReadXref(int position, HashSet<int> visited)
		{
			if (!visited.Add(position) || visited.Count > 128)
			{
				throw new IOException("Cyclic PDF cross-reference chain.");
			}
			if ((uint)position >= (uint)bytes.Length)
				throw new IOException("PDF cross-reference offset is outside the file.");
			_pos = position;
			if (Token() != "xref")
			{
				if (packedGeometry && visited.Count == 1)
				{
					ReadPackedIndex(position);
					return;
				}
				throw new NotSupportedException("The PDF uses a compressed cross-reference table; create an unsigned PDF copy before CAD export.");
			}
			while (true)
			{
				string text = Token();
				if (text == "trailer")
				{
					break;
				}
				if (!int.TryParse(text, out var result) || !int.TryParse(Token(), out var result2) || result2 < 0 || result2 > 10000000)
				{
					throw new IOException("Invalid PDF cross-reference subsection.");
				}
				for (int i = 0; i < result2; i++)
				{
					string s = Token();
					Token();
					string text2 = Token();
					if (!_offsets.ContainsKey(result + i))
					{
						_offsets[result + i] = ((text2 == "n" && int.TryParse(s, out var result3)) ? result3 : (-1));
					}
				}
			}
			Dictionary<string, object> d = Dict(Value(0));
			if (inspectVectorPlot && (Get(d, "Encrypt") != null || Get(d, "XRefStm") != null))
				throw new NotSupportedException("Unsupported PDF cross-reference or encryption for vector DPI inspection.");
			_root ??= Get(d, "Root") as Ref;
			if (Get(d, "Prev") is double num)
			{
				ReadXref(checked((int)num), visited);
			}
		}

		private void Walk(object? node, List<double> result, HashSet<int> visited, int depth, object? inheritedResources, object? inheritedMedia)
		{
			if (depth > 128 || result.Count > 100000)
			{
				throw new IOException("PDF page tree exceeds CAD safety limits.");
			}
			if (node is Ref obj && !visited.Add(obj.Number))
			{
				throw new IOException("Cyclic or repeated PDF page-tree node.");
			}
			Dictionary<string, object> d = Dict(Resolve(node));
			object obj2 = Get(d, "Resources") ?? inheritedResources;
			object obj3 = Resolve(Get(d, "MediaBox")) ?? inheritedMedia;
			if (Get(d, "Type") is Name { Value: "Page" })
			{
				object obj4 = Resolve(Get(d, "UserUnit"));
				double num2;
				if (obj4 != null)
				{
					if (!(obj4 is double num))
					{
						throw new IOException("Invalid PDF /UserUnit.");
					}
					num2 = num;
				}
				else
				{
					num2 = 1.0;
				}
				double num3 = num2;
				if (!double.IsFinite(num3) || num3 <= 0.0 || num3 > 75000.0)
				{
					throw new IOException("PDF /UserUnit is outside the supported ISO range.");
				}
				PdfRect? item = null;
				if (obj3 is List<object> { Count: 4 } list)
				{
					object[] array = list.Select(Resolve).ToArray();
					if (array.All((object v) => v is double d2 && double.IsFinite(d2)))
					{
						double num4 = (double)array[0];
						double num5 = (double)array[1];
						double num6 = (double)array[2];
						double num7 = (double)array[3];
						double num8 = Math.Abs(num6 - num4);
						double num9 = Math.Abs(num7 - num5);
						if (num8 > 0.0 && num9 > 0.0 && double.IsFinite(num8) && double.IsFinite(num9))
						{
							item = new PdfRect(Math.Min(num4, num6), Math.Min(num5, num7), num8, num9);
						}
					}
				}
				MediaBoxes.Add(item);
				result.Add(num3);
				_pageResources.Add(obj2);
				_pageContents.Add(Get(d, "Contents"));
				return;
			}
			foreach (object item2 in (Resolve(Get(d, "Kids")) as List<object>) ?? throw new IOException("Invalid PDF page-tree children."))
			{
				Walk(item2, result, visited, depth + 1, obj2, obj3);
			}
		}

		private object? Resolve(object? value)
		{
			if (!(value is Ref obj))
			{
				return value;
			}
			if (_objects.TryGetValue(obj, out object value2))
			{
				return value2;
			}
			if (packedGeometry && _packed.TryGetValue(obj.Number, out var packed))
				return _objects[obj] = ReadPackedObject(obj, packed.Stream, packed.Slot);
			if (!_offsets.TryGetValue(obj.Number, out var value3) || value3 < 0 || value3 >= bytes.Length || !_reading.Add(obj.Number))
			{
				throw new IOException("Invalid PDF indirect reference.");
			}
			int pos = _pos;
			try
			{
				_pos = value3;
				if (Token() != obj.Number.ToString(CultureInfo.InvariantCulture))
				{
					throw new IOException("PDF object offset mismatch.");
				}
				string generation = Token();
				if (inspectVectorPlot && (!int.TryParse(generation, out int number) || number != obj.Generation))
					throw new IOException("PDF object generation mismatch.");
				if (Token() != "obj")
				{
					throw new IOException("Invalid PDF indirect object.");
				}
				object obj2 = Value(0);
				_objects.Add(obj, obj2);
				if (obj2 is Dictionary<string, object> dictionary && Token() == "stream")
				{
					if (_pos < bytes.Length)
					{
						byte b = bytes[_pos];
						if (b == 13 || b == 10)
						{
							if (bytes[_pos++] == 13 && _pos < bytes.Length && bytes[_pos] == 10)
							{
								_pos++;
							}
							int pos2 = _pos;
							if (packedGeometry && Get(dictionary, "Length") is not double)
								throw new IOException("The PDF index requires a direct stream length.");
							if (!(Resolve(Get(dictionary, "Length")) is double num) || !double.IsFinite(num) || num < 0.0 || num > (double)(bytes.Length - pos2) || num != Math.Floor(num))
							{
								throw new IOException("Invalid PDF stream length.");
							}
							_streams[dictionary] = (pos2, (int)num);
							return obj2;
						}
					}
					throw new IOException("Invalid PDF stream boundary.");
				}
				return obj2;
			}
			finally
			{
				_pos = pos;
				_reading.Remove(obj.Number);
			}
		}

		private object? Value(int depth)
		{
			if (depth > 128)
			{
				throw new IOException("PDF dictionary nesting exceeds CAD safety limits.");
			}
			string text = Token();
			if (text == "<<")
			{
				Dictionary<string, object> dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
				while (true)
				{
					string text2 = Token();
					if (text2 == ">>")
					{
						break;
					}
					if (!text2.StartsWith('/'))
					{
						throw new IOException("Invalid PDF dictionary key.");
					}
					dictionary[text2.Substring(1)] = Value(depth + 1);
					if (dictionary.Count > 100000)
					{
						throw new IOException("Oversized PDF dictionary.");
					}
				}
				return dictionary;
			}
			if (text == "[")
			{
				List<object> list = new List<object>();
				do
				{
					Skip();
					if (_pos >= bytes.Length)
					{
						throw new IOException("Unterminated PDF array.");
					}
					if (bytes[_pos] == 93)
					{
						_pos++;
						return list;
					}
					list.Add(Value(depth + 1));
				}
				while (list.Count <= 100000);
				throw new IOException("Oversized PDF array.");
			}
			if (text.StartsWith('/'))
			{
				return new Name(text.Substring(1));
			}
			if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
			{
				int pos = _pos;
				string s = Token();
				if (Token() == "R" && int.TryParse(text, out var result2) && int.TryParse(s, out var result3))
				{
					return new Ref(result2, result3);
				}
				_pos = pos;
				return result;
			}
			if (!(text == "null"))
			{
				return text;
			}
			return null;
		}

		private string Token()
		{
			if (inspectVectorPlot && --_probeTokensRemaining < 0)
				throw new IOException("PDF vector DPI inspection token limit exceeded.");
			Skip();
			if (_pos >= bytes.Length)
			{
				return "";
			}
			int pos = _pos;
			int limit = TokenBoundary();
			byte b = bytes[_pos++];
			if ((b == 60 || b == 62) && _pos < bytes.Length && bytes[_pos] == b)
			{
				_pos++;
				if (b != 60)
				{
					return ">>";
				}
				return "<<";
			}
			if ((b == 91 || b == 93))
			{
				char c = (char)b;
				return c.ToString();
			}
			if (b == 40)
			{
				int num = 1;
				while (_pos < limit && num > 0)
				{
					switch (bytes[_pos++])
					{
					case 92:
						if (_pos < limit)
						{
							_pos++;
						}
						break;
					case 40:
						num++;
						break;
					case 41:
						num--;
						break;
					}
				}
				if (num != 0)
				{
					throw new IOException("Unterminated PDF string.");
				}
				return "(string)";
			}
			if (b == 60)
			{
				while (_pos < limit && bytes[_pos++] != 62)
				{
				}
				CheckTokenBoundary(limit);
				return "<string>";
			}
			while (_pos < limit && !IsSpace(bytes[_pos]) && !IsDelimiter(bytes[_pos]))
			{
				_pos++;
			}
			CheckTokenBoundary(limit);
			string text = Encoding.ASCII.GetString(bytes.Span.Slice(pos, _pos - pos));
			if (b == 47 && text.Contains('#'))
			{
				text = Regex.Replace(text, "#([0-9A-Fa-f]{2})", (Match m) => ((char)Convert.ToByte(m.Groups[1].Value, 16)).ToString());
			}
			return text;
		}

		private void Skip()
		{
			int limit = TokenBoundary();
			while (_pos < limit)
			{
				if (IsSpace(bytes[_pos]))
				{
					_pos++;
					continue;
				}
				if (bytes[_pos] != 37)
				{
					break;
				}
				while (_pos < limit)
				{
					byte b = bytes[_pos];
					if (b == 13 || b == 10)
					{
						break;
					}
					_pos++;
				}
			}
			CheckTokenBoundary(limit);
		}

		private int TokenBoundary() => inspectVectorPlot ? (int)Math.Min(bytes.Length, (long)_pos + ProbeTokenBytes) : bytes.Length;

		private void CheckTokenBoundary(int limit)
		{
			if (_pos >= limit && limit < bytes.Length)
				throw new IOException("PDF vector DPI inspection encountered an oversized token.");
		}

		private static bool IsSpace(byte b)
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

		private static bool IsDelimiter(byte b)
		{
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
				return true;
			default:
				return false;
			}
		}

		private static Dictionary<string, object?> Dict(object? o)
		{
			return (o as Dictionary<string, object>) ?? throw new IOException("Expected PDF dictionary.");
		}

		private static object? Get(Dictionary<string, object?> d, string key)
		{
			return d.GetValueOrDefault(key);
		}
	}

	private static readonly ConditionalWeakTable<PdfDocument, Cache> Caches = new ConditionalWeakTable<PdfDocument, Cache>();

	// Bounded, read-only fast path for plain page trees. The document retains
	// only geometry, never the parser, decoded streams or native handles.
	internal sealed record PageTree(double[] Units, PdfRect?[] MediaBoxes);

	internal static PageTree? TryReadSourceGeometry(PdfBytes source, int count, bool packedGeometry = false)
	{
		try
		{
			var parser = new Parser(source, inspectVectorPlot: true, packedGeometry: packedGeometry);
			var units = parser.ReadPages();
			return units.Length == count ? new PageTree(units, parser.MediaBoxes.ToArray()) : null;
		}
		catch (Exception error) when (error is IOException or InvalidDataException or OverflowException or NotSupportedException or ArgumentException)
		{
			return null;
		}
	}

	public static double[] Read(PdfDocument document)
	{
		if (Caches.TryGetValue(document, out Cache value) && value.Revision == document.ContentVersion)
		{
			return value.Units;
		}
		using var input = SnapshotBytes(document);
		Parser parser = new Parser(input.Bytes);
		double[] array = parser.ReadPages();
		if (array.Length != document.PageCount)
		{
			throw new IOException("CAD page tree does not match the loaded document.");
		}
		Caches.Remove(document);
		Caches.Add(document, new Cache(document.ContentVersion, array, new Dictionary<int, bool>(), parser.MediaBoxes.ToArray()));
		return array;
	}

	private static Cache? Current(PdfDocument document) =>
		Caches.TryGetValue(document, out var cache) && cache.Revision == document.ContentVersion ? cache : null;

	internal static PdfRect? CachedMediaBox(PdfDocument document, int page) => Current(document)?.MediaBoxes[page];
	internal static double? CachedUnit(PdfDocument document, int page) => Current(document)?.Units[page];

	internal static PageTree ReadGeometry(PdfDocument document)
	{
		var units = Read(document);
		var cache = Current(document) ?? throw new IOException("PDF page tree changed during geometry inspection.");
		return new PageTree(units, cache.MediaBoxes);
	}

	internal static PdfRect? ReadMediaBox(PdfDocument document, int page)
	{
		Read(document);
		return CachedMediaBox(document, page);
	}

	public static double[] ReadForExport(PdfDocument document, IReadOnlyList<int> selected)
	{
		Cache metadata = ReadExportMetadata(document, selected);
		if (selected.Any((int p) => metadata.Patterns[p]))
		{
			throw new NotSupportedException("CAD_PATTERN_COLOR_NOT_SUPPORTED");
		}
		return metadata.Units;
	}

	internal static int[] InspectPatternPages(PdfDocument document, IReadOnlyList<int> selected)
	{
		Cache metadata = ReadExportMetadata(document, selected);
		return selected.Where((int p) => metadata.Patterns[p]).ToArray();
	}

	private static Cache ReadExportMetadata(PdfDocument document, IReadOnlyList<int> selected)
	{
		if (Caches.TryGetValue(document, out Cache cached) && cached.Revision == document.ContentVersion)
		{
			if (selected.All((int p) => cached.Patterns.ContainsKey(p)))
			{
				return cached;
			}
		}
		else
		{
			cached = null;
		}
		using var input = SnapshotBytes(document);
		Parser parser = new Parser(input.Bytes);
		double[] array = parser.ReadPages();
		if (array.Length != document.PageCount)
		{
			throw new IOException("CAD page tree does not match the loaded document.");
		}
		Dictionary<int, bool> dictionary = (((object)cached == null) ? new Dictionary<int, bool>() : new Dictionary<int, bool>(cached.Patterns));
		foreach (int item in selected)
		{
			dictionary[item] = parser.PageHasPatternResources(item);
		}
		Cache cache = new Cache(document.ContentVersion, array, dictionary, parser.MediaBoxes.ToArray());
		Caches.Remove(document);
		Caches.Add(document, cache);
		return cache;
	}

	private static PdfInput SnapshotBytes(PdfDocument document)
	{
		if (document.HasSignatures) return document.LeaseInput();
		if (document.UsesMappedInput && document.AllowsEditRecovery)
			return PdfInput.GeometrySnapshot(document.DocPtr);
		return new PdfInput(document.SerializeSnapshot("CAD page inspection could not create a read-only snapshot."));
	}

	internal static double[] Parse(byte[] bytes, int expectedPages)
	{
		double[] array = new Parser(bytes).ReadPages();
		if (array.Length != expectedPages)
		{
			throw new IOException("CAD page tree does not match the loaded document.");
		}
		return array;
	}

	internal static VectorPlotDpi.Page?[]? ReadVectorPlotPages(PdfBytes source, int expectedPages)
	{
		try
		{
			var parser = new Parser(source, inspectVectorPlot: true);
			double[] units = parser.ReadPages();
			if (units.Length != expectedPages)
				return null;
			var pages = new VectorPlotDpi.Page?[units.Length];
			for (int page = 0; page < pages.Length; page++)
			{
				try { pages[page] = parser.ReadPlotPage(page, units[page]); }
				catch (IOException) { }
				catch (OverflowException) { }
			}
			return pages;
		}
		catch (Exception error) when (error is IOException or OverflowException or NotSupportedException)
		{
			return null;
		}
	}
}
