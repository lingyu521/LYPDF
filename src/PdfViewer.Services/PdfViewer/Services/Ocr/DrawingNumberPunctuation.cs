using System;
using System.Collections.Generic;
using System.Linq;
using PdfViewer.Ocr;

namespace PdfViewer.Services.Ocr;

// Drawing-number single-line adaptation. Never call this for titles or page OCR.
public static class DrawingNumberPunctuation
{
    public const string Version = "DRAWNUM-PUNCT-0001@0.1.0";
    public sealed record Decision(string RawText, string CorrectedText, bool Applied, string Reason);
    private sealed record Glyph(int Left, int Right, int Top, int Bottom)
    {
        public int Width => Right - Left + 1;
        public int Height => Bottom - Top + 1;
        public double CenterY => (Top + Bottom) / 2.0;
    }
    public static Decision Apply(string fieldKey, bool singleLine, OcrBitmap bitmap, string raw)
    {
        Decision Reject(string reason) => new(raw, raw, false, reason);
        if (fieldKey != "drawingNumber" || !singleLine) return Reject("outsideDrawingNumberSingleLine");
        if (raw.Length > 128 || raw.IndexOfAny(new[] {'\r', '\n'}) >= 0) return Reject("notOneShortLine");
        if (!raw.Contains('-') && !raw.Contains('_')) return Reject("noDrawingNumberPunctuation");
        var positions = Enumerable.Range(0, raw.Length).Where(i => !char.IsWhiteSpace(raw[i])).ToArray();
        if (positions.Length < 3 || positions.Any(i => !(raw[i] is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))) return Reject("unsupportedAlphabet");
        int width = bitmap.Width, height = bitmap.Height;
        if (width < 1 || height < 1 || width > 4096 || height > 4096 || (long)width * height > 4100000 || bitmap.Bgra.LongLength != (long)width * height * 4) return Reject("invalidRasterBudget");
        // Column runs align separated upright glyphs; touching glyphs or borders abstain.
        var glyphs = new List<Glyph>();
        int start = -1, top = height, bottom = -1;
        for (int x = 0; x <= width; x++)
        {
            int columnTop = height, columnBottom = -1;
            if (x < width) for (int y = 0; y < height; y++)
            {
                int p = (y * width + x) * 4;
                if (bitmap.Bgra[p] < 160 && bitmap.Bgra[p + 1] < 160 && bitmap.Bgra[p + 2] < 160)
                { columnTop = Math.Min(columnTop, y); columnBottom = Math.Max(columnBottom, y); }
            }
            if (columnBottom >= 0)
            {
                if (start < 0) start = x;
                top = Math.Min(top, columnTop); bottom = Math.Max(bottom, columnBottom);
            }
            else if (start >= 0)
            {
                glyphs.Add(new(start, x - 1, top, bottom));
                start = -1; top = height; bottom = -1;
            }
        }
        if (glyphs.Count != positions.Length) return Reject("glyphCountMismatch");
        var letters = glyphs.Where((g, i) => raw[positions[i]] is not ('-' or '_')).ToArray();
        if (letters.Length < 3) return Reject("insufficientBaselineEvidence");
        double Median(IEnumerable<int> source) { var a = source.OrderBy(x => x).ToArray(); return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2.0; }
        double cap = Median(letters.Select(g => g.Height)), baseline = Median(letters.Select(g => g.Bottom));
        double letterTop = baseline - cap + 1;
        if (cap < 12 || letters.Any(g => g.Height < cap * 0.72 || g.Height > cap * 1.25 || Math.Abs(g.Bottom - baseline) > cap * 0.18)) return Reject("ambiguousOrMultipleBaselines");
        char[] corrected = raw.ToCharArray(); bool changed = false;
        for (int i = 0; i < positions.Length; i++)
        {
            int p = positions[i]; if (raw[p] is not ('-' or '_')) continue;
            Glyph g = glyphs[i];
            if (g.Height > cap * 0.20 || g.Width < cap * 0.25 || g.Width > cap * 1.8) return Reject("punctuationShapeAmbiguous");
            double y = (g.CenterY - letterTop) / cap;
            char physical;
            if (y >= 0.85 && y <= 1.35) physical = '_';
            else if (y >= 0.28 && y <= 0.70) physical = '-';
            else return Reject("punctuationHeightAmbiguous");
            corrected[p] = physical; changed |= physical != raw[p];
        }
        return changed ? new(raw, new string(corrected), true, "baselineVerifiedHorizontalPunctuation") : Reject("punctuationAlreadyConsistent");
    }
}
