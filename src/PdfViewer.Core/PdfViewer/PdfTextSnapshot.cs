using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using PdfViewer.Annotations;
using PdfViewer.Drawings;
using PdfViewer.Ocr;

namespace PdfViewer;

public sealed class PdfTextSnapshot
{
	private readonly PdfCharInfo[] _chars;

	private readonly double _mediaHeight;

	public int PageIndex { get; }

	public int Count => _chars.Length;

	public int DegenerateCount { get; }

	public double DegenerateRatio
	{
		get
		{
			if (_chars.Length != 0)
			{
				return (double)DegenerateCount / (double)_chars.Length;
			}
			return 0.0;
		}
	}

	public IReadOnlyList<DrawingRevisionToken> ExtractRegionWords(PdfRect region, OcrPageFrame frame)
	{
		(string Text, PdfRect Box)[] array = (from c in _chars.Where((PdfCharInfo c) =>
			{
				if (!c.Degenerate && c.Unicode > 32 && c.Unicode <= 1114111)
				{
					uint unicode = c.Unicode;
					if ((unicode < 55296 || unicode > 57343) && c.Cx - frame.MediaLeft >= region.X && c.Cx - frame.MediaLeft <= region.X + region.Width && frame.MediaHeight - (c.Cy - frame.MediaBottom) >= region.Y)
					{
						return frame.MediaHeight - (c.Cy - frame.MediaBottom) <= region.Y + region.Height;
					}
				}
				return false;
			}).Take(20000)
			select (Text: char.ConvertFromUtf32((int)c.Unicode), Box: frame.ToDisplay(new PdfRect(c.L - frame.MediaLeft, frame.MediaHeight - (c.T - frame.MediaBottom), c.Width, c.Height))) into g
			orderby g.Box.Y + g.Box.Height / 2.0
			select g).ToArray();
		List<List<(string, PdfRect)>> list = new List<List<(string, PdfRect)>>();
		(string, PdfRect)[] array2 = array;
		for (int num = 0; num < array2.Length; num++)
		{
			(string, PdfRect) tuple = array2[num];
			List<(string, PdfRect)> list2 = list.LastOrDefault();
			if (list2 == null || Math.Abs(list2.Average(((string Text, PdfRect Box) g) => g.Box.Y + g.Box.Height / 2.0) - (tuple.Item2.Y + tuple.Item2.Height / 2.0)) > Math.Max(1.0, tuple.Item2.Height * 0.55))
			{
				List<(string, PdfRect)> list3 = [tuple];
				list.Add(list3);
			}
			else
			{
				list2.Add(tuple);
			}
		}
		List<DrawingRevisionToken> output = new List<DrawingRevisionToken>();
		foreach (List<(string, PdfRect)> item in list)
		{
			string text = "";
			PdfRect box = default;
			foreach (var item2 in item.OrderBy(((string Text, PdfRect Box) g) => g.Box.X))
			{
				if (text.Length > 0 && item2.Item2.X - box.X - box.Width > Math.Max(1.5, Math.Min(box.Height, item2.Item2.Height) * 0.65))
				{
					Flush();
				}
				if (text.Length == 0)
				{
					(text, box) = item2;
					continue;
				}
				text += item2.Item1;
				double num3 = Math.Min(box.X, item2.Item2.X);
				double num4 = Math.Min(box.Y, item2.Item2.Y);
				box = new PdfRect(num3, num4, Math.Max(box.X + box.Width, item2.Item2.X + item2.Item2.Width) - num3, Math.Max(box.Y + box.Height, item2.Item2.Y + item2.Item2.Height) - num4);
			}
			Flush();
			void Flush()
			{
				if (text.Length > 0)
				{
					output.Add(new DrawingRevisionToken(text, box));
				}
				text = "";
			}
		}
		return output;
	}

