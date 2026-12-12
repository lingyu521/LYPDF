using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PdfViewer;

public static class PdfContentEditing
{
	private sealed record ParagraphFont(nint Font, double BaselineShift, nint MetricsFont = 0);

	private sealed record LayoutRun(int Start, int Length, string Text, PdfPoint Baseline);

	private sealed record TextLineStyle(nint ScopeFont, float Size, float A, float B, float C, float D, uint R, uint G, uint Bc, uint Alpha, PdfRect? Clip);

	public static IReadOnlyList<PdfContentObject> ReadObjects(PdfDocument document, int pageIndex)
	{
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to load the content-editing page.");
		}
		try
		{
			Origin(num, out var left, out var top);
			int num2 = PdfiumNative.FPDFPage_CountObjects(num);
			List<PdfContentObject> list = new List<PdfContentObject>(Math.Clamp(num2, 0, 100000));
			for (int i = 0; i < num2; i++)
			{
				nint num3 = PdfiumNative.FPDFPage_GetObject(num, i);
				if (num3 != IntPtr.Zero && PdfiumNative.FPDFPageObj_GetBounds(num3, out var left2, out var bottom, out var right, out var top2) != 0 && float.IsFinite(left2 + bottom + right + top2) && !(right < left2) && !(top2 < bottom))
				{
					list.Add(new PdfContentObject(i, Kind(PdfiumNative.FPDFPageObj_GetType(num3)), new PdfRect((double)left2 - left, top - (double)top2, right - left2, top2 - bottom)));
				}
			}
			return list;
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	public static PdfContentObject ReadDetails(PdfDocument document, int pageIndex, PdfContentObject expected)
	{
		if (expected.TextLines.Count > 0 || expected.TextParts.Count > 1)
		{
			return expected;
		}
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to load the content-editing page.");
		}
		try
		{
			nint num2 = Resolve(num, expected);
			if (expected.Kind != PdfContentKind.Text)
			{
				return expected;
			}
			PdfiumNative.FPDFTextObj_GetFontSize(num2, out var size);
			nint num3 = PdfiumNative.FPDFText_LoadPage(num);
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("Unable to read the selected text object.");
			}
			try
			{
				nint font = PdfiumNative.FPDFTextObj_GetFont(num2);
				nuint num4 = PdfiumNative.FPDFFont_GetFamilyName(font, null, 0u);
				byte[] array = new byte[(uint)((num4 != 0 && num4 < 4096) ? num4 : 0)];
				if (array.Length != 0)
				{
					PdfiumNative.FPDFFont_GetFamilyName(font, array, (nuint)array.Length);
				}
				if (array.Length == 0)
				{
					num4 = PdfiumNative.FPDFFont_GetBaseFontName(font, null, 0u);
					array = new byte[(uint)((num4 != 0 && num4 < 4096) ? num4 : 0)];
					if (array.Length != 0)
					{
						PdfiumNative.FPDFFont_GetBaseFontName(font, array, (nuint)array.Length);
					}
				}
				PdfiumNative.FPDFPageObj_GetMatrix(num2, out var matrix);
				Origin(num, out var left, out var top);
				double inkWidth = 0.0;
				double inkHeight = 0.0;
				if (PdfiumNative.FPDFPageObj_GetRotatedBounds(num2, out var quad_points) != 0)
				{
					double num5 = Math.Sqrt(matrix.a * matrix.a + matrix.b * matrix.b);
					double num6 = Math.Sqrt(matrix.c * matrix.c + matrix.d * matrix.d);
					if (num5 > 1E-09)
					{
						inkWidth = Math.Sqrt(Math.Pow(quad_points.x2 - quad_points.x1, 2.0) + Math.Pow(quad_points.y2 - quad_points.y1, 2.0)) / num5;
					}
					if (num6 > 1E-09)
					{
						inkHeight = Math.Sqrt(Math.Pow(quad_points.x4 - quad_points.x1, 2.0) + Math.Pow(quad_points.y4 - quad_points.y1, 2.0)) / num6;
					}
				}
				return expected with
				{
					Text = ReadText(num2, num3),
					FontSize = size,
					FontFamily = Encoding.UTF8.GetString(array).TrimEnd('\0'),
					TextAngle = (0.0 - Math.Atan2(matrix.b, matrix.a)) * 180.0 / Math.PI,
					TextPlacement = new PdfTextPlacement(new PdfPoint((double)matrix.e - left, top - (double)matrix.f), new PdfPoint(matrix.a, 0f - matrix.b), new PdfPoint(0f - matrix.c, matrix.d), inkWidth, inkHeight)
				};
			}
			finally
			{
				PdfiumNative.FPDFText_ClosePage(num3);
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	public static void Move(PdfDocument document, int pageIndex, PdfContentObject expected, double dx, double dy)
	{
		if (!double.IsFinite(dx) || !double.IsFinite(dy))
		{
			throw new ArgumentOutOfRangeException("dx");
		}
		if (expected.TextParts.Count > 1)
		{
			TransformTextLine(document, pageIndex, expected, 1.0, 1.0, dx, 0.0 - dy);
			return;
		}
		Mutate(document, pageIndex, expected, (nint page, nint obj) =>
		{
			PdfiumNative.FPDFPageObj_Transform(obj, 1.0, 0.0, 0.0, 1.0, dx, 0.0 - dy);
			PdfiumNative.FPDFPageObj_TransformClipPath(obj, 1.0, 0.0, 0.0, 1.0, dx, 0.0 - dy);
		});
	}

	public static PdfTextEditGeometry ReadTextGeometry(PdfDocument document, int pageIndex, PdfContentObject expected)
	{
		if (expected.TextLines.Count > 0)
		{
			return ReadParagraphGeometry(document, pageIndex, expected);
		}
		if (expected.TextParts.Count > 1)
		{
			return ReadLineGeometry(document, pageIndex, expected);
		}
		if (expected.Kind != PdfContentKind.Text)
		{
			throw new ArgumentException("The selected object is not text.");
		}
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to load the content-editing page.");
		}
		try
		{
			return ReadTextGeometryOnObject(num, Resolve(num, expected), expected);
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static PdfTextEditGeometry ReadTextGeometryOnObject(nint page, nint obj, PdfContentObject expected)
	{
		nint num = PdfiumNative.FPDFText_LoadPage(page);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to read the selected text object.");
		}
		try
		{
			string text = ReadText(obj, num);
			Origin(page, out var left, out var top);
			PdfRect pdfRect = expected.Bounds;
			if (PdfiumNative.FPDFPageObj_GetBounds(obj, out var left2, out var bottom, out var right, out var top2) != 0)
			{
				pdfRect = new PdfRect((double)left2 - left, top - (double)top2, Math.Max(0f, right - left2), Math.Max(0f, top2 - bottom));
			}
			PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix);
			PdfiumNative.FPDFTextObj_GetFontSize(obj, out var size);
			List<PdfPoint> list = new List<PdfPoint>();
			List<PdfRect> list2 = new List<PdfRect>();
			StringBuilder stringBuilder = new StringBuilder();
			List<bool> list3 = new List<bool>();
			List<PdfPoint> list4 = new List<PdfPoint>();
			Dictionary<uint, double> widths = new Dictionary<uint, double>();
			nint font = PdfiumNative.FPDFTextObj_GetFont(obj);
			PdfPoint pdfPoint = new PdfPoint((double)matrix.e - left, top - (double)matrix.f);
			PdfPoint pdfPoint2 = new PdfPoint(0.0, 0.0);
			int i = 0;
			for (int num2 = PdfiumNative.FPDFText_CountChars(num); i < num2; i++)
			{
				if (PdfiumNative.FPDFText_GetTextObject(num, i) != obj)
				{
					continue;
				}
				uint num3 = PdfiumNative.FPDFText_GetUnicode(num, i);
				if (num3 != 0 && num3 <= 1114111 && PdfiumNative.FPDFText_GetCharOrigin(num, i, out var x, out var y) != 0)
				{
					string text2 = ((num3 > 65535) ? char.ConvertFromUtf32((int)num3) : new string((char)num3, 1));
					PdfPoint pdfPoint3 = new PdfPoint(x - left, top - y);
					PdfRect item = pdfRect;
					if (PdfiumNative.FPDFText_GetCharBox(num, i, out var left3, out var right2, out var bottom2, out var top3) != 0)
					{
						item = new PdfRect(left3 - left, top - top3, Math.Max(0.0, right2 - left3), Math.Max(0.0, top3 - bottom2));
					}
					stringBuilder.Append(text2);
					PdfPoint pdfPoint4 = Advance(num3);
					bool item2 = PdfiumNative.FPDFText_IsGenerated(num, i) != 0;
					string text3 = text2;
					for (int j = 0; j < text3.Length; j++)
					{
						_ = text3[j];
						list.Add(pdfPoint3);
						list2.Add(item);
						list3.Add(item2);
						list4.Add(pdfPoint4);
					}
					pdfPoint = pdfPoint3;
					pdfPoint2 = pdfPoint4;
				}
			}
			PdfPoint pdfPoint5 = new PdfPoint(pdfPoint.X + pdfPoint2.X, pdfPoint.Y + pdfPoint2.Y);
			string text4 = stringBuilder.ToString();
			if (text4 == text && list.Count == text.Length && !list3.Any((bool value) => value))
			{
				list.Add(pdfPoint5);
				return new PdfTextEditGeometry(text, list.ToArray(), list2.ToArray(), ExactMapping: true);
			}
			if (Plain(text4) == Plain(text))
			{
				List<PdfPoint> list5 = new List<PdfPoint>(text.Length + 1);
				List<PdfRect> list6 = new List<PdfRect>(text.Length);
				int num4 = 0;
				int num5 = 0;
				bool flag = false;
				PdfPoint item3 = pdfPoint5;
				while (num4 < text.Length)
				{
					if (!char.IsWhiteSpace(text[num4]))
					{
						for (; num5 < text4.Length && char.IsWhiteSpace(text4[num5]); num5++)
						{
						}
						list5.Add(list[num5]);
						list6.Add(list2[num5]);
						item3 = new PdfPoint(list[num5].X + list4[num5].X, list[num5].Y + list4[num5].Y);
						num4++;
						num5++;
						continue;
					}
					int num6 = num4;
					for (; num4 < text.Length && char.IsWhiteSpace(text[num4]); num4++)
					{
					}
					int num7 = num5;
					for (; num5 < text4.Length && char.IsWhiteSpace(text4[num5]); num5++)
					{
					}
					int num8 = num4 - num6;
					int num9 = num5 - num7;
					bool flag2 = num8 == num9;
					for (int num10 = num7; (num10 < num5) & flag2; num10++)
					{
						flag2 = !list3[num10];
					}
					if (flag2)
					{
						for (int num11 = num7; num11 < num5; num11++)
						{
							list5.Add(list[num11]);
							list6.Add(list2[num11]);
						}
						if (num9 > 0)
						{
							item3 = new PdfPoint(list[num5 - 1].X + list4[num5 - 1].X, list[num5 - 1].Y + list4[num5 - 1].Y);
						}
						continue;
					}
					flag = true;
					PdfPoint pdfPoint6 = ((num7 > 0) ? new PdfPoint(list[num7 - 1].X + list4[num7 - 1].X, list[num7 - 1].Y + list4[num7 - 1].Y) : new PdfPoint((double)matrix.e - left, top - (double)matrix.f));
					if (num9 > 0 && !list3[num7])
					{
						pdfPoint6 = list[num7];
					}
					PdfPoint pdfPoint7 = Advance(32u);
					PdfPoint pdfPoint8 = ((num5 < list.Count) ? list[num5] : new PdfPoint(pdfPoint6.X + pdfPoint7.X * (double)num8, pdfPoint6.Y + pdfPoint7.Y * (double)num8));
					if (num7 == 0 && num5 < list.Count)
					{
						pdfPoint6 = new PdfPoint(pdfPoint8.X - pdfPoint7.X * (double)num8, pdfPoint8.Y - pdfPoint7.Y * (double)num8);
					}
					for (int num12 = 0; num12 < num8; num12++)
					{
						double num13 = (double)num12 / (double)num8;
						PdfPoint item4 = new PdfPoint(pdfPoint6.X + (pdfPoint8.X - pdfPoint6.X) * num13, pdfPoint6.Y + (pdfPoint8.Y - pdfPoint6.Y) * num13);
						list5.Add(item4);
						list6.Add(new PdfRect(item4.X, item4.Y, 0.0, 0.0));
					}
					item3 = pdfPoint8;
				}
				list5.Add(item3);
				return new PdfTextEditGeometry(text, list5.ToArray(), list6.ToArray(), !flag && text4 == text);
			}
			list.Clear();
			list2.Clear();
			double num14 = Math.Sqrt(matrix.a * matrix.a + matrix.b * matrix.b);
			double num15 = ((num14 > 1E-09) ? (Math.Sqrt(pdfRect.Width * pdfRect.Width + pdfRect.Height * pdfRect.Height) / num14) : 0.0);
			for (int num16 = 0; num16 <= text.Length; num16++)
			{
				double num17 = num15 * (double)num16 / (double)Math.Max(1, text.Length);
				list.Add(new PdfPoint((double)matrix.e - left + (double)matrix.a * num17, top - (double)matrix.f - (double)matrix.b * num17));
				if (num16 < text.Length)
				{
					list2.Add(pdfRect);
				}
			}
			return new PdfTextEditGeometry(text, list.ToArray(), list2.ToArray(), ExactMapping: false);
			PdfPoint Advance(uint unicode)
			{
				if (!widths.TryGetValue(unicode, out var value))
				{
					float width = 0f;
					if (unicode != 0)
					{
						PdfiumNative.FPDFFont_GetGlyphWidth(font, unicode, size, out width);
					}
					value = (float.IsFinite(width) ? width : 0f);
					widths[unicode] = value;
				}
				return new PdfPoint((double)matrix.a * value, (double)(0f - matrix.b) * value);
			}
		}
		finally
		{
			PdfiumNative.FPDFText_ClosePage(num);
		}
		static string Plain(string value)
		{
			return new string(value.Where((char c) => !char.IsWhiteSpace(c)).ToArray());
		}
	}

	public static void Scale(PdfDocument document, int pageIndex, PdfContentObject expected, double factor)
	{
		Resize(document, pageIndex, expected, factor, factor);
	}

	public static void Resize(PdfDocument document, int pageIndex, PdfContentObject expected, double scaleX, double scaleY)
	{
		bool flag = !double.IsFinite(scaleX);
		if (!flag)
		{
			bool flag2 = ((scaleX < 0.05 || scaleX > 20.0));
			flag = flag2;
		}
		bool flag3 = flag || !double.IsFinite(scaleY);
		if (!flag3)
		{
			bool flag2 = ((scaleY < 0.05 || scaleY > 20.0));
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new ArgumentOutOfRangeException("scaleX");
		}
		if (expected.TextParts.Count > 1)
		{
			TransformTextLine(document, pageIndex, expected, scaleX, scaleY);
			return;
		}
		Mutate(document, pageIndex, expected, (nint page, nint obj) =>
		{
			Origin(page, out var left, out var top);
			double num = left + expected.Bounds.X;
			double num2 = top - expected.Bounds.Y;
			PdfiumNative.FPDFPageObj_Transform(obj, scaleX, 0.0, 0.0, scaleY, num * (1.0 - scaleX), num2 * (1.0 - scaleY));
			PdfiumNative.FPDFPageObj_TransformClipPath(obj, scaleX, 0.0, 0.0, scaleY, num * (1.0 - scaleX), num2 * (1.0 - scaleY));
		});
	}

	public static void Delete(PdfDocument document, int pageIndex, PdfContentObject expected)
	{
		if (expected.TextParts.Count > 1)
		{
			Mutate(document, pageIndex, expected.TextParts[0], (nint page, nint obj) =>
			{
				RemoveLineParts(page, expected.TextParts);
			});
			return;
		}
		Mutate(document, pageIndex, expected, (nint page, nint obj) =>
		{
			if (PdfiumNative.FPDFPage_RemoveObject(page, obj) == 0)
			{
				throw new IOException("The page object could not be removed.");
			}
			PdfiumNative.FPDFPageObj_Destroy(obj);
		});
	}

	public static void ReplaceText(PdfDocument document, int pageIndex, PdfContentObject expected, string text)
	{
		if (expected.Kind != PdfContentKind.Text)
		{
			throw new ArgumentException("The selected object is not text.");
		}
		if (string.IsNullOrWhiteSpace(text) || text.Length > 5000 || text.Any((char c) => char.IsControl(c)))
		{
			throw new ArgumentException("Enter one non-empty line of text (up to 5,000 characters).");
		}
		Mutate(document, pageIndex, expected, (nint page, nint obj) =>
		{
			ReplaceTextOnObject(page, obj, text);
		});
	}

	private static void ReplaceTextOnObject(nint page, nint obj, string text)
	{
		nint font = PdfiumNative.FPDFTextObj_GetFont(obj);
		ValidateSourceFont(page, font, text);
		nint num = PdfiumNative.FPDFText_LoadPage(page);
		if (num != IntPtr.Zero)
		{
			PdfiumNative.FPDFText_ClosePage(num);
		}
		if (PdfiumNative.FPDFText_SetText(obj, text) == 0)
		{
			throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", text);
		}
		num = PdfiumNative.FPDFText_LoadPage(page);
		try
		{
			if (num == IntPtr.Zero || !string.Equals(ReadEncodedText(obj, num), text, StringComparison.Ordinal))
			{
				throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", text);
			}
		}
		finally
		{
			if (num != IntPtr.Zero)
			{
				PdfiumNative.FPDFText_ClosePage(num);
			}
		}
	}

	public static void EditText(PdfDocument document, int pageIndex, PdfContentObject expected, string text, double fontSize, byte[]? replacementFont = null)
	{
		bool flag = !double.IsFinite(fontSize);
		if (!flag)
		{
			bool flag2 = ((fontSize < 1.0 || fontSize > 1000.0));
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("fontSize");
		}
		EditTextCore(document, pageIndex, expected, text, fontSize, replacementFont);
	}

	public static void EditTextAtPointSize(PdfDocument document, int pageIndex, PdfContentObject expected, string text, double pointSize, byte[]? replacementFont = null)
	{
		if (expected.TextLines.Count > 0)
		{
			EditParagraph(document, pageIndex, expected, text, pointSize, replacementFont);
		}
		else
		{
			EditTextCore(document, pageIndex, expected, text, IntrinsicTextSize(document, pageIndex, expected, pointSize), replacementFont);
		}
	}

	public static PdfTextEditGeometry EditTextAtPointSizeWithGeometry(PdfDocument document, int pageIndex, PdfContentObject expected, string text, double pointSize, byte[]? replacementFont = null)
	{
		if (expected.TextLines.Count > 0)
		{
			return EditParagraph(document, pageIndex, expected, text, pointSize, replacementFont);
		}
		PdfTextEditGeometry geometry = null;
		EditTextCore(document, pageIndex, expected, text, IntrinsicTextSize(document, pageIndex, expected, pointSize), replacementFont, (PdfTextEditGeometry result) =>
		{
			geometry = result;
		});
		return geometry ?? ReadTextGeometry(document, pageIndex, expected);
	}

	private static double IntrinsicTextSize(PdfDocument document, int pageIndex, PdfContentObject expected, double pointSize)
	{
		if (!double.IsFinite(pointSize) || pointSize <= 0.0)
		{
			throw new ArgumentOutOfRangeException("pointSize");
		}
		PdfContentObject pdfContentObject = ReadDetails(document, pageIndex, expected);
		if (pdfContentObject.Kind != PdfContentKind.Text)
		{
			throw new ArgumentException("The selected object is not text.");
		}
		bool flag = !(Math.Abs(pointSize - pdfContentObject.EffectiveFontSize) <= 1E-06);
		if (flag)
		{
			bool flag2 = ((pointSize < 1.0 || pointSize > 1000.0));
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("pointSize");
		}
		double num = ((pdfContentObject.FontSize != 0.0) ? (pdfContentObject.EffectiveFontSize / pdfContentObject.FontSize) : 0.0);
		if (!double.IsFinite(num) || num < 1E-09)
		{
			throw new InvalidOperationException("The selected text has an invalid placement matrix.");
		}
		double num2 = pointSize / num;
		if (!double.IsFinite(num2) || num2 > 100000000.0)
		{
			throw new ArgumentOutOfRangeException("pointSize");
		}
		return num2;
	}

	private static void EditTextCore(PdfDocument document, int pageIndex, PdfContentObject expected, string text, double fontSize, byte[]? replacementFont, Action<PdfTextEditGeometry>? captureGeometry = null, Action<nint>? afterEdit = null)
	{
		if (expected.Kind != PdfContentKind.Text)
		{
			throw new ArgumentException("The selected object is not text.");
		}
		if (string.IsNullOrWhiteSpace(text) || text.Length > 5000 || text.Any(char.IsControl))
		{
			throw new ArgumentException("Enter one non-empty line of text (up to 5,000 characters).");
		}
		if (expected.TextParts.Count > 1)
		{
			if (replacementFont == null && text == expected.Text && Math.Abs(fontSize - expected.FontSize) < 1E-06)
			{
				captureGeometry?.Invoke(ReadLineGeometry(document, pageIndex, expected));
				return;
			}
			EditTextCore(document, pageIndex, expected.TextParts[0], text, fontSize, replacementFont, captureGeometry, (nint page) =>
			{
				RemoveLineParts(page, expected.TextParts.Skip(1).ToArray());
			});
			return;
		}
		PdfContentObject pdfContentObject = ReadDetails(document, pageIndex, expected);
		bool contentChanged = text != pdfContentObject.Text;
		if (afterEdit == null && replacementFont == null && !contentChanged && Math.Abs(fontSize - pdfContentObject.FontSize) < 1E-06)
		{
			return;
		}
		Mutate(document, pageIndex, expected, (nint page, nint obj) =>
		{
			nint num = IntPtr.Zero;
			string text2 = text;
			try
			{
				if ((replacementFont == null) & contentChanged)
				{
					ReplaceTextOnObject(page, obj, text);
				}
				if (replacementFont != null)
				{
					if (!contentChanged)
					{
						nint num2 = PdfiumNative.FPDFText_LoadPage(page);
						if (num2 == IntPtr.Zero)
						{
							throw new IOException("Unable to read the selected text object.");
						}
						try
						{
							text2 = ReadEncodedText(obj, num2);
						}
						finally
						{
							PdfiumNative.FPDFText_ClosePage(num2);
						}
					}
					int num3 = replacementFont.Length;
					if ((num3 < 12 || num3 > 67108864))
					{
						throw new ArgumentException("Invalid replacement font.");
					}
					num = PdfiumNative.FPDFText_LoadFont(document.DocPtr, replacementFont, (uint)replacementFont.Length, 2, 1);
					if (num == IntPtr.Zero || PdfiumNative.FPDFTextObj_SetEmbeddedFont(obj, num) == 0)
					{
						throw new IOException("Unable to embed the selected font.");
					}
				}
				if (PdfiumNative.FPDFTextObj_SetFontSize(obj, (float)fontSize) == 0 || (replacementFont != null && PdfiumNative.FPDFText_SetText(obj, text2) == 0))
				{
					throw new IOException("The original font could not encode the replacement text.");
				}
				PdfiumNative.FPDFPageObj_Transform(obj, 1.0, 0.0, 0.0, 1.0, 0.0, 0.0);
				if (replacementFont != null)
				{
					nint num4 = PdfiumNative.FPDFText_LoadPage(page);
					try
					{
						if (num4 == IntPtr.Zero || ReadEncodedText(obj, num4) != text2)
						{
							throw new IOException("The original font could not encode the replacement text.");
						}
					}
					finally
					{
						if (num4 != IntPtr.Zero)
						{
							PdfiumNative.FPDFText_ClosePage(num4);
						}
					}
				}
				afterEdit?.Invoke(page);
				captureGeometry?.Invoke(ReadTextGeometryOnObject(page, obj, expected));
			}
			finally
			{
				if (num != IntPtr.Zero)
				{
					PdfiumNative.FPDFFont_Close(num);
				}
			}
		});
	}

	public static void ReplaceImage(PdfDocument document, int pageIndex, PdfContentObject expected, byte[] bgra, int width, int height)
	{
		if (expected.Kind != PdfContentKind.Image)
		{
			throw new ArgumentException("The selected object is not an image.");
		}
		checked
		{
			if (width <= 0 || height <= 0 || bgra.Length != width * height * 4)
			{
				throw new ArgumentException("Invalid replacement image.");
			}
			Mutate(document, pageIndex, expected, (nint page, nint obj) =>
			{
				RejectPossiblySharedImage(document, pageIndex, page, obj);
				GCHandle gCHandle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
				nint num = IntPtr.Zero;
				try
				{
					num = PdfiumNative.FPDFBitmap_CreateEx(width, height, 4, gCHandle.AddrOfPinnedObject(), width * 4);
					if (num == IntPtr.Zero || PdfiumNative.FPDFImageObj_SetBitmap(page, 0, obj, num) == 0)
					{
						throw new IOException("The replacement image could not be embedded.");
					}
				}
				finally
				{
					if (num != IntPtr.Zero)
					{
						PdfiumNative.FPDFBitmap_Destroy(num);
					}
					gCHandle.Free();
				}
			});
		}
	}

	private static void RejectPossiblySharedImage(PdfDocument document, int pageIndex, nint selectedPage, nint selectedObject)
	{
		ulong size = PdfiumNative.FPDFImageObj_GetImageDataRaw(selectedObject, null, 0uL);
		if (size == 0L || size > 33554432 || document.PageCount > 1000)
		{
			throw new InvalidOperationException("Image replacement safety could not be verified within the scan budget. Insert an image annotation instead.");
		}
		byte[] array = new byte[(uint)size];
		if (PdfiumNative.FPDFImageObj_GetImageDataRaw(selectedObject, array, size) != size)
		{
			throw new IOException("Unable to inspect the original image resource.");
		}
		byte[] hash = SHA256.HashData(array);
		int visited = 0;
		long examinedBytes = (long)size;
		for (int i = 0; i < document.PageCount; i++)
		{
			nint num = ((i == pageIndex) ? selectedPage : document.OpenPage(i));
			if (num == IntPtr.Zero)
			{
				throw new IOException("Unable to inspect the original image resource.");
			}
			try
			{
				int j = 0;
				for (int num2 = PdfiumNative.FPDFPage_CountObjects(num); j < num2; j++)
				{
					Visit(PdfiumNative.FPDFPage_GetObject(num, j), 0);
				}
			}
			finally
			{
				if (i != pageIndex)
				{
					PdfiumNative.FPDF_ClosePage(num);
				}
			}
		}
		void Visit(nint obj, int depth)
		{
			if (++visited > 500000 || depth > 32)
			{
				throw new InvalidOperationException("Image replacement safety could not be verified within the scan budget. Insert an image annotation instead.");
			}
			if (obj != selectedObject)
			{
				switch (PdfiumNative.FPDFPageObj_GetType(obj))
				{
				case 5:
				{
					for (ulong num3 = 0uL; num3 < (ulong)PdfiumNative.FPDFFormObj_CountObjects(obj); num3++)
					{
						Visit(PdfiumNative.FPDFFormObj_GetObject(obj, num3), depth + 1);
					}
					break;
				}
				case 3:
					if (PdfiumNative.FPDFImageObj_GetImageDataRaw(obj, null, 0uL) == size)
					{
						examinedBytes += (long)size;
						if (examinedBytes > 134217728)
						{
							throw new InvalidOperationException("Image replacement safety could not be verified within the scan budget. Insert an image annotation instead.");
						}
						byte[] array2 = new byte[(uint)size];
						if (PdfiumNative.FPDFImageObj_GetImageDataRaw(obj, array2, size) != size)
						{
							throw new IOException("Unable to inspect the original image resource.");
						}
						if (((ReadOnlySpan<byte>)hash.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)SHA256.HashData(array2)))
						{
							throw new InvalidOperationException("This image may share its source resource with another image instance. Replacing it could change other artwork; insert an image annotation instead.");
						}
					}
					break;
				}
			}
		}
	}

