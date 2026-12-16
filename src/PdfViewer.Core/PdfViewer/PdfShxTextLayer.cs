// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PdfViewer.Ocr;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

// Keep converted CAD text independent of the replaceable OCR layer.
public sealed class PdfShxTextLayer
{
    private const string LegacyMark = "LYPDFSHX1";
    private const string Mark = "LYPDFSHX2";
    private readonly Dictionary<int, (int Existing, int Annotations, Placement[] NewLines)> _expected = new();

    // Retain geometry only until the transaction has been re-opened and verified.
    private readonly record struct Placement(PdfPoint Start, PdfPoint End, PdfPoint Bottom, int Glyphs)
    {
        internal static Placement FromLine(OcrLine line, OcrPageFrame frame)
        {
            PdfPoint Pdf(PdfPoint p) => new(frame.MediaLeft + p.X, frame.MediaBottom + frame.MediaHeight - p.Y);
            return new(Pdf(line.Quad[0]), Pdf(line.Quad[1]), Pdf(line.Quad[3]), line.Text.EnumerateRunes().Count());
        }

        internal bool Matches(nint obj)
        {
            if (FPDFPageObj_GetMatrix(obj, out var m) == 0) return false;
            double x = m.e + .8 * m.c, y = m.f + .8 * m.d;
            return Near(Start, x, y) && Near(End, x + (double)Glyphs * m.a, y + (double)Glyphs * m.b)
                && Near(Bottom, x - m.c, y - m.d);

            static bool Near(PdfPoint p, double x, double y) =>
                Math.Abs(p.X - x) <= .1 && Math.Abs(p.Y - y) <= .1;
        }
    }

    private PdfShxTextLayer() { }

    public static bool IsHelper(ExternalPdfAnnotation item) =>
        item.IsCadShxText && item.HasInvisibleCadShxAppearance && !item.IsReply && item.GroupParentIndex < 0;

    public static bool CanConvert(ExternalPdfAnnotation item)
    {
        var r = item.Area;
        // AutoCAD normally sets ReadOnly (64) on its own generated helpers.
        return IsHelper(item) && (item.Flags & (ExternalPdfAnnotation.LockedFlag | Annotations.AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) == 0 &&
            r.Width > 0 && r.Height > 0 && double.IsFinite(r.X + r.Width) && double.IsFinite(r.Y + r.Height) &&
            !string.IsNullOrWhiteSpace(item.Contents) && !item.Contents.Contains('\uFFFD') &&
            !item.Contents.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r'));
    }

    internal static IEnumerable<OcrLine> Lines(IEnumerable<ExternalPdfAnnotation> items, PdfRect visible, int rotation = 0)
    {
        // An annotation rectangle is relative to the unrotated visible box.
        // The shared text writer expects unrotated media coordinates.
        var seen = new HashSet<(PdfRect, string)>();
        foreach (var item in items)
        {
            var r = item.Area;
            string value = item.Contents.ReplaceLineEndings("\n").Replace('\t', ' ');
            if (!seen.Add((r, value))) continue;
            var rows = value.Split('\n');
            var bounds = new PdfRect(visible.X + r.X, visible.Y + r.Y, r.Width, r.Height);
            for (int i = 0; i < rows.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(rows[i])) continue;
                var quad = LabelQuad(bounds, rotation, rows[i].EnumerateRunes().Count(), i, rows.Length);
                yield return new OcrLine(rows[i], 1, quad);
            }
        }
    }

    // The helper is an unrotated bounding box, without a baseline. Choose the
    // reading direction on the printed sheet, then map all four corners back.
    internal static PdfPoint[] LabelQuad(PdfRect area, int rotation, int count, int row = 0, int rows = 1)
    {
        var page = new RegionBookmarkPage(area.Width, area.Height, rotation);
        double width = page.DisplayWidth, height = page.DisplayHeight;
        double top = row * height / rows, bottom = (row + 1) * height / rows;
        bool vertical = rows == 1 && count > 1 && height > width * 1.15;
        return vertical
            ? [At(0, bottom), At(0, top), At(width, top), At(width, bottom)]
            : [At(0, top), At(width, top), At(width, bottom), At(0, bottom)];

        PdfPoint At(double x, double y)
        {
            var point = RegionBookmarkLayout.FromDisplay(new PdfRect(x, y, 0, 0), page);
            return new(area.X + point.X, area.Y + point.Y);
        }
    }

    internal static PdfRect SpanBox(IReadOnlyList<PdfPoint> q, int count, int start, int length)
    {
        double dx = (q[1].X - q[0].X) / count, dy = (q[1].Y - q[0].Y) / count;
        double x0 = q[0].X + dx * start, y0 = q[0].Y + dy * start;
        double x1 = q[3].X + dx * (start + length), y1 = q[3].Y + dy * (start + length);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
    }

