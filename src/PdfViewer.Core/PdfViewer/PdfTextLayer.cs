using System;
using System.Linq;
using System.Text;
using PdfViewer.Ocr;

namespace PdfViewer;

public sealed class PdfTextLayer : IDisposable
{
	private nint _tp;

	private readonly PdfCharInfo[] _chars;

	private readonly int[] _shxBoundaries;

	private readonly double _mediaHeight;

	private int _unmappedCount = -1;

	public int PageIndex { get; }

	public int Count => _chars.Length;

	public bool IsValid => _tp != IntPtr.Zero;

	public PdfTextSnapshot Snapshot
	{
		get
		{
			int num = 0;
			for (int i = 0; i < _chars.Length; i++)
			{
				PdfCharInfo pdfCharInfo = _chars[i];
				if (pdfCharInfo.R - pdfCharInfo.L <= 0.0 || pdfCharInfo.T - pdfCharInfo.B <= 0.0)
				{
					num++;
				}
			}
			return new PdfTextSnapshot(PageIndex, _chars, num, _mediaHeight, _shxBoundaries);
		}
	}

	public int UnmappedCount
	{
		get
		{
			if (_unmappedCount >= 0)
			{
				return _unmappedCount;
			}
			if (_tp == IntPtr.Zero)
			{
				return _unmappedCount = 0;
			}
			int num = 0;
			for (int i = 0; i < _chars.Length; i++)
			{
				if (PdfiumNative.FPDFText_HasUnicodeMapError(_tp, i) != 0)
				{
					num++;
				}
			}
			return _unmappedCount = num;
		}
	}

	public double UnmappedRatio
	{
		get
		{
			if (_chars.Length != 0)
			{
				return (double)UnmappedCount / (double)_chars.Length;
			}
			return 0.0;
		}
	}

	public string ExtractRegionText(PdfRect region, OcrPageFrame frame)
	{
		return RegionBookmarkText.ExtractOriented(_chars.Select((PdfCharInfo c) => new PdfCharInfo(c.L - frame.MediaLeft, c.R - frame.MediaLeft, c.B - frame.MediaBottom, c.T - frame.MediaBottom, c.Unicode)), new RegionBookmarkPage(frame.MediaWidth, frame.MediaHeight, frame.Rotation), region);
	}

	private PdfTextLayer(nint tp, int pageIndex, PdfCharInfo[] chars, double mediaHeight, int[] shxBoundaries)
	{
		_shxBoundaries = shxBoundaries;
		_tp = tp;
		PageIndex = pageIndex;
		_chars = chars;
		_mediaHeight = mediaHeight;
	}

	public static PdfTextLayer? Load(nint page, int pageIndex, double mediaHeight)
	{
		if (page == IntPtr.Zero)
		{
			return null;
		}
		nint num = PdfiumNative.FPDFText_LoadPage(page);
		if (num == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			int num2 = PdfiumNative.FPDFText_CountChars(num);
			if (num2 <= 0)
			{
				PdfiumNative.FPDFText_ClosePage(num);
				return null;
			}
			PdfCharInfo[] array = new PdfCharInfo[num2];
			for (int i = 0; i < num2; i++)
			{
				PdfiumNative.FPDFText_GetCharBox(num, i, out var left, out var right, out var bottom, out var top);
				// The first matrix column follows the glyph baseline in PDF coordinates (Y up).
				double rotation = PdfiumNative.FPDFText_GetMatrix(num, i, out var matrix) != 0 &&
					(matrix.a != 0 || matrix.b != 0) ? Math.Atan2(-matrix.b, matrix.a) * 180 / Math.PI : double.NaN;
				array[i] = new PdfCharInfo(left, right, bottom, top, PdfiumNative.FPDFText_GetUnicode(num, i), rotation);
			}
			return new PdfTextLayer(num, pageIndex, array, mediaHeight, PdfShxTextLayer.ReadTextRuns(page, num, array));
		}
		catch
		{
			PdfiumNative.FPDFText_ClosePage(num);
			throw;
		}
	}

	public void Dispose()
	{
		if (_tp != IntPtr.Zero)
		{
			PdfiumNative.FPDFText_ClosePage(_tp);
			_tp = IntPtr.Zero;
		}
	}

	public string BuildText(int start, int length)
	{
		if (_tp == IntPtr.Zero || length <= 0 || start < 0 || start >= _chars.Length)
		{
			return string.Empty;
		}
		int num = Math.Min(length, _chars.Length - start);
		byte[] array = new byte[(num + 2) * 2];
		int num2 = PdfiumNative.FPDFText_GetText(_tp, start, num, array);
		if (num2 <= 0)
		{
			return string.Empty;
		}
		return NormalizeNewlines(Encoding.Unicode.GetString(array, 0, Math.Min(num2 * 2, array.Length)).TrimEnd('\0'));
	}

	private static string NormalizeNewlines(string s)
	{
		if (s.IndexOf('\r') < 0 && s.IndexOf('\n') < 0)
		{
			return s;
		}
		return s.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
	}

	public bool HasUnicodeMapError(PdfRect region, OcrPageFrame frame)
	{
		if (_tp == IntPtr.Zero)
		{
			return false;
		}
		for (int i = 0; i < _chars.Length; i++)
		{
			PdfCharInfo pdfCharInfo = _chars[i];
			double num = pdfCharInfo.Cx - frame.MediaLeft;
			double num2 = frame.MediaHeight - (pdfCharInfo.Cy - frame.MediaBottom);
			if (!pdfCharInfo.Degenerate && pdfCharInfo.Unicode > 32 && !(num < region.X) && !(num > region.X + region.Width) && !(num2 < region.Y) && !(num2 > region.Y + region.Height) && PdfiumNative.FPDFText_HasUnicodeMapError(_tp, i) != 0)
			{
				return true;
			}
		}
		return false;
	}

	public (int Hits, int Tries) SampleHitRate(int step = 5)
	{
		if (_tp == IntPtr.Zero)
		{
			return (Hits: 0, Tries: 0);
		}
		int num = 0;
		int num2 = 0;
		for (int i = 0; i < _chars.Length; i++)
		{
			PdfCharInfo pdfCharInfo = _chars[i];
			if (!pdfCharInfo.Degenerate && i % step == 0)
			{
				num2++;
				int num3 = PdfiumNative.FPDFText_GetCharIndexAtPos(_tp, pdfCharInfo.Cx, pdfCharInfo.Cy, 2.0, 2.0);
				if (num3 >= 0 && Math.Abs(num3 - i) <= 1)
				{
					num++;
				}
			}
		}
		return (Hits: num, Tries: num2);
	}
}
