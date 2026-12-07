using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer;

public static class PatParser
{
	private sealed class LineFamily
	{
		public float Angle;

		public float X0;

		public float Y0;

		public float Dx;

		public float Dy;

		public float[] Dash = Array.Empty<float>();
	}

	private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

	public static List<HatchPattern> ParseFile(string path, float unitToPt = 2.83465f)
	{
		return ParseText(File.ReadAllText(path, Encoding.UTF8), unitToPt);
	}

	public static List<HatchPattern> ParseText(string text, float unitToPt = 2.83465f)
	{
		List<(string, string, List<LineFamily>)> list = new List<(string, string, List<LineFamily>)>();
		string text2 = null;
		string text3 = null;
		List<LineFamily> list2 = new List<LineFamily>();
		string[] array = text.Replace("\r\n", "\n").Split('\n');
		for (int i = 0; i < array.Length; i++)
		{
			string text4 = array[i].Trim();
			if (text4.Length == 0 || text4.StartsWith(";"))
			{
				continue;
			}
			if (text4.StartsWith("*"))
			{
				if (text2 != null)
				{
					list.Add((text2, text3 ?? "", list2));
				}
				int num = text4.IndexOf(',');
				text2 = ((num >= 0) ? text4.Substring(1, num - 1) : text4.Substring(1)).Trim();
				text3 = ((num >= 0) ? text4.Substring(num + 1).Trim() : "");
				list2 = new List<LineFamily>();
			}
			else
			{
				if (text2 == null)
				{
					continue;
				}
				float[] array2 = (from s in text4.Split(',')
					select s.Trim() into s
					where s.Length > 0
					select float.Parse(s, Inv)).ToArray();
				if (array2.Length >= 5)
				{
					list2.Add(new LineFamily
					{
						Angle = array2[0],
						X0 = array2[1] * unitToPt,
						Y0 = array2[2] * unitToPt,
						Dx = array2[3] * unitToPt,
						Dy = array2[4] * unitToPt,
						Dash = (from d in array2.Skip(5)
							select d * unitToPt).ToArray()
					});
				}
			}
		}
		if (text2 != null)
		{
			list.Add((text2, text3 ?? "", list2));
		}
		List<HatchPattern> list3 = new List<HatchPattern>();
		foreach (var (text5, text6, list4) in list)
		{
			if (list4.Count != 0)
			{
				(float w, float h) tuple2 = InferTileSize(list4);
				float item = tuple2.w;
				float item2 = tuple2.h;
				List<HatchElement> list5 = Expand(list4, item, item2);
				if (list5.Count != 0)
				{
					list3.Add(new HatchPattern
					{
						Id = SanitizeId(text5),
						Name = ((text6.Length > 0) ? text6 : text5),
						TileW = item,
						TileH = item2,
						DefaultScale = 1f,
						Elements = list5
					});
				}
			}
		}
		return list3;
	}

	private static string SanitizeId(string name)
	{
		return string.Concat(name.Where(char.IsLetterOrDigit));
	}

	private static (float w, float h) InferTileSize(List<LineFamily> families)
	{
		float num = families.Max((LineFamily f) => Math.Abs(f.Dx));
		float num2 = families.Max((LineFamily f) => Math.Abs(f.Dy));
		float num3 = ((num > 0.001f) ? num : num2);
		float num4 = ((num2 > 0.001f) ? num2 : num);
		foreach (LineFamily family in families)
		{
			if (family.Dash.Length != 0)
			{
				double num5 = (double)family.Angle * Math.PI / 180.0;
				float num6 = (float)Math.Cos(num5);
				float num7 = (float)Math.Sin(num5);
				float num8 = family.Dash.Sum((float d) => Math.Abs(d));
				num3 = Math.Max(num3, Math.Abs(num8 * num6));
				num4 = Math.Max(num4, Math.Abs(num8 * num7));
			}
		}
		if (num3 < 0.001f)
		{
			num3 = 1f;
		}
		if (num4 < 0.001f)
		{
			num4 = 1f;
		}
		return (w: num3, h: num4);
	}