	private static void Mutate(PdfDocument document, int pageIndex, PdfContentObject expected, Action<nint, nint> action)
	{
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to load the content-editing page.");
		}
		try
		{
			action(num, Resolve(num, expected));
			if (PdfiumNative.FPDFPage_GenerateContent(num) == 0)
			{
				throw new IOException("The edited content could not be written.");
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
		document.InvalidatePageHandle();
	}

	private static nint Resolve(nint page, PdfContentObject expected)
	{
		PdfRect bounds = expected.Bounds;
		if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) || bounds.Width < 0.0 || bounds.Height < 0.0)
		{
			throw new ArgumentException("Invalid page object bounds.");
		}
		int num = PdfiumNative.FPDFPage_CountObjects(page);
		if (expected.Index < 0 || expected.Index >= num)
		{
			throw new InvalidOperationException("The selected page object has changed.");
		}
		nint num2 = PdfiumNative.FPDFPage_GetObject(page, expected.Index);
		if (num2 == IntPtr.Zero || Kind(PdfiumNative.FPDFPageObj_GetType(num2)) != expected.Kind)
		{
			throw new InvalidOperationException("The selected page object has changed.");
		}
		return num2;
	}

	private static string ReadText(nint obj, nint textPage)
	{
		ulong num = PdfiumNative.FPDFTextObj_GetText(obj, textPage, Array.Empty<ushort>(), 0uL);
		if (num == 0L || num > 2000000)
		{
			return "";
		}
		ushort[] array = new ushort[(uint)((num + 1) / 2)];
		if (PdfiumNative.FPDFTextObj_GetText(obj, textPage, array, num) == 0L)
		{
			return "";
		}
		int num2 = Array.IndexOf(array, (ushort)0);
		if (num2 < 0)
		{
			num2 = array.Length;
		}
		return new string((from c in array.AsSpan(0, num2).ToArray()
			select (char)c).ToArray());
	}

	private static string ReadEncodedText(nint obj, nint textPage)
	{
		StringBuilder stringBuilder = new StringBuilder();
		int i = 0;
		for (int num = PdfiumNative.FPDFText_CountChars(textPage); i < num; i++)
		{
			if (PdfiumNative.FPDFText_GetTextObject(textPage, i) == obj && PdfiumNative.FPDFText_IsGenerated(textPage, i) == 0)
			{
				uint num2 = PdfiumNative.FPDFText_GetUnicode(textPage, i);
				if (num2 > 1114111)
				{
					return "\0";
				}
				stringBuilder.Append((num2 > 65535) ? char.ConvertFromUtf32((int)num2) : new string((char)num2, 1));
			}
		}
		return stringBuilder.ToString();
	}

	private static void Origin(nint page, out double left, out double top)
	{
		if (!PdfiumNative.FPDFPage_GetMediaBox(page, out var left2, out var _, out var _, out var top2))
		{
			throw new IOException("Invalid page MediaBox.");
		}
		left = left2;
		top = top2;
	}

	private static PdfContentKind Kind(int kind)
	{
		return kind switch
		{
			1 => PdfContentKind.Text, 
			3 => PdfContentKind.Image, 
			2 => PdfContentKind.Path, 
			5 => PdfContentKind.Group, 
			4 => PdfContentKind.Shading, 
			_ => PdfContentKind.Other, 
		};
	}

	private static void ValidateSourceFont(nint page, nint font, string text)
	{
		if (text.EnumerateRunes().Any((Rune r) => r.Value > 65535))
		{
			throw new InvalidOperationException("Supplementary-plane characters are not supported by this text editor.");
		}
		if (font == IntPtr.Zero)
		{
			throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", text);
		}
		HashSet<int> hashSet = new HashSet<int>();
		nint num = PdfiumNative.FPDFText_LoadPage(page);
		try
		{
			int num2 = 0;
			for (int num3 = ((num != IntPtr.Zero) ? PdfiumNative.FPDFText_CountChars(num) : 0); num2 < num3; num2++)
			{
				nint num4 = PdfiumNative.FPDFText_GetTextObject(num, num2);
				if (num4 != IntPtr.Zero && PdfiumNative.FPDFTextObj_GetFont(num4) == font && PdfiumNative.FPDFText_HasUnicodeMapError(num, num2) == 0)
				{
					hashSet.Add((int)PdfiumNative.FPDFText_GetUnicode(num, num2));
				}
			}
		}
		finally
		{
			if (num != IntPtr.Zero)
			{
				PdfiumNative.FPDFText_ClosePage(num);
			}
		}
		byte[] array = null;
		if (PdfiumNative.FPDFFont_GetFontData(font, null, 0u, out var required) != 0 && required >= 12 && required <= 67108864)
		{
			array = new byte[(uint)required];
			if (PdfiumNative.FPDFFont_GetFontData(font, array, required, out var required2) == 0 || required2 != required)
			{
				array = null;
			}
		}
		StringBuilder stringBuilder = new StringBuilder();
		bool flag = false;
		foreach (Rune item in text.EnumerateRunes().Distinct())
		{
			int value = item.Value;
			bool flag2 = ((value == 10 || value == 13));
			if (!flag2 && !hashSet.Contains(item.Value))
			{
				bool? flag3 = ((array == null) ? ((bool?)null) : FontGlyphCoverage.Contains(array, item.Value));
				if (flag3 != true)
				{
					stringBuilder.Append(item.ToString());
					flag |= flag3 == false;
				}
			}
		}
		if (stringBuilder.Length > 0)
		{
			throw new PdfTextFontException(flag ? "The original font is missing the requested glyphs." : "The original font cannot reliably encode the requested characters.", stringBuilder.ToString());
		}
	}

	private static ParagraphFont[] ParagraphFonts(nint page, PdfContentObject block, IReadOnlyDictionary<int, nint> originals, string input, nint replacement, nint spacingFont)
	{
		PdfContentObject pdfContentObject = ((block.TextParts.Count > 0) ? block.TextParts[0] : block);
		ParagraphFont element = new ParagraphFont((replacement != IntPtr.Zero) ? replacement : PdfiumNative.FPDFTextObj_GetFont(originals[pdfContentObject.Index]), 0.0);
		ParagraphFont[] array = Enumerable.Repeat(element, input.Length).ToArray();
		if (replacement != IntPtr.Zero)
		{
			for (int i = 0; i < input.Length; i++)
			{
				if (input[i] == ' ' && spacingFont != IntPtr.Zero)
				{
					array[i] = new ParagraphFont(spacingFont, 0.0, replacement);
				}
			}
			return array;
		}
		ParagraphFont[] array2 = Enumerable.Repeat(element, block.Text.Length).ToArray();
		List<ParagraphFont> list = new List<ParagraphFont>();
		int num = 0;
		IReadOnlyList<PdfContentObject> readOnlyList2;
		if (block.TextLines.Count <= 0)
		{
			IReadOnlyList<PdfContentObject> readOnlyList = new PdfContentObject[1] { block };
			readOnlyList2 = readOnlyList;
		}
		else
		{
			readOnlyList2 = block.TextLines;
		}
		IReadOnlyList<PdfContentObject> readOnlyList3 = readOnlyList2;
		for (int j = 0; j < readOnlyList3.Count; j++)
		{
			PdfContentObject pdfContentObject2 = readOnlyList3[j];
			PdfTextPlacement textPlacement = pdfContentObject2.TextPlacement;
			double num2 = Math.Sqrt(textPlacement.DownAxis.X * textPlacement.DownAxis.X + textPlacement.DownAxis.Y * textPlacement.DownAxis.Y);
			IReadOnlyList<PdfContentObject> readOnlyList4;
			if (pdfContentObject2.TextParts.Count <= 0)
			{
				IReadOnlyList<PdfContentObject> readOnlyList = new PdfContentObject[1] { pdfContentObject2 };
				readOnlyList4 = readOnlyList;
			}
			else
			{
				readOnlyList4 = pdfContentObject2.TextParts;
			}
			IReadOnlyList<PdfContentObject> readOnlyList5 = readOnlyList4;
			string text;
			for (int k = 0; k < readOnlyList5.Count; k++)
			{
				PdfContentObject pdfContentObject3 = readOnlyList5[k];
				PdfPoint baseline = pdfContentObject3.TextPlacement.Baseline;
				double value = ((baseline.X - textPlacement.Baseline.X) * textPlacement.DownAxis.X + (baseline.Y - textPlacement.Baseline.Y) * textPlacement.DownAxis.Y) / num2;
				ParagraphFont style = new ParagraphFont(PdfiumNative.FPDFTextObj_GetFont(originals[pdfContentObject3.Index]), Math.Round(value, 4));
				if (!list.Any((ParagraphFont f) => f.Font == style.Font))
				{
					list.Add(style);
				}
				if (k > 0 && LineSpace(readOnlyList5[k - 1], pdfContentObject3) && num < array2.Length)
				{
					array2[num++] = style;
				}
				text = pdfContentObject3.Text;
				for (int num3 = 0; num3 < text.Length; num3++)
				{
					_ = text[num3];
					if (num < array2.Length)
					{
						array2[num++] = style;
					}
				}
			}
			if (j >= readOnlyList3.Count - 1)
			{
				continue;
			}
			text = ParagraphGlue(pdfContentObject2, readOnlyList3[j + 1]);
			for (int num3 = 0; num3 < text.Length; num3++)
			{
				_ = text[num3];
				if (num < array2.Length)
				{
					array2[num++] = list[list.Count - 1];
				}
			}
		}
		if (num != block.Text.Length)
		{
			throw new IOException("The paragraph's source-font ranges could not be mapped safely.");
		}
		Dictionary<nint, HashSet<int>> known = list.Select((ParagraphFont f) => f.Font).Distinct().ToDictionary((nint f) => f, (nint _) => new HashSet<int>());
		nint num4 = PdfiumNative.FPDFText_LoadPage(page);
		try
		{
			int num5 = 0;
			for (int num6 = ((num4 != IntPtr.Zero) ? PdfiumNative.FPDFText_CountChars(num4) : 0); num5 < num6; num5++)
			{
				nint num7 = PdfiumNative.FPDFText_GetTextObject(num4, num5);
				if (num7 != IntPtr.Zero && PdfiumNative.FPDFText_HasUnicodeMapError(num4, num5) == 0 && known.TryGetValue(PdfiumNative.FPDFTextObj_GetFont(num7), out var value2))
				{
					value2.Add((int)PdfiumNative.FPDFText_GetUnicode(num4, num5));
				}
			}
		}
		finally
		{
			if (num4 != IntPtr.Zero)
			{
				PdfiumNative.FPDFText_ClosePage(num4);
			}
		}
		Dictionary<nint, byte[]?> programs = new Dictionary<nint, byte[]>();
		Dictionary<(nint, string), bool> supported = new Dictionary<(nint, string), bool>();
		int num8;
		for (num8 = 0; num8 < block.Text.Length && num8 < input.Length && block.Text[num8] == input[num8]; num8++)
		{
		}
		int num9 = block.Text.Length;
		int num10 = input.Length;
		while (num9 > num8 && num10 > num8 && block.Text[num9 - 1] == input[num10 - 1])
		{
			num9--;
			num10--;
		}
		int[] array3 = StringInfo.ParseCombiningCharacters(input);
		for (int num11 = 0; num11 < array3.Length; num11++)
		{
			int num12 = array3[num11];
			int num13 = ((num11 + 1 < array3.Length) ? array3[num11 + 1] : input.Length);
			int num3 = num12;
			string element2 = input.Substring(num3, num13 - num3);
			int value3;
			if (num12 < num8)
			{
				value3 = num12;
			}
			else
			{
				value3 = ((num12 >= num10) ? (num12 + num9 - num10) : num8);
			}
			ParagraphFont paragraphFont = array2[Math.Clamp(value3, 0, array2.Length - 1)];
			string text = element2;
			bool flag = ((text == "\n" || text == "\r"));
			ParagraphFont paragraphFont2 = ((flag || Supports(paragraphFont.Font, element2)) ? paragraphFont : list.FirstOrDefault((ParagraphFont f) => Supports(f.Font, element2)));
			if (element2 == " " && spacingFont != IntPtr.Zero)
			{
				nint num14 = (paragraphFont2 ?? paragraphFont).Font;
				if (PdfiumNative.FPDFFont_GetGlyphWidth(num14, 32u, 12f, out var width) == 0 || width <= 0f)
				{
					num14 = IntPtr.Zero;
				}
				paragraphFont2 = new ParagraphFont(spacingFont, 0.0, num14);
			}
			if (paragraphFont2 == null)
			{
				throw new PdfTextFontException("The original paragraph fonts are missing the requested glyphs.", element2);
			}
			for (int num15 = num12; num15 < num13; num15++)
			{
				array[num15] = paragraphFont2;
			}
		}
		return array;
		bool Supports(nint font, string text2)
		{
			if (supported.TryGetValue((font, text2), out var value4))
			{
				return value4;
			}
			if (!programs.TryGetValue(font, out byte[] program))
			{
				program = null;
				if (PdfiumNative.FPDFFont_GetFontData(font, null, 0u, out var required) != 0 && required >= 12 && required <= 67108864)
				{
					program = new byte[(uint)required];
					if (PdfiumNative.FPDFFont_GetFontData(font, program, required, out var required2) == 0 || required2 != required)
					{
						program = null;
					}
				}
				programs[font] = program;
			}
			return supported[(font, text2)] = text2.EnumerateRunes().All((Rune r) => known[font].Contains(r.Value) || (program != null && FontGlyphCoverage.Contains(program, r.Value) == true));
		}
	}

	private static string ParagraphGlue(PdfContentObject left, PdfContentObject right)
	{
		if (left.Text.Length != 0 && right.Text.Length != 0)
		{
			string text = left.Text;
			if (!char.IsWhiteSpace(text[text.Length - 1]) && !char.IsWhiteSpace(right.Text[0]))
			{
				string text2 = left.Text;
				if (text2[text2.Length - 1] < '⺀' || right.Text[0] < '⺀')
				{
					return " ";
				}
				return "";
			}
		}
		return "";
	}

	private static string ParagraphText(IReadOnlyList<PdfContentObject> lines)
	{
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = 0; i < lines.Count; i++)
		{
			if (i > 0)
			{
				stringBuilder.Append(ParagraphGlue(lines[i - 1], lines[i]));
			}
			stringBuilder.Append(lines[i].Text);
		}
		return stringBuilder.ToString();
	}

	private static bool TextRuleBetween(PdfContentObject a, PdfContentObject b, IReadOnlyList<PdfContentObject> objects, bool rows)
	{
		double num = Math.Min(a.Bounds.X, b.Bounds.X);
		double num2 = Math.Max(a.Bounds.X + a.Bounds.Width, b.Bounds.X + b.Bounds.Width);
		double num3 = Math.Min(a.Bounds.Y, b.Bounds.Y);
		double num4 = Math.Max(a.Bounds.Y + a.Bounds.Height, b.Bounds.Y + b.Bounds.Height);
		bool flag = a.TextPlacement == null || Math.Abs(a.TextPlacement.XAxis.X) >= Math.Abs(a.TextPlacement.XAxis.Y);
		bool flag2 = rows == flag;
		foreach (PdfContentObject item in objects.Where((PdfContentObject o) => o.Kind == PdfContentKind.Path))
		{
			PdfRect bounds = item.Bounds;
			if (flag2 && bounds.Height <= 0.8 && bounds.Width >= Math.Min(a.Bounds.Width, b.Bounds.Width) * 0.7 && bounds.Y > Math.Min(a.Bounds.Y + a.Bounds.Height, b.Bounds.Y + b.Bounds.Height) - 0.2 && bounds.Y < Math.Max(a.Bounds.Y, b.Bounds.Y) + 0.2 && bounds.X < num2 && bounds.X + bounds.Width > num)
			{
				return true;
			}
			if (!flag2 && bounds.Width <= 0.8 && bounds.Height >= Math.Min(a.Bounds.Height, b.Bounds.Height) * 0.7 && bounds.X > Math.Min(a.Bounds.X + a.Bounds.Width, b.Bounds.X + b.Bounds.Width) - 0.2 && bounds.X < Math.Max(a.Bounds.X, b.Bounds.X) + 0.2 && bounds.Y < num4 && bounds.Y + bounds.Height > num3)
			{
				return true;
			}
		}
		return false;
	}

	private static IReadOnlyList<PdfContentObject> MergeParagraphs(IReadOnlyList<PdfContentObject> objects, Dictionary<int, TextLineStyle> styles, IReadOnlyList<PdfContentObject> rules, IReadOnlyList<PdfContentObject> paint)
	{
		List<PdfContentObject> list = objects.Where((PdfContentObject o) => o.Kind != PdfContentKind.Text || o.TextPlacement == null || !styles.ContainsKey(o.Index)).ToList();
		PdfContentObject[] source = objects.Where((PdfContentObject o) => o.Kind == PdfContentKind.Text && o.TextPlacement != null && styles.ContainsKey(o.Index)).ToArray();
		HashSet<int> used = new HashSet<int>();
		foreach (PdfContentObject item in source.OrderBy((PdfContentObject o) =>
		{
			PdfTextPlacement textPlacement = o.TextPlacement;
			return (textPlacement.Baseline.X * textPlacement.DownAxis.X + textPlacement.Baseline.Y * textPlacement.DownAxis.Y) / Math.Sqrt(textPlacement.DownAxis.X * textPlacement.DownAxis.X + textPlacement.DownAxis.Y * textPlacement.DownAxis.Y);
		}).ThenBy((PdfContentObject o) => o.Index))
		{
			if (!used.Add(item.Index))
			{
				continue;
			}
			List<PdfContentObject> lines = new List<PdfContentObject> { item };
			PdfTextPlacement p = item.TextPlacement;
			double norm = Math.Sqrt(p.DownAxis.X * p.DownAxis.X + p.DownAxis.Y * p.DownAxis.Y);
			double size = item.EffectiveFontSize;
			double num = 0.0;
			if (Prose(item) && styles.TryGetValue(item.Index, out TextLineStyle style))
			{
				while (lines.Count < 128)
				{
					List<PdfContentObject> list2 = lines;
					PdfContentObject last = list2[list2.Count - 1];
					double lastDown = Down(last);
					(PdfContentObject, double, double)[] array = (from o in source
						where !used.Contains(o.Index) && styles.TryGetValue(o.Index, out TextLineStyle value) && value == style && (Prose(o) || (lines.Count >= 2 && ProseTail(o)))
						select (Item: o, Down: Down(o), Along: Along(p, o.TextPlacement.Baseline)) into o
						where o.Down - lastDown >= size * 0.9 && o.Down - lastDown <= size * 1.85 && Math.Abs(o.Along) <= size * 0.4
						orderby o.Down
						select o).ToArray();
					if (array.Length == 0 || (array.Length > 1 && Math.Abs(array[1].Item2 - array[0].Item2) < size * 0.25))
					{
						break;
					}
					(PdfContentObject Item, double Down, double Along) candidate = array[0];
					double num2 = candidate.Down - lastDown;
					if ((num > 0.0 && Math.Abs(num2 - num) > num * 0.18) || TextRuleBetween(last, candidate.Item, rules, rows: true) || InterleavedTextPaint(lines, candidate.Item, paint))
					{
						break;
					}
					double l = Math.Min(last.Bounds.X, candidate.Item.Bounds.X);
					double r = Math.Max(last.Bounds.X + last.Bounds.Width, candidate.Item.Bounds.X + candidate.Item.Bounds.Width);
					if (source.Any((PdfContentObject o) => o.Index != last.Index && o.Index != candidate.Item.Index && !used.Contains(o.Index) && o.Bounds.Y > last.Bounds.Y + last.Bounds.Height * 0.4 && o.Bounds.Y < candidate.Item.Bounds.Y && o.Bounds.X < r && o.Bounds.X + o.Bounds.Width > l))
					{
						break;
					}
					lines.Add(candidate.Item);
					used.Add(candidate.Item.Index);
					num = ((num == 0.0) ? num2 : ((num + num2) / 2.0));
					if (!Prose(candidate.Item) || lines.Sum((PdfContentObject o) => o.Text.Length) > 4800)
					{
						break;
					}
				}
			}
			PdfContentObject[] textParts = lines.SelectMany((PdfContentObject o) => (o.TextParts.Count <= 0) ? new PdfContentObject[1] { o } : o.TextParts).ToArray();
			double num3 = lines.Min((PdfContentObject o) => o.Bounds.X);
			double num4 = lines.Min((PdfContentObject o) => o.Bounds.Y);
			double num5 = lines.Max((PdfContentObject o) => o.Bounds.X + o.Bounds.Width);
			double num6 = lines.Max((PdfContentObject o) => o.Bounds.Y + o.Bounds.Height);
			double val = lines.Max((PdfContentObject o) => Along(p, o.TextPlacement.Baseline) + o.TextPlacement.InkWidth * Math.Sqrt(o.TextPlacement.XAxis.X * o.TextPlacement.XAxis.X + o.TextPlacement.XAxis.Y * o.TextPlacement.XAxis.Y));
			list.Add(item with
			{
				Text = ParagraphText(lines),
				TextLines = lines,
				TextParts = textParts,
				Bounds = new PdfRect(num3, num4, num5 - num3, num6 - num4),
				TextBlockWidth = Math.Max(size, val),
				TextLineHeight = ((num > 0.0) ? num : (size * 1.25))
			});
			double Down(PdfContentObject item)
			{
				return ((item.TextPlacement.Baseline.X - p.Baseline.X) * p.DownAxis.X + (item.TextPlacement.Baseline.Y - p.Baseline.Y) * p.DownAxis.Y) / norm;
			}
		}
		return list.OrderBy((PdfContentObject o) => o.Index).ToArray();
		static bool Prose(PdfContentObject line)
		{
			if (line.Text.Trim().Length < 12)
			{
				return line.Text.Count((char c) => c > '⺀') >= 6;
			}
			return true;
		}
		static bool ProseTail(PdfContentObject line)
		{
			if (line.Text.Trim().Length >= 3)
			{
				if (!line.Text.Any(char.IsLower))
				{
					return line.Text.Count((char c) => c > '⺀') >= 2;
				}
				return true;
			}
			return false;
		}
	}

	private static PdfTextEditGeometry ReadParagraphGeometry(PdfDocument doc, int page, PdfContentObject block)
	{
		List<PdfPoint> list = new List<PdfPoint>();
		List<PdfRect> list2 = new List<PdfRect>();
		List<PdfTextVisualLine> list3 = new List<PdfTextVisualLine>();
		int num = 0;
		bool flag = true;
		for (int i = 0; i < block.TextLines.Count; i++)
		{
			PdfContentObject pdfContentObject = block.TextLines[i];
			PdfTextEditGeometry pdfTextEditGeometry = ReadTextGeometry(doc, page, pdfContentObject);
			flag &= pdfTextEditGeometry.ExactMapping;
			for (int j = 0; j < pdfContentObject.Text.Length; j++)
			{
				list.Add(pdfTextEditGeometry.Carets[Math.Min(j, pdfTextEditGeometry.Carets.Count - 1)]);
				list2.Add((j < pdfTextEditGeometry.CharacterBounds.Count) ? pdfTextEditGeometry.CharacterBounds[j] : pdfContentObject.Bounds);
			}
			int start = num;
			int length = pdfContentObject.Text.Length;
			PdfPoint baseline = pdfTextEditGeometry.Carets[0];
			IReadOnlyList<PdfPoint> carets = pdfTextEditGeometry.Carets;
			list3.Add(new PdfTextVisualLine(start, length, baseline, carets[carets.Count - 1]));
			num += pdfContentObject.Text.Length;
			if (i < block.TextLines.Count - 1)
			{
				string text = ParagraphGlue(pdfContentObject, block.TextLines[i + 1]);
				for (int k = 0; k < text.Length; k++)
				{
					_ = text[k];
					IReadOnlyList<PdfPoint> carets2 = pdfTextEditGeometry.Carets;
					list.Add(carets2[carets2.Count - 1]);
					IReadOnlyList<PdfPoint> carets3 = pdfTextEditGeometry.Carets;
					double x = carets3[carets3.Count - 1].X;
					IReadOnlyList<PdfPoint> carets4 = pdfTextEditGeometry.Carets;
					list2.Add(new PdfRect(x, carets4[carets4.Count - 1].Y, 0.0, 0.0));
					num++;
				}
			}
			else
			{
				IReadOnlyList<PdfPoint> carets5 = pdfTextEditGeometry.Carets;
				list.Add(carets5[carets5.Count - 1]);
			}
		}
		return new PdfTextEditGeometry(block.Text, list, list2, flag)
		{
			Lines = list3
		};
	}

	private static PdfTextEditGeometry EditParagraph(PdfDocument document, int pageIndex, PdfContentObject block, string input, double pointSize, byte[]? replacementFont)
	{
		string text = input.Replace("\r\n", "\n").Replace('\r', '\n');
		if (text.Length > 5000 || string.IsNullOrWhiteSpace(text) || text.Any((char c2) => char.IsControl(c2) && c2 != '\n'))
		{
			throw new ArgumentException("Enter valid paragraph text (up to 5,000 characters).");
		}
		if (!double.IsFinite(pointSize) || pointSize <= 0.0 || (pointSize > 1000.0 && Math.Abs(pointSize - block.EffectiveFontSize) > 1E-05))
		{
			throw new ArgumentOutOfRangeException("pointSize");
		}
		if (!block.ReflowText && replacementFont == null && text == block.Text && Math.Abs(pointSize - block.EffectiveFontSize) < 1E-05)
		{
			return ReadParagraphGeometry(document, pageIndex, block);
		}
		nint page = document.OpenPage(pageIndex);
		if (page == IntPtr.Zero)
		{
			throw new IOException("Unable to load the content-editing page.");
		}
		nint num = IntPtr.Zero;
		nint num2 = IntPtr.Zero;
		List<nint> list = new List<nint>();
		try
		{
			IReadOnlyList<PdfContentObject> readOnlyList2;
			if (block.TextParts.Count <= 0)
			{
				IReadOnlyList<PdfContentObject> readOnlyList = new PdfContentObject[1] { block };
				readOnlyList2 = readOnlyList;
			}
			else
			{
				readOnlyList2 = block.TextParts;
			}
			IReadOnlyList<PdfContentObject> source = readOnlyList2;
			nint[] originals = source.Select((PdfContentObject o) => Resolve(page, o)).ToArray();
			nint num3 = originals[0];
			PdfiumNative.FPDFTextObj_GetFont(num3);
			if (replacementFont != null)
			{
				string text2 = string.Concat(from rune in (from rune in text.EnumerateRunes()
						where rune.Value != 10
						select rune).Distinct()
					where FontGlyphCoverage.Contains(replacementFont, rune.Value) != true
					select rune.ToString());
				if (text2.Length > 0)
				{
					throw new PdfTextFontException("The selected font is missing the requested glyphs.", text2);
				}
				num = PdfiumNative.FPDFText_LoadFont(document.DocPtr, replacementFont, (uint)replacementFont.Length, 2, 1);
				if (num == IntPtr.Zero)
				{
					throw new IOException("Unable to embed the selected font.");
				}
			}
			PdfiumNative.FPDFPageObj_GetMatrix(num3, out var matrix);
			PdfiumNative.FPDFPageObj_GetFillColor(num3, out var r, out var g, out var b, out var a);
			PdfTextPlacement placement = block.TextPlacement;
			double nx = Math.Sqrt(placement.XAxis.X * placement.XAxis.X + placement.XAxis.Y * placement.XAxis.Y);
			double ny = Math.Sqrt(placement.DownAxis.X * placement.DownAxis.X + placement.DownAxis.Y * placement.DownAxis.Y);
			double intrinsic = pointSize / ny;
			double leading = block.TextLineHeight * pointSize / Math.Max(1E-05, block.EffectiveFontSize);
			double num4 = Math.Max(pointSize, block.TextBlockWidth);
			if (text.Contains(' '))
			{
				num2 = PdfiumNative.FPDFText_LoadStandardFont(document.DocPtr, "Helvetica");
			}
			ParagraphFont[] fontStyles = ParagraphFonts(page, block, source.Select((PdfContentObject leaf, int i) => (Index: leaf.Index, Object: originals[i])).ToDictionary(((int Index, nint Object) x) => x.Index, ((int Index, nint Object) x) => x.Object), text, num, num2);
			Dictionary<(nint, string), double> widths = new Dictionary<(nint, string), double>();
			List<LayoutRun> list2 = new List<LayoutRun>();
			int num5 = 0;
			int num6 = 0;
			string[] array = text.Split('\n');
			foreach (string text3 in array)
			{
				int[] array2 = StringInfo.ParseCombiningCharacters(text3);
				int num8 = 0;
				if (array2.Length == 0)
				{
					if (num6 >= 1000)
					{
						throw new InvalidOperationException("The paragraph exceeds 1,000 visual lines.");
					}
					list2.Add(new LayoutRun(num5, 0, "", Baseline(num6++)));
					num5++;
					continue;
				}
				while (num8 < array2.Length)
				{
					int num9 = num8;
					int num10 = -1;
					double num11 = 0.0;
					int num13;
					while (num9 < array2.Length)
					{
						int num12 = ((num9 + 1 < array2.Length) ? array2[num9 + 1] : text3.Length);
						num13 = array2[num9];
						string text4 = text3.Substring(num13, num12 - num13);
						double num14 = Measure(text4, num5 + array2[num9]);
						if (num11 + num14 > num4 + 0.01 && num9 > num8)
						{
							break;
						}
						num11 += num14;
						num9++;
						bool flag = char.IsWhiteSpace(text4, 0);
						if (!flag)
						{
							char c = text4[0];
							bool flag2 = ((c == '-' || c == '/'));
							flag = flag2;
						}
						if (flag || text4[0] >= '⺀')
						{
							num10 = num9;
						}
					}
					if (num9 < array2.Length && num10 > num8)
					{
						num9 = num10;
					}
					if (num9 < array2.Length && num9 - num8 > 1 && ("，。；：！？、）》】」』…".Contains(text3[array2[num9]]) || "（《【「『".Contains(text3[array2[num9 - 1]])))
					{
						num9--;
					}
					int num15 = array2[num8];
					int num16 = ((num9 < array2.Length) ? array2[num9] : text3.Length);
					int start = num5 + num15;
					int length = num16 - num15;
					num13 = num15;
					list2.Add(new LayoutRun(start, length, text3.Substring(num13, num16 - num13), Baseline(num6++)));
					num8 = num9;
					if (num6 > 1000)
					{
						throw new InvalidOperationException("The paragraph exceeds 1,000 visual lines.");
					}
				}
				num5 += text3.Length + 1;
			}
			Origin(page, out var left, out var top);
			List<(LayoutRun, nint, int, int)> list3 = new List<(LayoutRun, nint, int, int)>();
			foreach (LayoutRun item in list2)
			{
				if (item.Length == 0)
				{
					list3.Add((item, IntPtr.Zero, item.Start, 0));
					continue;
				}
				double num17 = 0.0;
				int num18 = 0;
				while (num18 < item.Length)
				{
					ParagraphFont paragraphFont = fontStyles[item.Start + num18];
					int num19;
					for (num19 = num18 + 1; num19 < item.Length && fontStyles[item.Start + num19] == paragraphFont; num19++)
					{
					}
					string text5 = item.Text;
					int num7 = num18;
					string text6 = text5.Substring(num7, num19 - num7);
					nint num20 = PdfiumNative.FPDFPageObj_CreateTextObj(document.DocPtr, paragraphFont.Font, (float)intrinsic);
					if (num20 == IntPtr.Zero)
					{
						throw new IOException("Unable to create paragraph text.");
					}
					list.Add(num20);
					double num21 = paragraphFont.BaselineShift * pointSize / Math.Max(1E-05, block.EffectiveFontSize);
					PdfiumNative.FS_MATRIX matrix2 = matrix;
					matrix2.e = (float)(left + item.Baseline.X + placement.XAxis.X / nx * num17 + placement.DownAxis.X / ny * num21);
					matrix2.f = (float)(top - item.Baseline.Y - placement.XAxis.Y / nx * num17 - placement.DownAxis.Y / ny * num21);
					if (PdfiumNative.FPDFText_SetText(num20, text6) == 0)
					{
						throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", text6);
					}
					if (PdfiumNative.FPDFPageObj_SetMatrix(num20, ref matrix2) == 0 || PdfiumNative.FPDFPageObj_SetFillColor(num20, r, g, b, a) == 0)
					{
						throw new IOException("The edited content could not be written.");
					}
					PdfRect? textClipBounds = block.TextClipBounds;
					if (textClipBounds.HasValue)
					{
						PdfRect valueOrDefault = textClipBounds.GetValueOrDefault();
						if (PdfiumNative.FPDFPageObj_GetBounds(num20, out var left2, out var bottom, out var right, out var top2) == 0 || !float.IsFinite(left2 + bottom + right + top2) || right < left2 || top2 < bottom || !TextBoundsInsideClip(new PdfRect((double)left2 - left, top - (double)top2, right - left2, top2 - bottom), valueOrDefault))
						{
							throw new InvalidOperationException("The edited paragraph would extend beyond its original clipping boundary. Reduce the font size or paragraph width.");
						}
					}
					list3.Add((item, num20, item.Start + num18, num19 - num18));
					num17 += Measure(text6, item.Start + num18);
					num18 = num19;
				}
			}
			int num22 = source.Min((PdfContentObject o) => o.Index);
			foreach (var item2 in list3)
			{
				if (item2.Item2 != IntPtr.Zero)
				{
					list.Remove(item2.Item2);
					if (PdfiumNative.FPDFPage_InsertObjectAtIndex(page, item2.Item2, (nuint)num22++) == 0)
					{
						throw new IOException("The edited content could not be written.");
					}
				}
			}
			nint[] array3 = originals;
			foreach (nint num23 in array3)
			{
				if (PdfiumNative.FPDFPage_RemoveObject(page, num23) == 0)
				{
					throw new IOException("The page object could not be removed.");
				}
				PdfiumNative.FPDFPageObj_Destroy(num23);
			}
			nint num24 = PdfiumNative.FPDFText_LoadPage(page);
			try
			{
				foreach (var item3 in list3)
				{
					if (item3.Item2 != IntPtr.Zero)
					{
						string text7 = text.Substring(item3.Item3, item3.Item4);
						string text8 = ((num24 == IntPtr.Zero) ? "\0" : ReadEncodedText(item3.Item2, num24));
						if (text8 != text7 && (text8.Length != 0 || !text7.All((char c2) => c2 == ' ') || fontStyles[item3.Item3].Font != num2))
						{
							throw new PdfTextFontException("The original font cannot reliably encode the requested characters.", text7);
						}
					}
				}
			}
			finally
			{
				if (num24 != IntPtr.Zero)
				{
					PdfiumNative.FPDFText_ClosePage(num24);
				}
			}
			PdfPoint[] array4 = new PdfPoint[text.Length + 1];
			PdfRect[] array5 = new PdfRect[text.Length];
			List<PdfTextVisualLine> list4 = new List<PdfTextVisualLine>();
			foreach (LayoutRun run in list2)
			{
				PdfPoint pdfPoint = run.Baseline;
				foreach (var item4 in list3.Where(((LayoutRun Run, nint Obj, int Start, int Length) item) => (object)item.Run == run))
				{
					if (item4.Item2 != IntPtr.Zero)
					{
						PdfTextEditGeometry pdfTextEditGeometry = ReadTextGeometryOnObject(page, item4.Item2, block with
						{
							TextLines = Array.Empty<PdfContentObject>(),
							TextParts = Array.Empty<PdfContentObject>()
						});
						string text9 = text.Substring(item4.Item3, item4.Item4);
						for (int num25 = 0; num25 < item4.Item4; num25++)
						{
							int num26 = PdfTextSelectionMap.MapIndex(text9, pdfTextEditGeometry.Text, num25);
							array4[item4.Item3 + num25] = pdfTextEditGeometry.Carets[Math.Min(num26, pdfTextEditGeometry.Carets.Count - 1)];
							array5[item4.Item3 + num25] = ((num26 < pdfTextEditGeometry.CharacterBounds.Count) ? pdfTextEditGeometry.CharacterBounds[num26] : new PdfRect(array4[item4.Item3 + num25].X, array4[item4.Item3 + num25].Y, 0.0, 0.0));
						}
						IReadOnlyList<PdfPoint> carets = pdfTextEditGeometry.Carets;
						pdfPoint = carets[carets.Count - 1];
					}
				}
				array4[run.Start + run.Length] = pdfPoint;
				list4.Add(new PdfTextVisualLine(run.Start, run.Length, run.Baseline, pdfPoint));
				if (run.Start + run.Length < text.Length && text[run.Start + run.Length] == '\n')
				{
					array5[run.Start + run.Length] = new PdfRect(pdfPoint.X, pdfPoint.Y, 0.0, 0.0);
				}
			}
			if (PdfiumNative.FPDFPage_GenerateContent(page) == 0)
			{
				throw new IOException("The edited content could not be written.");
			}
			document.InvalidatePageHandle();
			return new PdfTextEditGeometry(text, array4, array5, ExactMapping: true)
			{
				Lines = list4
			};
			PdfPoint Baseline(int line)
			{
				return new PdfPoint(placement.Baseline.X + placement.DownAxis.X / ny * leading * (double)line, placement.Baseline.Y + placement.DownAxis.Y / ny * leading * (double)line);
			}
			double Measure(string element, int index)
			{
				ParagraphFont paragraphFont2 = fontStyles[index];
				nint num27 = ((paragraphFont2.MetricsFont != IntPtr.Zero) ? paragraphFont2.MetricsFont : paragraphFont2.Font);
				if (widths.TryGetValue((num27, element), out var value))
				{
					return value;
				}
				double num28 = 0.0;
				foreach (Rune item5 in element.EnumerateRunes())
				{
					if (PdfiumNative.FPDFFont_GetGlyphWidth(num27, (uint)item5.Value, (float)intrinsic, out var width) == 0 || !float.IsFinite(width))
					{
						throw new IOException("Unable to measure paragraph text.");
					}
					num28 += (double)width * nx;
				}
				return widths[(num27, element)] = Math.Max(0.0, num28);
			}
		}
		finally
		{
			foreach (nint item6 in list)
			{
				PdfiumNative.FPDFPageObj_Destroy(item6);
			}
			if (num != IntPtr.Zero)
			{
				PdfiumNative.FPDFFont_Close(num);
			}
			if (num2 != IntPtr.Zero)
			{
				PdfiumNative.FPDFFont_Close(num2);
			}
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	private static bool TryTextRectangleClip(nint page, nint obj, PdfRect bounds, out PdfRect? rectangle)
	{
		rectangle = null;
		nint num = PdfiumNative.FPDFPageObj_GetClipPath(obj);
		int num2 = ((num == IntPtr.Zero) ? (-1) : PdfiumNative.FPDFClipPath_CountPaths(num));
		if (num2 < 0)
		{
			return true;
		}
		if ((num2 > 8 || num2 == 0))
		{
			return false;
		}
		Origin(page, out var left, out var top);
		double num3 = double.NegativeInfinity;
		double num4 = double.NegativeInfinity;
		double num5 = double.PositiveInfinity;
		double num6 = double.PositiveInfinity;
		for (int i = 0; i < num2; i++)
		{
			int num7 = PdfiumNative.FPDFClipPath_CountPathSegments(num, i);
			if ((num7 < 4 || num7 > 5))
			{
				return false;
			}
			List<PdfPoint> list = new List<PdfPoint>();
			for (int j = 0; j < num7; j++)
			{
				nint num8 = PdfiumNative.FPDFClipPath_GetPathSegment(num, i, j);
				if (num8 == IntPtr.Zero || PdfiumNative.FPDFPathSegment_GetType(num8) != ((j == 0) ? 2 : 0) || PdfiumNative.FPDFPathSegment_GetPoint(num8, out var x, out var y) == 0 || !float.IsFinite(x + y))
				{
					return false;
				}
				list.Add(new PdfPoint((double)x - left, top - (double)y));
			}
			if (num7 == 5)
			{
				if (Distance(list[0], list[4]) > 0.01)
				{
					return false;
				}
				list.RemoveAt(4);
			}
			else if (PdfiumNative.FPDFPathSegment_GetClose(PdfiumNative.FPDFClipPath_GetPathSegment(num, i, num7 - 1)) == 0)
			{
				return false;
			}
			double num9 = list.Min((PdfPoint v) => v.X);
			double num10 = list.Max((PdfPoint v) => v.X);
			double num11 = list.Min((PdfPoint v) => v.Y);
			double num12 = list.Max((PdfPoint v) => v.Y);
			if (num10 - num9 < 0.01 || num12 - num11 < 0.01)
			{
				return false;
			}
			HashSet<int> hashSet = new HashSet<int>();
			for (int num13 = 0; num13 < 4; num13++)
			{
				PdfPoint a = list[num13];
				PdfPoint b = list[(num13 + 1) % 4];
				if (Math.Min(Math.Abs(a.X - num9), Math.Abs(a.X - num10)) > 0.01 || Math.Min(Math.Abs(a.Y - num11), Math.Abs(a.Y - num12)) > 0.01 || (Math.Abs(a.X - b.X) > 0.01 && Math.Abs(a.Y - b.Y) > 0.01) || Distance(a, b) < 0.01)
				{
					return false;
				}
				if (!hashSet.Add(((!(Math.Abs(a.X - num9) < 0.01)) ? 1 : 0) + ((!(Math.Abs(a.Y - num11) < 0.01)) ? 2 : 0)))
				{
					return false;
				}
			}
			num3 = Math.Max(num3, num9);
			num4 = Math.Max(num4, num11);
			num5 = Math.Min(num5, num10);
			num6 = Math.Min(num6, num12);
		}
		if (num5 <= num3 || num6 <= num4)
		{
			return false;
		}
		PdfRect pdfRect = new PdfRect(num3, num4, num5 - num3, num6 - num4);
		if (!TextBoundsInsideClip(bounds, pdfRect))
		{
			return false;
		}
		rectangle = pdfRect;
		return true;
		static double Distance(PdfPoint pdfPoint, PdfPoint pdfPoint2)
		{
			return Math.Sqrt(Math.Pow(pdfPoint.X - pdfPoint2.X, 2.0) + Math.Pow(pdfPoint.Y - pdfPoint2.Y, 2.0));
		}
	}

	private static bool TextBoundsInsideClip(PdfRect bounds, PdfRect clip)
	{
		if (bounds.X >= clip.X - 0.01 && bounds.Y >= clip.Y - 0.01 && bounds.X + bounds.Width <= clip.X + clip.Width + 0.01)
		{
			return bounds.Y + bounds.Height <= clip.Y + clip.Height + 0.01;
		}
		return false;
	}

	public static IReadOnlyList<PdfContentObject> ReadEditableObjects(PdfDocument document, int pageIndex, bool paragraphs = false)
	{
		IReadOnlyList<PdfContentObject> readOnlyList = ReadObjects(document, pageIndex);
		List<PdfContentObject> result = new List<PdfContentObject>(readOnlyList.Count);
		nint num = document.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			return readOnlyList;
		}
		nint num2 = PdfiumNative.FPDFText_LoadPage(num);
		if (num2 == IntPtr.Zero)
		{
			PdfiumNative.FPDF_ClosePage(num);
			return readOnlyList;
		}
		try
		{
			bool flag = TryTextRules(num, readOnlyList, out IReadOnlyList<PdfContentObject> rules);
			PdfContentObject[] paint = readOnlyList.Where((PdfContentObject o) => o.Kind != PdfContentKind.Text).ToArray();
			Dictionary<nint, List<(uint, double, double)>> dictionary = new Dictionary<nint, List<(uint, double, double)>>();
			int num3 = 0;
			for (int num4 = PdfiumNative.FPDFText_CountChars(num2); num3 < num4; num3++)
			{
				nint num5 = PdfiumNative.FPDFText_GetTextObject(num2, num3);
				if (num5 != IntPtr.Zero && PdfiumNative.FPDFText_IsGenerated(num2, num3) == 0 && PdfiumNative.FPDFText_GetCharOrigin(num2, num3, out var x, out var y) != 0)
				{
					if (!dictionary.TryGetValue(num5, out var value))
					{
						value = (dictionary[num5] = new List<(uint, double, double)>());
					}
					value.Add((PdfiumNative.FPDFText_GetUnicode(num2, num3), x, y));
				}
			}
			List<(PdfContentObject, TextLineStyle)> list2 = new List<(PdfContentObject, TextLineStyle)>();
			foreach (PdfContentObject item2 in readOnlyList)
			{
				nint num6 = PdfiumNative.FPDFPage_GetObject(num, item2.Index);
				if (!((item2.Kind == PdfContentKind.Text && PdfiumNative.FPDFTextObj_GetTextRenderMode(num6) == 0 && PdfiumNative.FPDFPageObj_CountMarks(num6) == 0 && PdfiumNative.FPDFPageObj_HasTransparency(num6) == 0) & TryTextRectangleClip(num, num6, item2.Bounds, out var rectangle)))
				{
					result.Add(item2);
					continue;
				}
				string encodedText = (dictionary.TryGetValue(num6, out var value2) ? string.Concat(value2.Select(((uint Code, double X, double Y) tuple) => (!Rune.IsValid((int)tuple.Code)) ? "\0" : char.ConvertFromUtf32((int)tuple.Code))) : null);
				PdfContentObject pdfContentObject = DescribeLinePart(num, num2, num6, item2, encodedText) with
				{
					TextClipBounds = rectangle
				};
				if (string.IsNullOrEmpty(pdfContentObject.Text) || pdfContentObject.Text.Any(char.IsControl))
				{
					result.Add(item2);
					continue;
				}
				if (!flag)
				{
					result.Add(pdfContentObject);
					continue;
				}
				PdfiumNative.FPDFPageObj_GetMatrix(num6, out var matrix);
				PdfiumNative.FPDFPageObj_GetFillColor(num6, out var r, out var g, out var b, out var a);
				double num7 = Math.Sqrt(matrix.c * matrix.c + matrix.d * matrix.d);
				if (!double.IsFinite(num7) || num7 < 1E-09 || !double.IsFinite(pdfContentObject.EffectiveFontSize))
				{
					result.Add(item2);
					continue;
				}
				if (dictionary.TryGetValue(num6, out var value3) && !DefaultAdvances(num6, pdfContentObject, matrix, value3))
				{
					result.Add(pdfContentObject);
					continue;
				}
				TextLineStyle item = new TextLineStyle(paragraphs ? 0 : PdfiumNative.FPDFTextObj_GetFont(num6), (float)(Math.Round(pdfContentObject.EffectiveFontSize * 4.0) / 4.0), (float)Math.Round((double)matrix.a / num7, 2), (float)Math.Round((double)matrix.b / num7, 2), (float)Math.Round((double)matrix.c / num7, 2), (float)Math.Round((double)matrix.d / num7, 2), r, g, b, a, rectangle);
				list2.Add((pdfContentObject, item));
			}
			List<PdfContentObject> parts = new List<PdfContentObject>();
			foreach (IGrouping<TextLineStyle, (PdfContentObject, TextLineStyle)> item3 in list2.GroupBy(((PdfContentObject Part, TextLineStyle Style) p) => p.Style))
			{
				PdfPoint axis = item3.First().Item1.TextPlacement.XAxis;
				double norm = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y);
				List<PdfContentObject> row = new List<PdfContentObject>();
				double num8 = 0.0;
				foreach (var item4 in item3.OrderBy(((PdfContentObject Part, TextLineStyle Style) p) => Cross(p.Part)))
				{
					double num9 = Cross(item4.Item1);
					if (row.Count > 0 && Math.Abs(num9 - num8) > Math.Max(0.3, item4.Item1.EffectiveFontSize * 0.1))
					{
						FlushRow();
					}
					if (row.Count == 0)
					{
						num8 = num9;
					}
					row.Add(item4.Item1);
				}
				FlushRow();
				double Cross(PdfContentObject p)
				{
					return ((0.0 - p.TextPlacement.Baseline.X) * axis.Y + p.TextPlacement.Baseline.Y * axis.X) / norm;
				}
				void FlushRow()
				{
					using (IEnumerator<PdfContentObject> enumerator4 = row.OrderBy(Forward).GetEnumerator())
					{
						PdfContentObject current4;
						for (; enumerator4.MoveNext(); parts.Add(current4))
						{
							current4 = enumerator4.Current;
							if (parts.Count > 0)
							{
								if (parts.Count < 256)
								{
									List<PdfContentObject> list3 = parts;
									if (ConsecutiveText(list3[list3.Count - 1], current4))
									{
										List<PdfContentObject> list4 = parts;
										if (!TextRuleBetween(list4[list4.Count - 1], current4, rules, rows: false) && !InterleavedTextPaint(parts, current4, paint) && parts.Sum((PdfContentObject p) => p.Text.Length) + current4.Text.Length <= 5000)
										{
											continue;
										}
									}
								}
								Flush();
							}
						}
					}
					Flush();
					row.Clear();
				}
				double Forward(PdfContentObject p)
				{
					return (p.TextPlacement.Baseline.X * axis.X + p.TextPlacement.Baseline.Y * axis.Y) / norm;
				}
			}
			PdfContentObject[] array = result.OrderBy((PdfContentObject p) => p.Index).ToArray();
			IReadOnlyList<PdfContentObject> result2;
			if (!paragraphs)
			{
				IReadOnlyList<PdfContentObject> readOnlyList2 = array;
				result2 = readOnlyList2;
			}
			else
			{
				result2 = MergeParagraphs(array, list2.ToDictionary(((PdfContentObject Part, TextLineStyle Style) p) => p.Part.Index, ((PdfContentObject Part, TextLineStyle Style) p) => p.Style), rules, paint);
			}
			return result2;
			void Flush()
			{
				if (parts.Count != 0)
				{
					if (parts.Count == 1)
					{
						result.Add(parts[0]);
						parts.Clear();
					}
					else
					{
						PdfContentObject pdfContentObject2 = parts[0];
						double num10 = parts.Min((PdfContentObject p) => p.Bounds.X);
						double num11 = parts.Min((PdfContentObject p) => p.Bounds.Y);
						double num12 = parts.Max((PdfContentObject p) => p.Bounds.X + p.Bounds.Width);
						double num13 = parts.Max((PdfContentObject p) => p.Bounds.Y + p.Bounds.Height);
						PdfTextPlacement textPlacement = pdfContentObject2.TextPlacement;
						double num14 = Math.Sqrt(textPlacement.XAxis.X * textPlacement.XAxis.X + textPlacement.XAxis.Y * textPlacement.XAxis.Y);
						List<PdfContentObject> list3 = parts;
						PdfTextPlacement textPlacement2 = list3[list3.Count - 1].TextPlacement;
						double num15 = Along(textPlacement, textPlacement2.Baseline) + textPlacement2.InkWidth * num14;
						string text = LineText(parts);
						result.Add(pdfContentObject2 with
						{
							Bounds = new PdfRect(num10, num11, num12 - num10, num13 - num11),
							Text = text,
							TextParts = parts.ToArray(),
							TextPlacement = textPlacement with
							{
								InkWidth = num15 / Math.Max(1E-09, num14)
							}
						});
						parts.Clear();
					}
				}
			}
		}
		finally
		{
			PdfiumNative.FPDFText_ClosePage(num2);
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static bool DefaultAdvances(nint obj, PdfContentObject part, PdfiumNative.FS_MATRIX matrix, IReadOnlyList<(uint Code, double X, double Y)> glyphs)
	{
		nint font = PdfiumNative.FPDFTextObj_GetFont(obj);
		Dictionary<uint, float> dictionary = new Dictionary<uint, float>();
		for (int i = 1; i < glyphs.Count; i++)
		{
			(uint, double, double) tuple = glyphs[i - 1];
			(uint, double, double) tuple2 = glyphs[i];
			if (!dictionary.TryGetValue(tuple.Item1, out var value))
			{
				if (PdfiumNative.FPDFFont_GetGlyphWidth(font, tuple.Item1, (float)part.FontSize, out value) == 0)
				{
					return false;
				}
				dictionary[tuple.Item1] = value;
			}
			double num = tuple2.Item2 - tuple.Item2 - (double)(matrix.a * value);
			double num2 = tuple2.Item3 - tuple.Item3 - (double)(matrix.b * value);
			if (!double.IsFinite(num + num2) || Math.Sqrt(num * num + num2 * num2) > Math.Max(0.35, part.EffectiveFontSize * 0.05))
			{
				return false;
			}
		}
		return true;
	}

	private static PdfContentObject DescribeLinePart(nint page, nint textPage, nint obj, PdfContentObject item, string? encodedText = null)
	{
		PdfiumNative.FPDFTextObj_GetFontSize(obj, out var size);
		PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix);
		Origin(page, out var left, out var top);
		double num = Math.Sqrt(matrix.a * matrix.a + matrix.b * matrix.b);
		double num2 = Math.Sqrt(matrix.c * matrix.c + matrix.d * matrix.d);
		double inkWidth = 0.0;
		double inkHeight = 0.0;
		if (PdfiumNative.FPDFPageObj_GetRotatedBounds(obj, out var quad_points) != 0 && num > 1E-09 && num2 > 1E-09)
		{
			inkWidth = Math.Sqrt(Math.Pow(quad_points.x2 - quad_points.x1, 2.0) + Math.Pow(quad_points.y2 - quad_points.y1, 2.0)) / num;
			inkHeight = Math.Sqrt(Math.Pow(quad_points.x4 - quad_points.x1, 2.0) + Math.Pow(quad_points.y4 - quad_points.y1, 2.0)) / num2;
		}
		nint font = PdfiumNative.FPDFTextObj_GetFont(obj);
		nuint num3 = PdfiumNative.FPDFFont_GetFamilyName(font, null, 0u);
		byte[] array = new byte[(uint)((num3 != 0 && num3 < 4096) ? num3 : 0)];
		if (array.Length != 0)
		{
			PdfiumNative.FPDFFont_GetFamilyName(font, array, (nuint)array.Length);
		}
		if (array.Length == 0)
		{
			num3 = PdfiumNative.FPDFFont_GetBaseFontName(font, null, 0u);
			array = new byte[(uint)((num3 != 0 && num3 < 4096) ? num3 : 0)];
			if (array.Length != 0)
			{
				PdfiumNative.FPDFFont_GetBaseFontName(font, array, (nuint)array.Length);
			}
		}
		string text = (encodedText ?? ReadText(obj, textPage)).TrimEnd(new char[2] { '\r', '\n' });
		double num4 = 0.0;
		foreach (Rune item2 in text.EnumerateRunes())
		{
			if (PdfiumNative.FPDFFont_GetGlyphWidth(font, (uint)item2.Value, size, out var width) == 0 || !float.IsFinite(width))
			{
				num4 = 0.0;
				break;
			}
			num4 += (double)width;
		}
		return item with
		{
			Text = text,
			FontSize = size,
			FontFamily = Encoding.UTF8.GetString(array).TrimEnd('\0'),
			TextAngle = (0.0 - Math.Atan2(matrix.b, matrix.a)) * 180.0 / Math.PI,
			TextPlacement = new PdfTextPlacement(new PdfPoint((double)matrix.e - left, top - (double)matrix.f), new PdfPoint(matrix.a, 0f - matrix.b), new PdfPoint(0f - matrix.c, matrix.d), inkWidth, inkHeight)
			{
				AdvanceWidth = num4
			}
		};
	}

	private static double Along(PdfTextPlacement placement, PdfPoint point)
	{
		double val = Math.Sqrt(placement.XAxis.X * placement.XAxis.X + placement.XAxis.Y * placement.XAxis.Y);
		return ((point.X - placement.Baseline.X) * placement.XAxis.X + (point.Y - placement.Baseline.Y) * placement.XAxis.Y) / Math.Max(1E-09, val);
	}

	private static bool ConsecutiveText(PdfContentObject left, PdfContentObject right)
	{
		PdfTextPlacement textPlacement = left.TextPlacement;
		PdfTextPlacement textPlacement2 = right.TextPlacement;
		double num = Math.Sqrt(textPlacement.XAxis.X * textPlacement.XAxis.X + textPlacement.XAxis.Y * textPlacement.XAxis.Y);
		double effectiveFontSize = left.EffectiveFontSize;
		if (num < 1E-09 || effectiveFontSize < 0.01)
		{
			return false;
		}
		double num2 = Along(textPlacement, textPlacement2.Baseline);
		double num3 = Math.Abs((textPlacement2.Baseline.X - textPlacement.Baseline.X) * textPlacement.XAxis.Y - (textPlacement2.Baseline.Y - textPlacement.Baseline.Y) * textPlacement.XAxis.X) / num;
		double num4 = num2 - textPlacement.InkWidth * num;
		double num5 = num2 - ((textPlacement.AdvanceWidth > 0.0) ? textPlacement.AdvanceWidth : textPlacement.InkWidth) * num;
		if (num2 > 0.0 && num3 < Math.Max(0.3, effectiveFontSize * 0.1) && num4 >= (0.0 - effectiveFontSize) * 0.18)
		{
			return num5 <= effectiveFontSize * 0.8;
		}
		return false;
	}

	private static string LineText(IReadOnlyList<PdfContentObject> parts)
	{
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = 0; i < parts.Count; i++)
		{
			if (i > 0 && LineSpace(parts[i - 1], parts[i]))
			{
				stringBuilder.Append(' ');
			}
			stringBuilder.Append(parts[i].Text);
		}
		return stringBuilder.ToString();
	}

	private static bool LineSpace(PdfContentObject left, PdfContentObject right)
	{
		if (left.Text.Length != 0 && right.Text.Length != 0)
		{
			string text = left.Text;
			if (!char.IsWhiteSpace(text[text.Length - 1]) && !char.IsWhiteSpace(right.Text[0]))
			{
				PdfTextPlacement textPlacement = left.TextPlacement;
				double num = Math.Sqrt(textPlacement.XAxis.X * textPlacement.XAxis.X + textPlacement.XAxis.Y * textPlacement.XAxis.Y);
				string text2 = left.Text;
				double num2 = ((text2[text2.Length - 1] < '⺀' && right.Text[0] < '⺀') ? 0.12 : 0.28);
				return Along(textPlacement, right.TextPlacement.Baseline) - ((textPlacement.AdvanceWidth > 0.0) ? textPlacement.AdvanceWidth : textPlacement.InkWidth) * num > left.EffectiveFontSize * num2;
			}
		}
		return false;
	}

	private static PdfTextEditGeometry ReadLineGeometry(PdfDocument document, int pageIndex, PdfContentObject line)
	{
		List<PdfPoint> list = new List<PdfPoint>();
		List<PdfRect> list2 = new List<PdfRect>();
		bool flag = true;
		PdfPoint? pdfPoint = null;
		for (int i = 0; i < line.TextParts.Count; i++)
		{
			PdfContentObject pdfContentObject = line.TextParts[i];
			PdfTextEditGeometry pdfTextEditGeometry = ReadTextGeometry(document, pageIndex, pdfContentObject);
			flag &= pdfTextEditGeometry.ExactMapping;
			if (i > 0 && LineSpace(line.TextParts[i - 1], pdfContentObject))
			{
				PdfPoint item = pdfPoint ?? pdfTextEditGeometry.Carets[0];
				list.Add(item);
				list2.Add(new PdfRect(item.X, item.Y, 0.0, 0.0));
			}
			for (int j = 0; j < pdfContentObject.Text.Length; j++)
			{
				list.Add(pdfTextEditGeometry.Carets[Math.Min(j, pdfTextEditGeometry.Carets.Count - 1)]);
				list2.Add((j < pdfTextEditGeometry.CharacterBounds.Count) ? pdfTextEditGeometry.CharacterBounds[j] : pdfContentObject.Bounds);
			}
			pdfPoint = pdfTextEditGeometry.Carets[Math.Min(pdfContentObject.Text.Length, pdfTextEditGeometry.Carets.Count - 1)];
			if (i == line.TextParts.Count - 1)
			{
				list.Add(pdfPoint.Value);
			}
		}
		return new PdfTextEditGeometry(line.Text, list, list2, flag);
	}

	private static void RemoveLineParts(nint page, IReadOnlyList<PdfContentObject> parts)
	{
		nint[] array = (from p in parts
			orderby p.Index descending
			select Resolve(page, p)).ToArray();
		foreach (nint num2 in array)
		{
			if (PdfiumNative.FPDFPage_RemoveObject(page, num2) == 0)
			{
				throw new IOException("The page object could not be removed.");
			}
			PdfiumNative.FPDFPageObj_Destroy(num2);
		}
	}

	private static void TransformTextLine(PdfDocument document, int pageIndex, PdfContentObject line, double sx, double sy, double dx = double.NaN, double dy = double.NaN)
	{
		Mutate(document, pageIndex, line.TextParts[0], (nint page, nint obj) =>
		{
			Origin(page, out var left, out var top);
			double num = left + line.Bounds.X;
			double num2 = top - line.Bounds.Y;
			double e = (double.IsNaN(dx) ? (num * (1.0 - sx)) : dx);
			double f = (double.IsNaN(dy) ? (num2 * (1.0 - sy)) : dy);
			nint[] array = line.TextParts.Select((PdfContentObject p) => Resolve(page, p)).ToArray();
			foreach (nint obj2 in array)
			{
				PdfiumNative.FPDFPageObj_Transform(obj2, sx, 0.0, 0.0, sy, e, f);
				PdfiumNative.FPDFPageObj_TransformClipPath(obj2, sx, 0.0, 0.0, sy, e, f);
			}
		});
	}

	private static bool TryTextRules(nint page, IReadOnlyList<PdfContentObject> objects, out IReadOnlyList<PdfContentObject> rules)
	{
		List<PdfContentObject> found = new List<PdfContentObject>();
		rules = found;
		int num = 50000;
		Origin(page, out var left, out var top);
		foreach (PdfContentObject item in objects.Where((PdfContentObject o) => o.Kind == PdfContentKind.Path))
		{
			PdfContentObject path = item;
			if (path.Bounds.Width <= 0.8 || path.Bounds.Height <= 0.8)
			{
				found.Add(path);
			}
			nint num2 = PdfiumNative.FPDFPage_GetObject(page, path.Index);
			if (PdfiumNative.FPDFPath_GetDrawMode(num2, out var _, out var stroke) == 0 || stroke == 0)
			{
				continue;
			}
			int num3 = PdfiumNative.FPDFPath_CountSegments(num2);
			if (num3 < 0 || num3 > num)
			{
				return false;
			}
			num -= num3;
			if (PdfiumNative.FPDFPageObj_GetMatrix(num2, out var matrix) == 0)
			{
				return false;
			}
			PdfPoint? pdfPoint = null;
			PdfPoint? pdfPoint2 = null;
			for (int num4 = 0; num4 < num3; num4++)
			{
				nint num5 = PdfiumNative.FPDFPath_GetPathSegment(num2, num4);
				if (num5 == IntPtr.Zero || PdfiumNative.FPDFPathSegment_GetPoint(num5, out var x, out var y) == 0 || !float.IsFinite(x + y))
				{
					return false;
				}
				PdfPoint pdfPoint3 = Map(x, y);
				switch (PdfiumNative.FPDFPathSegment_GetType(num5))
				{
				case 2:
					pdfPoint2 = pdfPoint3;
					break;
				case 0:
					if (pdfPoint.HasValue)
					{
						PdfPoint valueOrDefault = pdfPoint.GetValueOrDefault();
						Add(valueOrDefault, pdfPoint3);
					}
					break;
				}
				pdfPoint = pdfPoint3;
				if (PdfiumNative.FPDFPathSegment_GetClose(num5) != 0 && pdfPoint2.HasValue)
				{
					PdfPoint valueOrDefault2 = pdfPoint2.GetValueOrDefault();
					Add(pdfPoint3, valueOrDefault2);
				}
			}
			void Add(PdfPoint a, PdfPoint b)
			{
				double x2 = Math.Min(a.X, b.X);
				double y2 = Math.Min(a.Y, b.Y);
				double num6 = Math.Abs(a.X - b.X);
				double num7 = Math.Abs(a.Y - b.Y);
				if ((!(num6 < 0.01) || !(num7 < 0.01)) && (num6 <= 0.01 || num7 <= 0.01))
				{
					found.Add(new PdfContentObject(path.Index, PdfContentKind.Path, new PdfRect(x2, y2, num6, num7)));
				}
			}
			PdfPoint Map(double num6, double num7)
			{
				return new PdfPoint((double)matrix.a * num6 + (double)matrix.c * num7 + (double)matrix.e - left, top - ((double)matrix.b * num6 + (double)matrix.d * num7 + (double)matrix.f));
			}
		}
		return true;
	}

	private static bool InterleavedTextPaint(IReadOnlyList<PdfContentObject> parts, PdfContentObject next, IReadOnlyList<PdfContentObject> paint)
	{
		if (parts.Count == 0 || paint.Count == 0)
		{
			return false;
		}
		PdfContentObject[] source = parts.Append(next).SelectMany((PdfContentObject o) => (o.TextParts.Count <= 0) ? new PdfContentObject[1] { o } : o.TextParts).ToArray();
		int first = source.Min((PdfContentObject o) => o.Index);
		int last = source.Max((PdfContentObject o) => o.Index);
		double x = Math.Min(parts.Min((PdfContentObject o) => o.Bounds.X), next.Bounds.X);
		double y = Math.Min(parts.Min((PdfContentObject o) => o.Bounds.Y), next.Bounds.Y);
		double right = Math.Max(parts.Max((PdfContentObject o) => o.Bounds.X + o.Bounds.Width), next.Bounds.X + next.Bounds.Width);
		double bottom = Math.Max(parts.Max((PdfContentObject o) => o.Bounds.Y + o.Bounds.Height), next.Bounds.Y + next.Bounds.Height);
		return paint.Any((PdfContentObject o) => o.Index > first && o.Index < last && o.Bounds.X < right && o.Bounds.X + o.Bounds.Width > x && o.Bounds.Y < bottom && o.Bounds.Y + o.Bounds.Height > y);
	}
}