    // Version 1 always chose the baseline in media space. Its unit-font
    // matrices retain the exact box, even on already converted drawings.
    // Correct only our own marked objects in memory. Never rewrite the PDF.
    internal static int[] ReadTextRuns(nint page, nint text, PdfCharInfo[] chars)
    {
        List<int>? boundaries = null;
        int rotation = FPDFPage_GetRotation(page);
        int first = 0;
        nint current = 0;
        for (int i = 0; i <= chars.Length; i++)
        {
            nint obj = i < chars.Length ? FPDFText_GetTextObject(text, i) : 0;
            if (obj == current) continue;
            if (current != 0 && FPDFTextObj_GetTextRenderMode(current) == 3)
            {
                bool legacy = PdfOcrTextLayer.IsMarkedInvisible(current, LegacyMark);
                if (legacy || PdfOcrTextLayer.IsMarkedInvisible(current, Mark))
                {
                    boundaries ??= new();
                    if (boundaries.Count == 0 || boundaries[^1] != first) boundaries.Add(first);
                    boundaries.Add(i);
                    if (legacy && i - first > 1 && FPDFPageObj_GetMatrix(current, out var m) != 0)
                        CorrectLegacyRun(chars.AsSpan(first, i - first), rotation, m);
                }
            }
            current = obj;
            first = i;
        }
        return boundaries?.ToArray() ?? [];
    }

    internal static void CorrectLegacyRun(Span<PdfCharInfo> run, int rotation, FS_MATRIX m)
    {
        if (!(m.a > 0 && m.b == 0 && m.c == 0 && m.d > 0 ||
              m.a == 0 && m.b > 0 && m.c < 0 && m.d == 0)) return;
        // PDF Y points up. Use -Y for the layout calculations. Reject split
        // or reordered runs rather than moving any glyph outside its old label.
        double x = m.e + .8 * m.c, y = -m.f - .8 * m.d;
        double x2 = x + run.Length * m.a - m.c, y2 = y - run.Length * m.b + m.d;
        var area = new PdfRect(Math.Min(x, x2), Math.Min(y, y2), Math.Abs(x2 - x), Math.Abs(y2 - y));
        if (!double.IsFinite(area.Width + area.Height + area.X + area.Y)) return;
        for (int i = 0; i < run.Length; i++)
        {
            double expected = m.a > 0 ? m.e + i * m.a : m.f + i * m.b;
            double actual = m.a > 0 ? run[i].L : run[i].B;
            if (Math.Abs(actual - expected) > 0.5) return;
        }
        var quad = LabelQuad(area, rotation, run.Length);
        double angle = Math.Atan2(quad[1].Y - quad[0].Y, quad[1].X - quad[0].X) * 180 / Math.PI;
        for (int i = 0; i < run.Length; i++)
        {
            var r = SpanBox(quad, run.Length, i, 1);
            run[i] = new PdfCharInfo(r.X, r.X + r.Width, -r.Y - r.Height, -r.Y, run[i].Unicode, angle);
        }
    }

    // Called on the disposable, permission-checked snapshot under the native gate.
    public static PdfShxTextLayer Convert(PdfDocument doc, int expected, CancellationToken token)
    {
        if (!doc.AllowsEditRecovery || doc.HasSignatures) throw new SignedDocumentProtectedException();
        var items = doc.ReadExternalAnnotations(token).Where(CanConvert).ToArray();
        if (expected <= 0 || items.Length != expected) throw new IOException("SHX 批注已变化，请重新检查。");
        var receipt = new PdfShxTextLayer();
        foreach (var group in items.GroupBy(a => a.Page))
        {
            token.ThrowIfCancellationRequested();
            var frame = doc.GetPageGeometry(group.Key).OcrFrame;
            var lines = Lines(group, frame.VisibleRegion, frame.Rotation).ToList();
            if (lines.Count == 0) throw new IOException("未取得有效的 SHX 文字。");
            nint page = FPDF_LoadPage(doc.DocPtr, group.Key);
            if (page == 0) throw new IOException("无法读取 SHX 所在页面。");
            try
            {
                receipt._expected.Add(group.Key, (MarkedLines(page).Count(), FPDFPage_GetAnnotCount(page) - group.Count(),
                    lines.Select(line => Placement.FromLine(line, frame)).ToArray()));
                PdfOcrTextLayer.AppendInvisibleLines(doc.DocPtr, page, frame, lines, Mark, token);
                foreach (int index in group.Select(a => a.Index).OrderDescending())
                {
                    token.ThrowIfCancellationRequested();
                    if (FPDFPage_RemoveAnnot(page, index) == 0) throw new IOException("无法移除已转换的 SHX 批注。");
                }
            }
            finally { FPDF_ClosePage(page); }
            doc.InvalidatePageHandle();
        }
        return receipt;
    }

    private static IEnumerable<nint> MarkedLines(nint page)
    {
        int count = FPDFPage_CountObjects(page);
        for (int i = 0; i < count; i++)
        {
            var obj = FPDFPage_GetObject(page, i);
            if (PdfOcrTextLayer.IsMarkedInvisible(obj, Mark) || PdfOcrTextLayer.IsMarkedInvisible(obj, LegacyMark)) yield return obj;
        }
    }

    // Validate the actual serialized bytes before the atomic disk replacement.
    public void Verify(PdfDocument saved)
    {
        foreach (var (index, expected) in _expected)
        {
            nint page = FPDF_LoadPage(saved.DocPtr, index);
            if (page == 0) throw new IOException("无法回读 SHX 页面。");
            try
            {
                var objects = MarkedLines(page).ToArray();
                if (objects.Length != expected.Existing + expected.NewLines.Length ||
                    FPDFPage_GetAnnotCount(page) != expected.Annotations)
                    throw new IOException($"第 {index + 1} 页的 SHX 文字或批注数量校验失败。");
                for (int i = 0; i < expected.NewLines.Length; i++)
                    if (!expected.NewLines[i].Matches(objects[expected.Existing + i]))
                        throw new IOException($"第 {index + 1} 页的 SHX 文字位置校验失败。");
            }
            finally { FPDF_ClosePage(page); }
        }
    }
}