	private static List<HatchElement> Expand(List<LineFamily> families, float tw, float th)
	{
		List<HatchElement> result = new List<HatchElement>();
		float num = (float)Math.Sqrt(tw * tw + th * th);
		foreach (LineFamily family in families)
		{
			double num2 = (double)family.Angle * Math.PI / 180.0;
			float num3 = (float)Math.Cos(num2);
			float num4 = (float)Math.Sin(num2);
			float num5 = Math.Abs(family.Dy);
			if (num5 < 0.001f)
			{
				num5 = Math.Max(Math.Abs(family.Dx), 1f);
			}
			if (num5 < 0.001f)
			{
				num5 = 1f;
			}
			int num6 = (int)Math.Ceiling(num / num5) + 2;
			for (int i = -num6; i <= num6; i++)
			{
				float px = family.X0 + (float)i * (family.Dx * num3 - family.Dy * num4);
				float py = family.Y0 + (float)i * (family.Dx * num4 + family.Dy * num3);
				if (ClipToRect(px, py, num3, num4, tw, th, out var t, out var t2))
				{
					AppendSegments(result, px, py, num3, num4, t, t2, family.Dash);
				}
			}
		}
		return result;
	}

	private static bool ClipToRect(float px, float py, float ux, float uy, float tw, float th, out float t0, out float t1)
	{
		t0 = float.NegativeInfinity;
		t1 = float.PositiveInfinity;
		if (!ClipAxis(px, ux, 0f, tw, ref t0, ref t1))
		{
			return false;
		}
		if (!ClipAxis(py, uy, 0f, th, ref t0, ref t1))
		{
			return false;
		}
		return t0 <= t1;
	}

	private static bool ClipAxis(float p, float u, float lo, float hi, ref float t0, ref float t1)
	{
		if (Math.Abs(u) < 1E-06f)
		{
			if (p >= lo)
			{
				return p <= hi;
			}
			return false;
		}
		float num = (lo - p) / u;
		float num2 = (hi - p) / u;
		if (num > num2)
		{
			float num3 = num2;
			num2 = num;
			num = num3;
		}
		t0 = Math.Max(t0, num);
		t1 = Math.Min(t1, num2);
		return t0 <= t1;
	}

	private static void AppendSegments(List<HatchElement> result, float px, float py, float ux, float uy, float t0, float t1, float[] dash)
	{
		if (t1 - t0 < 0.01f)
		{
			return;
		}
		if (dash.Length == 0)
		{
			result.Add(new HatchLine
			{
				X1 = px + t0 * ux,
				Y1 = py + t0 * uy,
				X2 = px + t1 * ux,
				Y2 = py + t1 * uy
			});
			return;
		}
		float num = 0f;
		foreach (float value in dash)
		{
			num += Math.Abs(value);
		}
		if (num <= 0.0001f)
		{
			result.Add(new HatchCircle
			{
				Cx = px + t0 * ux,
				Cy = py + t0 * uy,
				R = 0.4f
			});
			return;
		}
		float num2 = (float)((double)t0 - Math.Floor(t0 / num) * (double)num);
		float num3 = 0f;
		int num4 = 0;
		for (int j = 0; j < dash.Length; j++)
		{
			float num5 = Math.Abs(dash[j]);
			if (num3 + num5 > num2 + 1E-06f)
			{
				num4 = j;
				break;
			}
			num3 += num5;
			num4 = (j + 1) % dash.Length;
		}
		float num6 = num3 + Math.Abs(dash[num4]) - num2;
		float num7 = t0;
		int num8 = 0;
		while (num7 < t1 - 1E-06f && num8 < 100000)
		{
			float num9 = dash[num4];
			if (num9 == 0f)
			{
				result.Add(new HatchCircle
				{
					Cx = px + num7 * ux,
					Cy = py + num7 * uy,
					R = 0.4f
				});
				num4 = (num4 + 1) % dash.Length;
				num6 = Math.Abs(dash[num4]);
				num8++;
				continue;
			}
			float num10 = Math.Min(num7 + num6, t1);
			if (num9 > 0f)
			{
				result.Add(new HatchLine
				{
					X1 = px + num7 * ux,
					Y1 = py + num7 * uy,
					X2 = px + num10 * ux,
					Y2 = py + num10 * uy
				});
			}
			num7 = num10;
			num4 = (num4 + 1) % dash.Length;
			num6 = Math.Abs(dash[num4]);
			num8++;
		}
	}
}
