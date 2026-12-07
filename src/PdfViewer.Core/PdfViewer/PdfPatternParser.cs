using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PdfViewer.Annotations;

namespace PdfViewer;

public static class PdfPatternParser
{
	private struct LSeg
	{
		public float X1;

		public float Y1;

		public float X2;

		public float Y2;
	}

	private struct CSeg
	{
		public float X0;

		public float Y0;

		public float C1x;

		public float C1y;

		public float C2x;

		public float C2y;

		public float X3;

		public float Y3;
	}

	private struct RSeg
	{
		public float X;

		public float Y;

		public float W;

		public float H;
	}

	private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

	public static Dictionary<string, HatchPattern> Parse(byte[] pdf)
	{
		Dictionary<string, HatchPattern> dictionary = new Dictionary<string, HatchPattern>();
		if (pdf == null || pdf.Length == 0)
		{
			return dictionary;
		}
		try
		{
			Dictionary<int, string> dictionary2 = ScanObjects(pdf);
			if (dictionary2.Count == 0)
			{
				return dictionary;
			}
			Dictionary<int, HatchPattern> dictionary3 = new Dictionary<int, HatchPattern>();
			foreach (KeyValuePair<int, string> item in dictionary2)
			{
				if (item.Value.IndexOf("/PatternType", StringComparison.Ordinal) >= 0)
				{
					HatchPattern hatchPattern = ParsePattern(item.Key, item.Value);
					if (hatchPattern != null)
					{
						dictionary3[item.Key] = hatchPattern;
					}
				}
			}
			if (dictionary3.Count == 0)
			{
				return dictionary;
			}
			Dictionary<string, int> dictionary4 = new Dictionary<string, int>();
			foreach (KeyValuePair<int, string> item2 in dictionary2)
			{
				string value = item2.Value;
				if (value.IndexOf("/Subtype", StringComparison.Ordinal) < 0 || value.IndexOf("/AP", StringComparison.Ordinal) < 0)
				{
					continue;
				}
				string text = ReadNm(value);
				if (!string.IsNullOrEmpty(text))
				{
					Match match = Regex.Match(value, "/AP\\s*<<[^>]*?/N\\s+(\\d+)\\s+0\\s+R");
					if (match.Success)
					{
						dictionary4[text] = int.Parse(match.Groups[1].Value, Inv);
					}
				}
			}
			foreach (KeyValuePair<string, int> item3 in dictionary4)
			{
				int num = FindPattern(dictionary2, item3.Value, new HashSet<int>());
				if (num >= 0 && dictionary3.TryGetValue(num, out var value2))
				{
					dictionary[item3.Key] = value2;
				}
			}
		}
		catch
		{
		}
		return dictionary;
	}

