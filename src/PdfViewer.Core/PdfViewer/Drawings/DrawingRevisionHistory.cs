using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Drawings;

public static class DrawingRevisionHistory
{
	public static string Normalize(string? text)
	{
		return (text ?? "").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
	}

	public static bool TryOrdinal(string text, out string family, out int ordinal, out int digits)
	{
		text = Normalize(text);
		family = "";
		ordinal = 0;
		digits = 0;
		if (Regex.IsMatch(text, "^[A-Z]{1,2}$", RegexOptions.CultureInvariant))
		{
			family = "letters";
			string text2 = text;
			foreach (char c in text2)
			{
				ordinal = ordinal * 26 + c - 65 + 1;
			}
			return true;
		}
		Match match = Regex.Match(text, "^([A-Z]{0,3})(\\d{1,5})$", RegexOptions.CultureInvariant);
		if (!match.Success)
		{
			return false;
		}
		family = "number:" + match.Groups[1].Value;
		digits = match.Groups[2].Length;
		return int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ordinal);
	}

	private static string Code(string family, int n, int digits)
	{
		if (family != "letters")
		{
			return family.Substring(7) + n.ToString(new string('0', digits), CultureInfo.InvariantCulture);
		}
		string text = "";
		while (n > 0)
		{
			n--;
			text = (char)(65 + n % 26) + text;
			n /= 26;
		}
		return text;
	}

	private static bool ValidBounds(PdfRect r)
	{
		if (double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height) && r.Width > 0.0)
		{
			return r.Height > 0.0;
		}
		return false;
	}

	private static bool SameObservedGlyph(DrawingRevisionToken a, DrawingRevisionToken b)
	{
		if (a.Text != b.Text || !ValidBounds(a.Bounds) || !ValidBounds(b.Bounds))
		{
			return false;
		}
		PdfRect bounds = a.Bounds;
		PdfRect bounds2 = b.Bounds;
		double num = Math.Max(0.0, Math.Min(bounds.X + bounds.Width, bounds2.X + bounds2.Width) - Math.Max(bounds.X, bounds2.X));
		double num2 = Math.Max(0.0, Math.Min(bounds.Y + bounds.Height, bounds2.Y + bounds2.Height) - Math.Max(bounds.Y, bounds2.Y));
		if (num >= Math.Min(bounds.Width, bounds2.Width) * 0.9 && num2 >= Math.Min(bounds.Height, bounds2.Height) * 0.85 && Math.Abs(bounds.Y + bounds.Height / 2.0 - bounds2.Y - bounds2.Height / 2.0) <= Math.Max(bounds.Height, bounds2.Height) * 0.2 && Math.Max(bounds.Width, bounds2.Width) <= Math.Min(bounds.Width, bounds2.Width) * 3.0)
		{
			return Math.Max(bounds.Width, bounds2.Width) <= Math.Max(3.0, (double)a.Text.Length * 1.6) * Math.Max(bounds.Height, bounds2.Height);
		}
		return false;
	}

	private static List<DrawingRevisionToken> DistinctGlyphs(IEnumerable<DrawingRevisionToken> tokens)
	{
		List<DrawingRevisionToken> list = new List<DrawingRevisionToken>();
		foreach (DrawingRevisionToken token in tokens)
		{
			int num = list.FindIndex((DrawingRevisionToken previous) => SameObservedGlyph(previous, token));
			if (num < 0)
			{
				list.Add(token);
				continue;
			}
			DrawingRevisionToken drawingRevisionToken = list[num];
			double num2 = (double.IsFinite(token.Confidence) ? token.Confidence : double.NegativeInfinity);
			double num3 = (double.IsFinite(drawingRevisionToken.Confidence) ? drawingRevisionToken.Confidence : double.NegativeInfinity);
			if (num2 > num3 || (num2 == num3 && token.Bounds.Width * token.Bounds.Height < drawingRevisionToken.Bounds.Width * drawingRevisionToken.Bounds.Height))
			{
				list[num] = token;
			}
		}
		return list;
	}

	private static List<List<DrawingRevisionToken>> Columns(IEnumerable<DrawingRevisionToken> tokens)
	{
		List<List<DrawingRevisionToken>> list = new List<List<DrawingRevisionToken>>();
		foreach (DrawingRevisionToken token in tokens.OrderBy((DrawingRevisionToken t) => t.Bounds.X + t.Bounds.Width / 2.0))
		{
			double x = token.Bounds.X + token.Bounds.Width / 2.0;
			List<DrawingRevisionToken> list2 = list.FirstOrDefault((List<DrawingRevisionToken> c) => Math.Abs(c.Average((DrawingRevisionToken t) => t.Bounds.X + t.Bounds.Width / 2.0) - x) <= Math.Max(3.0, token.Bounds.Height * 0.8));
			if (list2 == null)
			{
				List<DrawingRevisionToken> list3 = [token];
				list.Add(list3);
			}
			else
			{
				list2.Add(token);
			}
		}
		return list;
	}

	private static bool TryDateRevision(string text, out string revision)
	{
		revision = "";
		Match match = Regex.Match(text, "^(?<year>[0-9]{4}|[0-9]{2})(?<separator>[-/.])(?<month>[0-9]{1,2})\\k<separator>(?<day>[0-9]{1,2})(?<gap>\\s*)(?<revision>[A-Z]{1,2}|[A-Z]{0,3}[0-9]{1,5})$", RegexOptions.CultureInvariant);
		if (!match.Success || !TryOrdinal(match.Groups["revision"].Value, out string _, out int _, out int _))
		{
			return false;
		}
		int num = int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
		if (match.Groups["year"].Length == 2)
		{
			num += 2000;
		}
		int num2 = int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture);
		int num3 = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
		bool flag = num < 1;
		if (!flag)
		{
			bool flag2 = ((num2 < 1 || num2 > 12));
			flag = flag2;
		}
		if (flag || num3 < 1 || num3 > DateTime.DaysInMonth(num, num2))
		{
			return false;
		}
		revision = match.Groups["revision"].Value;
		if (char.IsDigit(revision[0]))
		{
			return match.Groups["gap"].Length > 0;
		}
		return true;
	}

	private static DrawingRevisionToken SuffixCandidate(DrawingRevisionToken original, string code, IReadOnlyList<List<DrawingRevisionToken>> columns, out bool anchored)
	{
		PdfRect r = original.Bounds;
		double right = r.X + r.Width;
		var anon = (from c in columns
			where c.All((DrawingRevisionToken t) => ValidBounds(t.Bounds))
			select new
			{
				Tokens = c,
				Center = c.Average((DrawingRevisionToken t) => t.Bounds.X + t.Bounds.Width / 2.0),
				GlyphWidth = c.Select((DrawingRevisionToken t) => t.Bounds.Width / (double)Math.Max(1, t.Text.Length)).Order().ElementAt(c.Count / 2),
				Height = c.Select((DrawingRevisionToken t) => t.Bounds.Height).Order().ElementAt(c.Count / 2)
			} into c
			where c.Center >= r.X && c.Center <= right && right - c.Center <= Math.Max(c.Height * 1.5, c.GlyphWidth * (double)code.Length * 1.5)
			orderby c.Tokens.Count descending, Math.Abs(right - c.Center - c.GlyphWidth * (double)code.Length / 2.0)
			select c).FirstOrDefault();
		anchored = anon != null;
		double num = ((anon != null) ? (anon.GlyphWidth * (double)code.Length) : Math.Max(r.Height * 0.55 * (double)code.Length, r.Width * (double)code.Length / (double)Math.Max(1, Normalize(original.Text).Length)));
		double num2 = anon?.Center ?? (right - num / 2.0);
		double num3 = Math.Max(r.X, num2 - num / 2.0);
		double num4 = Math.Min(right, num2 + num / 2.0);
		return original with
		{
			Text = code,
			Bounds = new PdfRect(num3, r.Y, Math.Max(0.01, num4 - num3), r.Height)
		};
	}

	private static DrawingRevisionToken[] SelectColumn(IReadOnlyList<DrawingRevisionToken> all, List<string> warnings)
	{
		List<DrawingRevisionToken> list = new List<DrawingRevisionToken>();
		List<(DrawingRevisionToken, string)> list2 = new List<(DrawingRevisionToken, string)>();
		foreach (DrawingRevisionToken item in all)
		{
			string text = Normalize(item.Text);
			string revision;
			if (TryOrdinal(text, out string _, out int _, out int _))
			{
				if (ValidBounds(item.Bounds))
				{
					list.Add(item with
					{
						Text = text
					});
				}
				else
				{
					warnings.Add("revisionTableAmbiguous");
				}
			}
			else if (TryDateRevision(text, out revision))
			{
				list2.Add((item, revision));
			}
		}
		list = DistinctGlyphs(list);
		List<List<DrawingRevisionToken>> columns = Columns(list);
		foreach (var (drawingRevisionToken, code) in list2)
		{
			if (!ValidBounds(drawingRevisionToken.Bounds))
			{
				warnings.Add("revisionTableAmbiguous");
				continue;
			}
			list.Add(SuffixCandidate(drawingRevisionToken, code, columns, out var anchored));
			if (!anchored)
			{
				warnings.Add("revisionTableAmbiguous");
			}
		}
		list = DistinctGlyphs(list);
		List<DrawingRevisionToken>[] array = (from c in Columns(list)
			orderby c.Count descending
			select c).ToArray();
		if (array.Length > 1 && array[0].Count == array[1].Count)
		{
			warnings.Add("revisionTableAmbiguous");
		}
		DrawingRevisionToken[] array2 = array.FirstOrDefault()?.OrderBy((DrawingRevisionToken t) => t.Bounds.Y + t.Bounds.Height / 2.0).ToArray() ?? Array.Empty<DrawingRevisionToken>();
		if (array2.Length > 200)
		{
			warnings.Add("revisionTableTooManyRows");
			array2 = array2.Take(200).ToArray();
		}
		if (array2.Any((DrawingRevisionToken t) => !double.IsFinite(t.Confidence) || t.Confidence < 0.95 || t.Confidence > 1.0))
		{
			warnings.Add("revisionTableLowConfidence");
		}
		return array2;
	}

	public static IReadOnlyList<DrawingRevisionToken> ColumnTokens(IEnumerable<DrawingRevisionToken> tokens)
	{
		return Array.AsReadOnly(SelectColumn(tokens.Take(4096).ToArray(), new List<string>()));
	}

	public static DrawingRevisionCheck Read(IEnumerable<DrawingRevisionToken> tokens, DrawingRevisionHistoryTemplate definition, string drawingRevision, string source, PdfRect? displayRegion, string[]? extractionWarnings = null)
	{
		DrawingRevisionToken[] array = tokens.Take(4096).ToArray();
		List<string> list = new List<string>(extractionWarnings ?? Array.Empty<string>());
		string[] array2 = (from t in SelectColumn(array, list)
			select t.Text).ToArray();
		string[] array3 = (definition.NewestFirst ? array2.Reverse().ToArray() : array2);
		List<string> list2 = new List<string>();
		if (array3.Length == 0)
		{
			list.Add("revisionTableEmpty");
		}
		else
		{
			TryOrdinal(array3[0], out string family, out int ordinal, out int digits);
			int digits2;
			if (definition.FirstRevision.Length > 0)
			{
				TryOrdinal(definition.FirstRevision, out string family2, out int ordinal2, out digits2);
				if (family2 != family || ordinal < ordinal2)
				{
					list.Add("revisionTableSequence");
				}
				else if (ordinal > ordinal2)
				{
					for (int num = ordinal2; num < ordinal; num++)
					{
						if (list2.Count >= 200)
						{
							break;
						}
						list2.Add(Code(family, num, digits));
					}
				}
			}
			foreach (string item in array3.Skip(1))
			{
				TryOrdinal(item, out string family3, out int ordinal3, out digits2);
				if (family3 != family || ordinal3 <= ordinal)
				{
					list.Add("revisionTableSequence");
				}
				else
				{
					for (int num2 = ordinal + 1; num2 < ordinal3; num2++)
					{
						if (list2.Count >= 200)
						{
							break;
						}
						list2.Add(Code(family, num2, digits));
					}
				}
				ordinal = ordinal3;
			}
		}
		if (list2.Count > 0)
		{
			list.Add("revisionTableGap");
		}
		return Compare(new DrawingRevisionCheck(array2, array3.LastOrDefault() ?? "", Normalize(drawingRevision), list2.Distinct().ToArray(), NeedsReview: false, list.Distinct().ToArray(), string.Join("\n", array.Select((DrawingRevisionToken t) => t.Text)).Substring(0, Math.Min(4096, string.Join("\n", array.Select((DrawingRevisionToken t) => t.Text)).Length)), source, displayRegion), drawingRevision);
	}

	public static DrawingRevisionCheck Compare(DrawingRevisionCheck result, string drawingRevision)
	{
		List<string> list = result.Warnings.Where((string w) => w != "revisionTableMismatch").ToList();
		string text = Normalize(drawingRevision);
		if (result.LatestRevision.Length > 0 && result.LatestRevision != text)
		{
			list.Add("revisionTableMismatch");
		}
		return result with
		{
			DrawingRevision = text,
			NeedsReview = (list.Count > 0),
			Warnings = list.Distinct().ToArray()
		};
	}
}
