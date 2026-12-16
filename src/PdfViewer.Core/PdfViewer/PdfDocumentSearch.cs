// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PdfViewer.Ocr;

namespace PdfViewer;

// Start is relative to the page text for native hits, or the matching line for a SHX hit.
public sealed record DocumentFindHit(int Page, int Start, int Length, PdfRect[] Rects, string Snippet, bool IsShx);

public static class PdfDocumentSearch
{
    public const int MaximumHits = 10000;

    // The caller holds the PDFium gate for this page only. Use the original page, never
    // the rendering copy from which non-painting SHX helpers may have been removed.
    public static List<DocumentFindHit> FindPage(PdfDocument document, int page, string query,
        int remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (remaining <= 0 || string.IsNullOrWhiteSpace(query)) return [];
        var snapshot = document.AcquireTextLayer(page)?.Snapshot;
        var frame = OcrPdfRenderer.Frame(document, page);
        return Match(page, snapshot, frame, Helpers(), query, remaining, token);

        IEnumerable<ExternalPdfAnnotation> Helpers()
        {
            token.ThrowIfCancellationRequested();
            nint handle = document.AcquirePage(page);
            if (handle == 0 || PdfiumNative.FPDFPage_GetAnnotCount(handle) <= 0) yield break;
            foreach (var item in document.ReadExternalAnnotationsOnPage(page))
            {
                token.ThrowIfCancellationRequested();
                yield return item;
            }
        }
    }

    internal static List<DocumentFindHit> Match(int page, PdfTextSnapshot? snapshot, OcrPageFrame? frame,
        IEnumerable<ExternalPdfAnnotation> annotations, string query, int remaining, CancellationToken token)
    {
        var hits = new List<DocumentFindHit>();
        if (string.IsNullOrWhiteSpace(query) || remaining <= 0) return hits;
        var positions = new Positions();
        int limit = Math.Min(MaximumHits, remaining);
        if (snapshot != null && frame != null)
        {
            string text = snapshot.RawChars(0, snapshot.Count);
            foreach (int start in Occurrences(text, snapshot))
            {
                var rects = snapshot.RectsTopLeft(start, query.Length)
                    .Select(r => new PdfRect(r.X - frame.CropLeft,
                        r.Y + frame.CropBottom + frame.CropHeight - frame.MediaHeight, r.Width, r.Height))
                    .Where(Valid).ToArray();
                if (rects.Length == 0) continue;
                double x = rects.Min(r => r.X), y = rects.Min(r => r.Y);
                var box = new PdfRect(x, y, rects.Max(r => r.X + r.Width) - x, rects.Max(r => r.Y + r.Height) - y);
                if (!positions.Add(box)) continue;
                hits.Add(new(page, start, query.Length, rects, Snippet(text, start, query.Length), false));
                if (hits.Count >= limit) return hits;
            }
        }

        // Search is read-only. Locked helpers remain searchable. External rectangles
        // are already relative to the visible box, so do not add a media offset here.
        var helpers = annotations.Where(a => a.Page == page && PdfShxTextLayer.IsHelper(a) && Valid(a.Area) &&
            (a.Contents.Contains(query, StringComparison.OrdinalIgnoreCase) || a.Contents.Contains('\t')));
        foreach (var line in PdfShxTextLayer.Lines(helpers, default, frame?.Rotation ?? 0))
        {
            foreach (int start in Occurrences(line.Text))
            {
                var rect = MatchBox(line, start, query.Length);
                if (!Valid(rect) || !positions.Add(rect)) continue;
                hits.Add(new(page, start, query.Length, [rect], Snippet(line.Text, start, query.Length), true));
                if (hits.Count >= limit) return hits;
            }
        }
        return hits;

        IEnumerable<int> Occurrences(string text, PdfTextSnapshot? source = null)
        {
            for (int offset = 0; offset < text.Length; )
            {
                token.ThrowIfCancellationRequested();
                int start = text.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase);
                if (start < 0) yield break;
                if (source?.CrossesShxLabel(start, query.Length) == true)
                {
                    offset = start + 1;
                    continue;
                }
                yield return start;
                offset = start + query.Length;
            }
        }
    }

    private static bool Valid(PdfRect r) => r.Width > 0 && r.Height > 0 &&
        double.IsFinite(r.X + r.Width) && double.IsFinite(r.Y + r.Height);

    private static string Snippet(string text, int start, int length)
    {
        int first = Math.Max(0, start - 36), end = Math.Min(text.Length, start + Math.Min(length, 100) + 64);
        string excerpt = string.Join(" ", text[first..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (first > 0 ? "…" : "") + excerpt + (end < text.Length ? "…" : "");
    }

    private static PdfRect MatchBox(OcrLine line, int start, int length)
    {
        // Conversion places one CID per Unicode scalar, including supplementary characters.
        if (!line.Text.Any(char.IsSurrogate))
            return PdfShxTextLayer.SpanBox(line.Quad, line.Text.Length, start, length);
        int count = line.Text.EnumerateRunes().Count();
        int first = Scalars(line.Text.AsSpan(0, start));
        int span = Scalars(line.Text.AsSpan(start, length));
        return PdfShxTextLayer.SpanBox(line.Quad, count, first, span);

        static int Scalars(ReadOnlySpan<char> value)
        {
            int n = 0;
            foreach (var _ in value.EnumerateRunes()) n++;
            return n;
        }
    }

    // One index per page and query. Prefer exact page glyphs over an approximate
    // helper rectangle. Nearby labels at different positions must remain distinct.
    private sealed class Positions
    {
        private readonly Dictionary<(int X, int Y), List<PdfRect>> _cells = new();

        public bool Add(PdfRect box)
        {
            double cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
            var key = ((int)Math.Floor(cx / 8), (int)Math.Floor(cy / 8));
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if (!_cells.TryGetValue((key.Item1 + dx, key.Item2 + dy), out var nearby)) continue;
                foreach (var r in nearby)
                {
                    if (SameAxis(cx, box.Width, r.X + r.Width / 2, r.Width) &&
                        SameAxis(cy, box.Height, r.Y + r.Height / 2, r.Height)) return false;
                }
            }
            if (!_cells.TryGetValue(key, out var bucket)) _cells.Add(key, bucket = []);
            bucket.Add(box);
            return true;
        }

        private static bool SameAxis(double a, double sizeA, double b, double sizeB) =>
            Math.Min(sizeA, sizeB) >= Math.Max(sizeA, sizeB) * 0.5 &&
            Math.Abs(a - b) <= Math.Min(8, Math.Min(sizeA, sizeB) * 0.25);
    }
}