	// CAD pseudo-bold can duplicate a glyph at a small offset while leaving a bad Unicode mapping.
	public bool HasOverprintedGlyphs(PdfRect region, OcrPageFrame frame, double userUnit)
	{
		double tolerance = 0.35 / userUnit;
		var glyphs = _chars.Where(glyph => !glyph.Degenerate && glyph.Unicode > 32 &&
			glyph.Cx - frame.MediaLeft >= region.X && glyph.Cx - frame.MediaLeft <= region.X + region.Width &&
			frame.MediaHeight - (glyph.Cy - frame.MediaBottom) >= region.Y &&
			frame.MediaHeight - (glyph.Cy - frame.MediaBottom) <= region.Y + region.Height)
			.Take(512).OrderBy(glyph => glyph.Cx).ToArray();
		PdfCharInfo? first = null;
		for (int i = 0; i < glyphs.Length; i++)
		{
			PdfCharInfo left = glyphs[i];
			for (int j = i + 1; j < glyphs.Length && glyphs[j].Cx - left.Cx <= tolerance; j++)
			{
				PdfCharInfo right = glyphs[j];
				if (left.Unicode != right.Unicode || !Nearby(left, right) ||
					Math.Abs(left.Width - right.Width) > Math.Min(left.Width, right.Width) * 0.07 ||
					Math.Abs(left.Height - right.Height) > Math.Min(left.Height, right.Height) * 0.07)
					continue;
				if (first is { } previous && !Nearby(previous, left))
					return true;
				first ??= left;
				break;
			}
		}
		return false;

		bool Nearby(PdfCharInfo a, PdfCharInfo b) => Math.Abs(a.Cx - b.Cx) <= tolerance && Math.Abs(a.Cy - b.Cy) <= tolerance;
	}

	public string ExtractRegionText(PdfRect region)
	{
		return RegionBookmarkText.Extract(_chars, _mediaHeight, region);
	}

	public string ExtractRegionText(PdfRect region, RegionBookmarkPage page)
	{
		return RegionBookmarkText.ExtractOriented(_chars, page, region);
	}

	public string ExtractRegionText(PdfRect region, OcrPageFrame frame, bool preserveLineBreaks = false, bool alignDrawingNumberUnderscores = false)
	{
		PdfCharInfo[] array = _chars.Select((PdfCharInfo c) => new PdfCharInfo(c.L - frame.MediaLeft, c.R - frame.MediaLeft, c.B - frame.MediaBottom, c.T - frame.MediaBottom, c.Unicode)).ToArray();
		PdfCharInfo[] array2 = array.Where((PdfCharInfo c) => !c.Degenerate && c.Cx >= region.X && c.Cx <= region.X + region.Width && frame.MediaHeight - c.Cy >= region.Y && frame.MediaHeight - c.Cy <= region.Y + region.Height).ToArray();
		int[] array3 = new int[4];
		for (int num = 1; num < array2.Length; num++)
		{
			PdfCharInfo pdfCharInfo = array2[num - 1];
			PdfCharInfo pdfCharInfo2 = array2[num];
			double num2 = pdfCharInfo2.Cx - pdfCharInfo.Cx;
			double num3 = pdfCharInfo2.Cy - pdfCharInfo.Cy;
			double num4 = Math.Sqrt(num2 * num2 + num3 * num3);
			double num5 = Math.Max(Math.Max(pdfCharInfo.Width, pdfCharInfo.Height), Math.Max(pdfCharInfo2.Width, pdfCharInfo2.Height));
			if (!(num4 < 0.1) && !(num4 > num5 * 3.0))
			{
				int num6 = ((!(Math.Abs(num2) >= Math.Abs(num3))) ? ((num3 > 0.0) ? 1 : 3) : ((!(num2 > 0.0)) ? 2 : 0));
				array3[num6]++;
			}
		}
		int num7 = Array.IndexOf(array3, array3.Max());
		int rotation = ((array3.Sum() >= 2 && (double)array3[num7] >= (double)array3.Sum() * 0.6) ? num7 : frame.Rotation);
		return RegionBookmarkText.ExtractOriented(array, new RegionBookmarkPage(frame.MediaWidth, frame.MediaHeight, rotation), region, preserveLineBreaks, alignDrawingNumberUnderscores);
	}

	private readonly int[] _shxBoundaries;

	internal bool CrossesShxLabel(int start, int length)
	{
		if (length <= 1 || _shxBoundaries.Length == 0) return false;
		int index = Array.BinarySearch(_shxBoundaries, start + 1);
		if (index < 0) index = ~index;
		return index < _shxBoundaries.Length && _shxBoundaries[index] < start + length;
	}

	internal PdfTextSnapshot(int pageIndex, PdfCharInfo[] chars, int degCount, double mediaHeight, int[]? shxBoundaries = null)
	{
		_shxBoundaries = shxBoundaries ?? [];
		PageIndex = pageIndex;
		_chars = chars;
		DegenerateCount = degCount;
		_mediaHeight = mediaHeight;
	}

