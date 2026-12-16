// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static PdfViewer.PdfiumNative;

namespace PdfViewer.Ocr;

// Call only on a disposable editing snapshot under the PDFium gate. Appending
// native text objects keeps the original image, vectors and page resources.
public static class PdfOcrTextLayer
{
    private const string Mark = "LYPDFOCR1";
    private const int Invisible = 3;

    [DllImport("pdfium")] private static extern nint FPDFPageObj_GetMark(nint obj, uint index);
    [DllImport("pdfium")] private static extern nint FPDFPageObj_AddMark(nint obj, [MarshalAs(UnmanagedType.LPStr)] string mark);
    [DllImport("pdfium")] private static extern int FPDFPageObjMark_GetName(nint mark, [Out] byte[] buffer, uint length, out uint actual);
    [DllImport("pdfium")] private static extern int FPDFTextObj_SetTextRenderMode(nint text, int mode);
    [DllImport("pdfium")] private static extern int FPDFText_SetCharcodes(nint text, uint[] codes, nuint count);
    [DllImport("pdfium")] private static extern nint FPDFText_LoadCidType2Font(nint doc, byte[] data, uint size,
        [MarshalAs(UnmanagedType.LPStr)] string cmap, byte[] map, uint mapSize);

    internal static bool IsMarkedInvisible(nint obj, string mark)
    {
        if (FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT || FPDFTextObj_GetTextRenderMode(obj) != Invisible)
            return false;
        int count = FPDFPageObj_CountMarks(obj);
        for (uint i = 0; i < count; i++)
        {
            var name = new byte[(mark.Length + 1) * 2];
            if (FPDFPageObjMark_GetName(FPDFPageObj_GetMark(obj, i), name, (uint)name.Length, out uint size) != 0 &&
                size == name.Length && Encoding.Unicode.GetString(name, 0, name.Length - 2) == mark)
                return true;
        }
        return false;
    }

    // A null result requests deletion. A recognition with no usable text must
    // never erase a previous successful pass.
    public static int Edit(PdfDocument document, int pageIndex, OcrResult? result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (document.HasSignatures) throw new SignedDocumentProtectedException();
        var frame = OcrPdfRenderer.Frame(document, pageIndex);
        nint page = FPDF_LoadPage(document.DocPtr, pageIndex);
        if (page == 0) throw new IOException("无法读取 OCR 页面。");
        try
        {
            var owned = new List<nint>();
            int count = FPDFPage_CountObjects(page);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var obj = FPDFPage_GetObject(page, i);
                if (IsMarkedInvisible(obj, Mark)) owned.Add(obj);
            }
            if (result == null && owned.Count == 0) return 0;
            foreach (var obj in owned)
            {
                if (FPDFPage_RemoveObject(page, obj) == 0) throw new IOException("无法移除 OCR 文字。");
                FPDFPageObj_Destroy(obj);
            }

            int changed = owned.Count;
            if (result != null)
            {
                var lines = NewLines(page, frame, result, token);
                if (lines.Count == 0) return 0;
                changed = lines.Count;
                AppendInvisibleLines(document.DocPtr, page, frame, lines, Mark, token);
                return changed;
            }
            token.ThrowIfCancellationRequested();
            if (FPDFPage_GenerateContent(page) == 0) throw new IOException("无法生成 OCR 文字层。");
            return changed;
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    // The caller owns the editing snapshot. Keep the CID font alive through content generation.
    internal static void AppendInvisibleLines(nint doc, nint page, OcrPageFrame frame,
        IReadOnlyList<OcrLine> lines, string mark, CancellationToken token)
    {
        nint font = 0;
        try
        {
            var ids = new Dictionary<Rune, uint>();
            foreach (var line in lines)
                foreach (var rune in line.Text.EnumerateRunes())
                    ids.TryAdd(rune, (uint)ids.Count + 1);
            if (ids.Count > 65534) throw new IOException("单页隐藏文字的字符种类过多。");
            byte[] map = new byte[(ids.Count + 1) * 2];
            for (int i = 3; i < map.Length; i += 2) map[i] = 1;
            byte[] data = OcrSearchFont.Data;
            font = FPDFText_LoadCidType2Font(doc, data, (uint)data.Length, UnicodeMap(ids), map, (uint)map.Length);
            if (font == 0) throw new IOException("无法建立隐藏文字字体。");
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                var codes = line.Text.EnumerateRunes().Select(r => ids[r]).ToArray();
                Insert(doc, page, font, frame, line, codes, mark);
            }
            token.ThrowIfCancellationRequested();
            if (FPDFPage_GenerateContent(page) == 0) throw new IOException("无法生成隐藏文字层。");
        }
        finally { if (font != 0) FPDFFont_Close(font); }
    }

