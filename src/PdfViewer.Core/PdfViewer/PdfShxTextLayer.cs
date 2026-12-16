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
    private const string Mark = "LYPDFSHX1";
    private readonly Dictionary<int, (int Lines, int Annotations)> _expected = new();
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

    internal static IEnumerable<OcrLine> Lines(IEnumerable<ExternalPdfAnnotation> items, PdfRect visible)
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
            double left = visible.X + r.X, right = left + r.Width, h = r.Height / rows.Length;
            for (int i = 0; i < rows.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(rows[i])) continue;
                double top = visible.Y + r.Y + i * h, bottom = top + h;
                // SHX squares carry no baseline. Tall single-line labels usually read up the sheet.
                bool vertical = rows.Length == 1 && rows[i].Length > 1 && h > 1.6 * r.Width;
                PdfPoint[] quad = vertical
                    ? [new(left, bottom), new(left, top), new(right, top), new(right, bottom)]
                    : [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
                yield return new OcrLine(rows[i], 1, quad);
            }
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
            var lines = Lines(group, frame.VisibleRegion).ToList();
            if (lines.Count == 0) throw new IOException("未取得有效的 SHX 文字。");
            nint page = FPDF_LoadPage(doc.DocPtr, group.Key);
            if (page == 0) throw new IOException("无法读取 SHX 所在页面。");
            try
            {
                receipt._expected.Add(group.Key, (CountLines(page) + lines.Count, FPDFPage_GetAnnotCount(page) - group.Count()));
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

    private static int CountLines(nint page)
    {
        int count = FPDFPage_CountObjects(page), found = 0;
        for (int i = 0; i < count; i++)
            if (PdfOcrTextLayer.IsMarkedInvisible(FPDFPage_GetObject(page, i), Mark)) found++;
        return found;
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
                if (CountLines(page) != expected.Lines || FPDFPage_GetAnnotCount(page) != expected.Annotations)
                    throw new IOException($"第 {index + 1} 页的 SHX 文字或批注数量校验失败。");
            }
            finally { FPDF_ClosePage(page); }
        }
    }
}