	public int Pick(double pageX, double pageTopLeftY, double tolPt = 2.0, double fallbackRadiusPt = 12.0)
	{
		if (_chars.Length == 0)
		{
			return -1;
		}
		double num = _mediaHeight - pageTopLeftY;
		for (int i = 0; i < _chars.Length; i++)
		{
			PdfCharInfo pdfCharInfo = _chars[i];
			if (!pdfCharInfo.Degenerate && pageX >= pdfCharInfo.L - tolPt && pageX <= pdfCharInfo.R + tolPt && num >= pdfCharInfo.B - tolPt && num <= pdfCharInfo.T + tolPt)
			{
				return i;
			}
		}
		double num2 = double.MaxValue;
		int num3 = -1;
		for (int j = 0; j < _chars.Length; j++)
		{
			PdfCharInfo pdfCharInfo2 = _chars[j];
			if (!pdfCharInfo2.Degenerate)
			{
				double num4;
				if (pageX < pdfCharInfo2.L)
				{
					num4 = pdfCharInfo2.L;
				}
				else
				{
					num4 = ((pageX > pdfCharInfo2.R) ? pdfCharInfo2.R : pageX);
				}
				double num5;
				if (num < pdfCharInfo2.B)
				{
					num5 = pdfCharInfo2.B;
				}
				else
				{
					num5 = ((num > pdfCharInfo2.T) ? pdfCharInfo2.T : num);
				}
				double num6 = pageX - num4;
				double num7 = num - num5;
				double num8 = num6 * num6 + num7 * num7;
				if (num8 < num2)
				{
					num2 = num8;
					num3 = j;
				}
			}
		}
		if (num3 < 0 || !(num2 <= fallbackRadiusPt * fallbackRadiusPt))
		{
			return -1;
		}
		return num3;
	}

	public int ResolveToSolid(int index)
	{
		if (index < 0 || index >= _chars.Length)
		{
			return -1;
		}
		if (!_chars[index].Degenerate)
		{
			return index;
		}
		if (index + 1 < _chars.Length && !_chars[index + 1].Degenerate)
		{
			return index + 1;
		}
		if (index - 1 >= 0 && !_chars[index - 1].Degenerate)
		{
			return index - 1;
		}
		return -1;
	}

	public (int Start, int Length) WordRange(int index)
	{
		if (index < 0 || index >= _chars.Length)
		{
			return (Start: 0, Length: 0);
		}
		int num = CharClass(_chars[index].Unicode);
		if (num == 0)
		{
			return (Start: index, Length: 1);
		}
		int num2 = index;
		int i = index;
		while (num2 - 1 >= 0 && CharClass(_chars[num2 - 1].Unicode) == num && SameLine(num2 - 1, num2))
		{
			num2--;
		}
		for (; i + 1 < _chars.Length && CharClass(_chars[i + 1].Unicode) == num && SameLine(i, i + 1); i++)
		{
		}
		return (Start: num2, Length: i - num2 + 1);
	}

	public (int Start, int Length) LineRange(int index)
	{
		if (index < 0 || index >= _chars.Length)
		{
			return (Start: 0, Length: 0);
		}
		if (IsHardBreak(_chars[index].Unicode))
		{
			return (Start: index, Length: 1);
		}
		int num = index;
		int i = index;
		while (num - 1 >= 0 && !IsHardBreak(_chars[num].Unicode) && SameLine(num - 1, num))
		{
			num--;
		}
		for (; i + 1 < _chars.Length && !IsHardBreak(_chars[i + 1].Unicode) && SameLine(i, i + 1); i++)
		{
		}
		return (Start: num, Length: i - num + 1);
	}

	private bool SameLine(int a, int b)
	{
		PdfCharInfo pdfCharInfo = _chars[a];
		PdfCharInfo pdfCharInfo2 = _chars[b];
		if (pdfCharInfo.Degenerate || pdfCharInfo2.Degenerate)
		{
			return false;
		}
		double val = Math.Max(0.0, Math.Max(pdfCharInfo.L - pdfCharInfo2.R, pdfCharInfo2.L - pdfCharInfo.R));
		double val2 = Math.Max(0.0, Math.Max(pdfCharInfo.B - pdfCharInfo2.T, pdfCharInfo2.B - pdfCharInfo.T));
		double num = Math.Min(Math.Min(pdfCharInfo.Width, pdfCharInfo.Height), Math.Min(pdfCharInfo2.Width, pdfCharInfo2.Height));
		return Math.Min(val, val2) <= Math.Max(0.6 * num, 2.0);
	}