    private static List<OcrLine> NewLines(nint page, OcrPageFrame frame, OcrResult result, CancellationToken token)
    {
        // Existing characters include third-party invisible text, which must
        // neither be duplicated nor treated as a removable LYPDF layer.
        nint text = FPDFText_LoadPage(page);
        if (text == 0) throw new IOException("无法核对已有文字层。");
        var centers = new List<PdfPoint>();
        try
        {
            int count = FPDFText_CountChars(text);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (FPDFText_GetUnicode(text, i) > 32 &&
                    FPDFText_GetCharBox(text, i, out var l, out var r, out var b, out var t) != 0 && r > l && t > b)
                    centers.Add(new PdfPoint((l + r) / 2 - frame.MediaLeft, frame.MediaBottom + frame.MediaHeight - (b + t) / 2));
            }
        }
        finally { FPDFText_ClosePage(text); }

        centers.Sort((a, b) => a.Y.CompareTo(b.Y));
        var lines = new List<OcrLine>();
        foreach (var line in result.Lines)
        {
            token.ThrowIfCancellationRequested();
            if (line.Quad.Count != 4 || string.IsNullOrWhiteSpace(line.Text)) continue;
            var p = line.Quad;
            double y = p.Min(q => q.Y), bottom = p.Max(q => q.Y);
            double dx = p[1].X - p[0].X, dy = p[1].Y - p[0].Y;
            double hx = p[3].X - p[0].X, hy = p[3].Y - p[0].Y;
            double det = dx * hy - dy * hx;
            if (!double.IsFinite(det) || Math.Abs(det) < 0.01) continue;
            bool overlap = false;
            int lo = 0, hi = centers.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (centers[mid].Y < y) lo = mid + 1; else hi = mid;
            }
            for (int j = lo; j < centers.Count && centers[j].Y <= bottom; ++j)
            {
                double x0 = centers[j].X - p[0].X, y0 = centers[j].Y - p[0].Y;
                if ((x0 * hy - y0 * hx) / det is >= 0 and <= 1 && (dx * y0 - dy * x0) / det is >= 0 and <= 1)
                {
                    overlap = true;
                    break;
                }
            }
            if (!overlap) lines.Add(line);
        }
        return lines;
    }

    internal static string UnicodeMap(Dictionary<Rune, uint> ids)
    {
        var text = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /LYPDFOCR def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var chunk in ids.Chunk(100))
        {
            text.Append(chunk.Length).Append(" beginbfchar\n");
            foreach (var (rune, cid) in chunk)
                text.Append('<').Append(cid.ToString("X4")).Append("> <")
                    .Append(Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(rune.ToString()))).Append(">\n");
            text.Append("endbfchar\n");
        }
        return text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }

    private static void Insert(nint doc, nint page, nint font, OcrPageFrame frame, OcrLine line, uint[] codes, string mark)
    {
        var p = line.Quad;
        // The cell spans [-0.2,0.8] vertically. Map that box to the original
        // unrotated PDF coordinates, including a non-zero media origin.
        double hx = p[3].X - p[0].X, hy = p[3].Y - p[0].Y;
        FS_MATRIX matrix = new()
        {
            a = (float)((p[1].X - p[0].X) / codes.Length), b = (float)((p[0].Y - p[1].Y) / codes.Length),
            c = (float)-hx, d = (float)hy,
            e = (float)(frame.MediaLeft + p[0].X + 0.8 * hx),
            f = (float)(frame.MediaBottom + frame.MediaHeight - p[0].Y - 0.8 * hy)
        };
        nint obj = FPDFPageObj_CreateTextObj(doc, font, 1);
        if (obj == 0) throw new IOException("无法建立隐藏文字。");
        if (FPDFText_SetCharcodes(obj, codes, (nuint)codes.Length) == 0 ||
            FPDFTextObj_SetTextRenderMode(obj, Invisible) == 0 || FPDFPageObj_SetMatrix(obj, ref matrix) == 0 ||
            FPDFPageObj_AddMark(obj, mark) == 0)
        {
            FPDFPageObj_Destroy(obj);
            throw new IOException("无法定位隐藏文字。");
        }
        if (FPDFPage_InsertObject(page, obj) == 0) throw new IOException("无法写入隐藏文字。");
    }
}