	private static Dictionary<int, string> ScanObjects(byte[] pdf)
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		string text = Encoding.Latin1.GetString(pdf);
		foreach (Match item in new Regex("(\\d+)\\s+0\\s+obj").Matches(text))
		{
			int key = int.Parse(item.Groups[1].Value, Inv);
			int num = item.Index + item.Length;
			int num2 = text.IndexOf("endobj", num, StringComparison.Ordinal);
			if (num2 < 0)
			{
				num2 = Math.Min(text.Length, num + 30000);
			}
			dictionary[key] = text.Substring(num, num2 - num);
		}
		return dictionary;
	}

	private static HatchPattern? ParsePattern(int objNum, string seg)
	{
		float[] array = ReadArray(seg, "BBox");
		float[] array2 = ReadArray(seg, "Matrix");
		float num = ReadFloat(seg, "XStep", (array != null && array.Length >= 3) ? array[2] : 1f);
		float num2 = ReadFloat(seg, "YStep", (array != null && array.Length >= 4) ? array[3] : 1f);
		if (num <= 0.01f)
		{
			num = ((array != null && array.Length >= 3) ? array[2] : 1f);
		}
		if (num2 <= 0.01f)
		{
			num2 = ((array != null && array.Length >= 4) ? array[3] : 1f);
		}
		float num3 = 1f;
		if (array2 != null && array2.Length >= 6 && (double)Math.Abs(array2[1]) < 1E-06 && (double)Math.Abs(array2[2]) < 1E-06 && (double)Math.Abs(array2[0] - array2[3]) < 1E-06 && (double)Math.Abs(array2[4]) < 1E-06 && (double)Math.Abs(array2[5]) < 1E-06 && (double)Math.Abs(array2[0]) > 1E-06)
		{
			num3 = array2[0];
		}
		string text = ReadStream(seg);
		if (text == null)
		{
			return null;
		}
		var (num4, num5, list) = ParseCell(text, num, num2);
		if (list.Count == 0 && !num4.HasValue)
		{
			return null;
		}
		if ((double)Math.Abs(num3 - 1f) > 1E-06)
		{
			foreach (HatchElement item in list)
			{
				ScaleElement(item, num3);
			}
		}
		HatchPattern hatchPattern = new HatchPattern
		{
			Id = "Ext" + objNum.ToString(Inv),
			Name = "外部图案",
			TileW = num * num3,
			TileH = num2 * num3,
			Elements = list
		};
		if (num4.HasValue)
		{
			hatchPattern.BackgroundArgb = num4.Value;
		}
		if (num5.HasValue)
		{
			hatchPattern.ForegroundArgb = num5.Value;
		}
		return hatchPattern;
	}

	private static (uint? bg, uint? fg, List<HatchElement> els) ParseCell(string content, float tileW, float tileH)
	{
		List<object> list = Tokenize(content);
		List<float> list2 = new List<float>();
		uint? item = null;
		uint? num = null;
		List<HatchElement> els = new List<HatchElement>();
		uint? num2 = null;
		uint? num3 = null;
		float? curX = null;
		float? curY = null;
		float? startX = null;
		float? startY = null;
		List<object> segs = new List<object>();
		bool closed = false;
		for (int i = 0; i < list.Count; i++)
		{
			object obj = list[i];
			if (obj is float item2)
			{
				list2.Add(item2);
				continue;
			}
			string text = (string)obj;
			if (text == "rg" && list2.Count >= 3)
			{
				num2 = PdfContentOps.Pack(ClampByte(list2[list2.Count - 3]), ClampByte(list2[list2.Count - 2]), ClampByte(list2[list2.Count - 1]));
				list2.Clear();
				continue;
			}
			if (text == "RG" && list2.Count >= 3)
			{
				num3 = PdfContentOps.Pack(ClampByte(list2[list2.Count - 3]), ClampByte(list2[list2.Count - 2]), ClampByte(list2[list2.Count - 1]));
				list2.Clear();
				continue;
			}
			if (text == "w")
			{
				list2.Clear();
				continue;
			}
			if (text == "m" && list2.Count >= 2)
			{
				Flush();
				curX = list2[list2.Count - 2];
				curY = list2[list2.Count - 1];
				startX = curX;
				startY = curY;
				list2.Clear();
				continue;
			}
			if (text == "l" && list2.Count >= 2 && curX.HasValue)
			{
				float num4 = list2[list2.Count - 2];
				float num5 = list2[list2.Count - 1];
				segs.Add(new LSeg
				{
					X1 = curX.Value,
					Y1 = curY.Value,
					X2 = num4,
					Y2 = num5
				});
				curX = num4;
				curY = num5;
				list2.Clear();
				continue;
			}
			if (text == "c" && list2.Count >= 6 && curX.HasValue)
			{
				List<object> list3 = segs;
				CSeg cSeg = new CSeg
				{
					X0 = curX.Value,
					Y0 = curY.Value
				};
				cSeg.C1x = list2[list2.Count - 6];
				cSeg.C1y = list2[list2.Count - 5];
				cSeg.C2x = list2[list2.Count - 4];
				cSeg.C2y = list2[list2.Count - 3];
				cSeg.X3 = list2[list2.Count - 2];
				cSeg.Y3 = list2[list2.Count - 1];
				list3.Add(cSeg);
				curX = list2[list2.Count - 2];
				curY = list2[list2.Count - 1];
				list2.Clear();
				continue;
			}
			if (text == "h")
			{
				if (curX.HasValue && startX.HasValue)
				{
					closed = true;
				}
				list2.Clear();
				continue;
			}
			if (text == "re" && list2.Count >= 4)
			{
				List<object> list4 = segs;
				RSeg rSeg = default(RSeg);
				rSeg.X = list2[list2.Count - 4];
				rSeg.Y = list2[list2.Count - 3];
				rSeg.W = list2[list2.Count - 2];
				rSeg.H = list2[list2.Count - 1];
				list4.Add(rSeg);
				list2.Clear();
				continue;
			}
			if (text is "B" or "B*" or "b" or "b*" or "F" or "f" or "f*" or "S" or "s")
			{
				bool fills = text is "B" or "B*" or "b" or "b*" or "F" or "f" or "f*";
				if (fills)
				{
					for (int segmentIndex = 0; segmentIndex < segs.Count; segmentIndex++)
					{
						if (segs[segmentIndex] is RSeg { X: < 0.5f, Y: < 0.5f } rectangle &&
							rectangle.W >= tileW - 0.5f && rectangle.H >= tileH - 0.5f && num2.HasValue)
						{
							item = num2;
							segs.RemoveAt(segmentIndex--);
						}
					}
					if (segs.Count > 0)
						num ??= num2;
				}
				else
				{
					num ??= num3;
				}
				Flush();
				list2.Clear();
				continue;
			}
			// Graphics-state and inline-image operators consume the operands accumulated so far.
			if (text is "G" or "J" or "K" or "M" or "Q" or "W" or "d" or "g" or "j" or "k" or "n" or "q"
				or "cm" or "cs" or "gs" or "sc" or "ri" or "Do" or "BI" or "ID" or "EI" or "scn")
			{
				list2.Clear();
			}
		}
		Flush();
		return (bg: item, fg: num, els: els);
		void Flush()
		{
			if (segs.Count == 0)
			{
				closed = false;
			}
			else
			{
				if (closed && segs.Count == 4 && segs.All((object s) => s is CSeg))
				{
					CSeg obj2 = (CSeg)segs[0];
					CSeg cSeg2 = (CSeg)segs[1];
					float x = obj2.X0;
					float y = obj2.Y0;
					float x2 = cSeg2.X3;
					float y2 = cSeg2.Y3;
					float num7 = (x + x2) / 2f;
					float num8 = (y + y2) / 2f;
					float num9 = (float)Math.Sqrt((x - num7) * (x - num7) + (y - num8) * (y - num8));
					if (num9 > 0.01f)
					{
						els.Add(new HatchCircle
						{
							Cx = num7,
							Cy = num8,
							R = num9
						});
						segs.Clear();
						closed = false;
						return;
					}
				}
				foreach (object item3 in segs)
				{
					if (!(item3 is LSeg lSeg))
					{
						if (!(item3 is CSeg cSeg3))
						{
							if (item3 is RSeg rSeg3)
							{
								els.Add(new HatchPolygon
								{
									Pts = new float[8]
									{
										rSeg3.X,
										rSeg3.Y,
										rSeg3.X + rSeg3.W,
										rSeg3.Y,
										rSeg3.X + rSeg3.W,
										rSeg3.Y + rSeg3.H,
										rSeg3.X,
										rSeg3.Y + rSeg3.H
									}
								});
							}
						}
						else
						{
							els.Add(new HatchBezier
							{
								X0 = cSeg3.X0,
								Y0 = cSeg3.Y0,
								C1x = cSeg3.C1x,
								C1y = cSeg3.C1y,
								C2x = cSeg3.C2x,
								C2y = cSeg3.C2y,
								X3 = cSeg3.X3,
								Y3 = cSeg3.Y3
							});
						}
					}
					else
					{
						els.Add(new HatchLine
						{
							X1 = lSeg.X1,
							Y1 = lSeg.Y1,
							X2 = lSeg.X2,
							Y2 = lSeg.Y2
						});
					}
				}
				if (closed && curX.HasValue && startX.HasValue)
				{
					els.Add(new HatchLine
					{
						X1 = curX.Value,
						Y1 = curY.Value,
						X2 = startX.Value,
						Y2 = startY.Value
					});
				}
				segs.Clear();
				closed = false;
			}
		}
	}

	private static void ScaleElement(HatchElement el, float s)
	{
		if (!(el is HatchLine hatchLine))
		{
			if (!(el is HatchCircle hatchCircle))
			{
				if (!(el is HatchEllipse hatchEllipse))
				{
					if (!(el is HatchPolygon hatchPolygon))
					{
						if (el is HatchBezier hatchBezier)
						{
							hatchBezier.X0 *= s;
							hatchBezier.Y0 *= s;
							hatchBezier.C1x *= s;
							hatchBezier.C1y *= s;
							hatchBezier.C2x *= s;
							hatchBezier.C2y *= s;
							hatchBezier.X3 *= s;
							hatchBezier.Y3 *= s;
						}
					}
					else
					{
						for (int i = 0; i < hatchPolygon.Pts.Length; i++)
						{
							hatchPolygon.Pts[i] *= s;
						}
					}
				}
				else
				{
					hatchEllipse.Cx *= s;
					hatchEllipse.Cy *= s;
					hatchEllipse.Rx *= s;
					hatchEllipse.Ry *= s;
				}
			}
			else
			{
				hatchCircle.Cx *= s;
				hatchCircle.Cy *= s;
				hatchCircle.R *= s;
			}
		}
		else
		{
			hatchLine.X1 *= s;
			hatchLine.Y1 *= s;
			hatchLine.X2 *= s;
			hatchLine.Y2 *= s;
		}
	}

	private static List<object> Tokenize(string content)
	{
		List<object> list = new List<object>();
		foreach (Match item in new Regex("-?(?:\\d+(?:\\.\\d+)?|\\.\\d+)|[A-Za-z]+(?:\\*)?").Matches(content))
		{
			string value = item.Value;
			char c = value[0];
			if (char.IsDigit(c) || (c == '-' && value.Length > 1 && (char.IsDigit(value[1]) || value[1] == '.')))
			{
				if (float.TryParse(value, NumberStyles.Float, Inv, out var result))
				{
					list.Add(result);
				}
			}
			else
			{
				list.Add(value);
			}
		}
		return list;
	}

	private static int FindPattern(Dictionary<int, string> objects, int obj, HashSet<int> visited)
	{
		if (!visited.Add(obj))
		{
			return -1;
		}
		if (!objects.TryGetValue(obj, out string value))
		{
			return -1;
		}
		Match match = Regex.Match(value, "/Pattern\\s*<<[^>]*?/BBP\\s+(\\d+)\\s+0\\s+R");
		if (match.Success)
		{
			return int.Parse(match.Groups[1].Value, Inv);
		}
		foreach (Match item in Regex.Matches(value, "/(\\w+)\\s+(\\d+)\\s+0\\s+R"))
		{
			int num = int.Parse(item.Groups[2].Value, Inv);
			if (objects.TryGetValue(num, out string value2) && value2.Contains("/Subtype") && IsForm(value2))
			{
				int num2 = FindPattern(objects, num, visited);
				if (num2 >= 0)
				{
					return num2;
				}
			}
		}
		return -1;
	}

	private static bool IsForm(string seg)
	{
		return Regex.IsMatch(seg, "/Subtype\\s*/Form");
	}

	private static float[]? ReadArray(string seg, string name)
	{
		Match match = Regex.Match(seg, "/" + Regex.Escape(name) + "\\s*\\[([^\\]]*)\\]");
		if (!match.Success)
		{
			return null;
		}
		string[] array = match.Groups[1].Value.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		List<float> list = new List<float>();
		string[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			if (float.TryParse(array2[i], NumberStyles.Float, Inv, out var result))
			{
				list.Add(result);
			}
		}
		return list.ToArray();
	}

	private static float ReadFloat(string seg, string name, float def)
	{
		Match match = Regex.Match(seg, "/" + Regex.Escape(name) + "\\s+(-?[\\d.]+)");
		if (!match.Success)
		{
			return def;
		}
		if (!float.TryParse(match.Groups[1].Value, NumberStyles.Float, Inv, out var result))
		{
			return def;
		}
		return result;
	}

	private static string? ReadStream(string seg)
	{
		int num = seg.IndexOf("stream", StringComparison.Ordinal);
		if (num < 0)
		{
			return null;
		}
		num += "stream".Length;
		if (num < seg.Length && seg[num] == '\r')
		{
			num++;
		}
		if (num < seg.Length && seg[num] == '\n')
		{
			num++;
		}
		int num2 = seg.IndexOf("endstream", num, StringComparison.Ordinal);
		if (num2 < 0)
		{
			num2 = seg.Length;
		}
		return seg.Substring(num, num2 - num);
	}

	private static string? ReadNm(string seg)
	{
		Match match = Regex.Match(seg, "/NM\\s*\\(([^)]*)\\)");
		if (match.Success)
		{
			return UnescapePdf(match.Groups[1].Value);
		}
		match = Regex.Match(seg, "/NM\\s*/([A-Za-z0-9._+\\-#]+)");
		if (match.Success)
		{
			return match.Groups[1].Value;
		}
		match = Regex.Match(seg, "/NM\\s*<([0-9A-Fa-f]+)>");
		if (match.Success)
		{
			return HexToAscii(match.Groups[1].Value);
		}
		return null;
	}

	private static string UnescapePdf(string s)
	{
		if (s.IndexOf('\\') < 0)
		{
			return s;
		}
		StringBuilder stringBuilder = new StringBuilder(s.Length);
		for (int i = 0; i < s.Length; i++)
		{
			char c = s[i];
			if (c == '\\' && i + 1 < s.Length)
			{
				char c2 = s[++i];
				StringBuilder stringBuilder2 = stringBuilder;
				stringBuilder2.Append(c2 switch
				{
					'n' => '\n', 
					'r' => '\r', 
					't' => '\t', 
					'b' => '\b', 
					'f' => '\f', 
					'(' => '(', 
					')' => ')', 
					'\\' => '\\', 
					_ => c2, 
				});
			}
			else
			{
				stringBuilder.Append(c);
			}
		}
		return stringBuilder.ToString();
	}

	private static string HexToAscii(string hex)
	{
		hex = hex.Replace(" ", "").Replace("\r", "").Replace("\n", "")
			.Replace("\t", "");
		if (hex.Length % 2 != 0)
		{
			hex += "0";
		}
		byte[] array = new byte[hex.Length / 2];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
		}
		if (array.Length >= 2 && array[0] == 254 && array[1] == byte.MaxValue)
		{
			return Encoding.BigEndianUnicode.GetString(array, 2, array.Length - 2);
		}
		return Encoding.Latin1.GetString(array);
	}

	private static byte ClampByte(float v)
	{
		if (!(v <= 0f))
		{
			if (!(v >= 1f))
			{
				return (byte)Math.Round(v * 255f);
			}
			return byte.MaxValue;
		}
		return 0;
	}
}