	private static bool IsHardBreak(uint u)
	{
		if (u != 13)
		{
			return u == 10;
		}
		return true;
	}

	private static int CharClass(uint u)
	{
		if (u >= 65281 && u <= 65374)
		{
			u -= 65248;
		}
		if ((u >= 48 && u <= 57) || (u >= 65 && u <= 90) || (u >= 97 && u <= 122) || u == 95 || u == 46 || u == 45 || u == 47)
		{
			return 1;
		}
		if ((u >= 13312 && u <= 19903) || (u >= 19968 && u <= 40959) || (u >= 63744 && u <= 64255) || (u >= 12352 && u <= 12543) || (u >= 44032 && u <= 55215))
		{
			return 2;
		}
		return 0;
	}

	public List<PdfRect> RectsTopLeft(int start, int length)
	{
		List<PdfRect> list = new List<PdfRect>();
		if (length <= 0)
		{
			return list;
		}
		int num = Math.Max(0, start);
		int num2 = Math.Min(_chars.Length, start + length);
		for (int i = num; i < num2; i++)
		{
			PdfCharInfo pdfCharInfo = _chars[i];
			if (!pdfCharInfo.Degenerate)
			{
				list.Add(new PdfRect(pdfCharInfo.L, _mediaHeight - pdfCharInfo.T, pdfCharInfo.Width, pdfCharInfo.Height));
			}
		}
		return list;
	}

	public List<TextMarkupBand> MarkupBandsTopLeft(int start, int length)
	{
		if (length <= 0)
		{
			return new List<TextMarkupBand>();
		}
		int num = Math.Max(0, start);
		int num2 = (int)Math.Min(_chars.Length, (long)start + (long)length);
		if (num2 <= num)
		{
			return new List<TextMarkupBand>();
		}
		return TextMarkupSelection.Bands(_chars.AsSpan(num, num2 - num), _mediaHeight);
	}

	public string RawChars(int start, int length)
	{
		if (length <= 0 || start < 0 || start >= _chars.Length)
		{
			return string.Empty;
		}
		int num = Math.Min(length, _chars.Length - start);
		StringBuilder stringBuilder = new StringBuilder(num);
		for (int i = start; i < start + num; i++)
		{
			uint unicode = _chars[i].Unicode;
			stringBuilder.Append((unicode != 0 && unicode <= 65535) ? ((char)unicode) : '\ufffd');
		}
		return stringBuilder.ToString();
	}

	public (int Start, int Length) Clamp(int start, int length)
	{
		if (length <= 0 || start >= _chars.Length)
		{
			return (Start: 0, Length: 0);
		}
		int num = Math.Max(0, start);
		int num2 = Math.Min(_chars.Length, num + length);
		return (Start: num, Length: num2 - num);
	}

	public List<PdfRect> LineBandsTopLeft(int start, int length, double gapFactor = 1.5, double minGapPt = 3.0)
	{
		List<PdfRect> result = new List<PdfRect>();
		if (length <= 0)
		{
			return result;
		}
		int num = Math.Max(0, start);
		int num2 = Math.Min(_chars.Length, start + length);
		List<PdfRect> list = new List<PdfRect>();
		for (int i = num; i < num2; i++)
		{
			PdfCharInfo pdfCharInfo = _chars[i];
			if (!pdfCharInfo.Degenerate)
			{
				list.Add(new PdfRect(pdfCharInfo.L, _mediaHeight - pdfCharInfo.T, pdfCharInfo.Width, pdfCharInfo.Height));
			}
		}
		return MergeBands(list, gapFactor, minGapPt);
	}

	public static List<PdfRect> MergeBands(List<PdfRect> items, double gapFactor, double minGapPt)
	{
		List<PdfRect> list = new List<PdfRect>();
		if (items.Count == 0)
		{
			return list;
		}
		items.Sort((PdfRect r, PdfRect b) =>
		{
			int num4 = Cy(r).CompareTo(Cy(b));
			return (num4 == 0) ? r.X.CompareTo(b.X) : num4;
		});
		List<List<PdfRect>> list2 = new List<List<PdfRect>>();
		List<PdfRect> list3 = null;
		double num = 0.0;
		double num2 = 0.0;
		foreach (PdfRect item in items)
		{
			double num3 = Cy(item);
			if (list3 != null && Math.Abs(num3 - num) <= 0.5 * Math.Min(item.Height, num2))
			{
				list3.Add(item);
				num = (num * (double)(list3.Count - 1) + num3) / (double)list3.Count;
				num2 = Math.Max(num2, item.Height);
			}
			else
			{
				list3 = new List<PdfRect> { item };
				list2.Add(list3);
				num = num3;
				num2 = item.Height;
			}
		}
		List<PdfRect> list4 = new List<PdfRect>();
		foreach (List<PdfRect> item2 in list2)
		{
			if (item2.Count == 1)
			{
				list4.Add(item2[0]);
			}
			else
			{
				AddBandsFromRun(item2, horizontal: true, gapFactor, minGapPt, list);
			}
		}
		if (list4.Count == 1)
		{
			list.Add(list4[0]);
		}
		else if (list4.Count > 1)
		{
			list4.Sort((PdfRect pdfRect, PdfRect b) =>
			{
				int num4 = pdfRect.X.CompareTo(b.X);
				return (num4 == 0) ? pdfRect.Y.CompareTo(b.Y) : num4;
			});
			List<List<PdfRect>> list5 = new List<List<PdfRect>>();
			List<PdfRect> list6 = null;
			PdfRect a = default;
			foreach (PdfRect item3 in list4)
			{
				if (list6 != null && OverlapX(a, item3) >= 0.5 * Math.Min(a.Width, item3.Width))
				{
					list6.Add(item3);
					a = item3;
					continue;
				}
				list6 = new List<PdfRect> { item3 };
				list5.Add(list6);
				a = item3;
			}
			foreach (List<PdfRect> item4 in list5)
			{
				if (item4.Count == 1)
				{
					list.Add(item4[0]);
				}
				else
				{
					AddBandsFromRun(item4, horizontal: false, gapFactor, minGapPt, list);
				}
			}
		}
		return list;
	}

	private static void AddBandsFromRun(List<PdfRect> run, bool horizontal, double gapFactor, double minGapPt, List<PdfRect> bands)
	{
		run.Sort((PdfRect a, PdfRect b) => (!horizontal) ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
		double num = 0.0;
		foreach (PdfRect item in run)
		{
			num = Math.Max(num, item.Height);
		}
		double num2 = Math.Max(gapFactor * num, minGapPt);
		double num3 = run[0].X;
		double num4 = run[0].Y;
		double num5 = num3 + run[0].Width;
		double num6 = num4 + run[0].Height;
		for (int num7 = 1; num7 < run.Count; num7++)
		{
			PdfRect pdfRect = run[num7];
			if ((horizontal ? (pdfRect.X - num5) : (pdfRect.Y - num6)) > num2)
			{
				bands.Add(new PdfRect(num3, num4, Math.Max(0.0, num5 - num3), Math.Max(0.0, num6 - num4)));
				num3 = pdfRect.X;
				num4 = pdfRect.Y;
				num5 = pdfRect.X + pdfRect.Width;
				num6 = pdfRect.Y + pdfRect.Height;
			}
			else
			{
				num3 = Math.Min(num3, pdfRect.X);
				num4 = Math.Min(num4, pdfRect.Y);
				num5 = Math.Max(num5, pdfRect.X + pdfRect.Width);
				num6 = Math.Max(num6, pdfRect.Y + pdfRect.Height);
			}
		}
		bands.Add(new PdfRect(num3, num4, Math.Max(0.0, num5 - num3), Math.Max(0.0, num6 - num4)));
	}

	private static double Cy(PdfRect r)
	{
		return r.Y + r.Height / 2.0;
	}

	private static double OverlapX(PdfRect a, PdfRect b)
	{
		return Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
	}

	public static bool RectsAdjacent(PdfRect a, PdfRect b)
	{
		double val = Math.Max(0.0, Math.Max(a.X - (b.X + b.Width), b.X - (a.X + a.Width)));
		double val2 = Math.Max(0.0, Math.Max(a.Y - (b.Y + b.Height), b.Y - (a.Y + a.Height)));
		double num = Math.Min(Math.Min(a.Width, a.Height), Math.Min(b.Width, b.Height));
		return Math.Min(val, val2) <= Math.Max(0.6 * num, 2.0);
	}

	public bool HasAnySolid(int start, int length)
	{
		int num = Math.Max(0, start);
		int num2 = Math.Min(_chars.Length, start + length);
		for (int i = num; i < num2; i++)
		{
			if (!_chars[i].Degenerate)
			{
				return true;
			}
		}
		return false;
	}
}
