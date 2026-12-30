// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PdfViewer.Annotations;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

public static partial class PdfPageExtraction
{
	private static void Verify(PdfExtractionPlan plan, PdfDocument result, CancellationToken cancellation,
		Action<int, int>? progress)
	{
		var source = plan.Source;
		if (result.PageCount != plan.Order.Length || !result.AllowsEditRecovery)
			throw new PdfExtractionException("Verification");
		if (!SameBookmarks(plan.Bookmarks, result.GetBookmarksTree()))
			throw new PdfExtractionException("Bookmark");
		List<PdfLayer> oldLayers, newLayers;
		try
		{
			oldLayers = PdfLayers.Read(source);
			newLayers = PdfLayers.Read(result);
		}
		catch (IOException ex) { throw new PdfExtractionException("Layer", plan.Order, ex); }
		if (!oldLayers.SequenceEqual(newLayers)) throw new PdfExtractionException("Layer", plan.Order);

		for (int i = 0; i < plan.Order.Length; i++)
		{
			cancellation.ThrowIfCancellationRequested();
			int p = plan.Order[i];
			if (source.GetPageGeometry(p) != result.GetPageGeometry(i) ||
				source.GetPageLabel(p) != result.GetPageLabel(i))
				throw new PdfExtractionException("Verification", [p]);
			VerifyLinks(plan, result, p, i);
			nint before = source.OpenPage(p);
			nint after = result.OpenPage(i);
			try
			{
				if (before == 0 || after == 0 || !SamePageObjects(before, after, cancellation) ||
					!SameAnnotations(before, after, plan.Links.GetValueOrDefault(p)?.Where(plan.Drops)
						.Select(x => x.Index).ToHashSet(), cancellation))
					throw new PdfExtractionException("Verification", [p]);
				if (oldLayers.Count != 0)
				{
					var expected = PdfLayers.CollectUsage(source, before, oldLayers, cancellation);
					var actual = PdfLayers.CollectUsage(result, after, newLayers, cancellation);
					if (expected == null || actual == null || !expected.SetEquals(actual))
						throw new PdfExtractionException("Layer", [p]);
				}
			}
			finally
			{
				result.ClosePage(after);
				source.ClosePage(before);
			}
			progress?.Invoke(i + 1, plan.Order.Length);
		}
	}

	private static bool SameBookmarks(IReadOnlyList<OutlineItem> expected, IReadOnlyList<OutlineItem> actual)
	{
		if (expected.Count != actual.Count) return false;
		for (int i = 0; i < expected.Count; i++)
		{
			var a = expected[i];
			var b = actual[i];
			if (a.Title != b.Title || a.Page != b.Page || !SameView(a.Destination, b.Destination) ||
				!SameBookmarks(a.Children, b.Children)) return false;
		}
		return true;
	}

	private static bool SameView(BookmarkDestination? a, BookmarkDestination? b) =>
		a == null || b == null ? a == b :
		a.View == b.View && a.NullableParameters.SequenceEqual(b.NullableParameters);

	private static void VerifyLinks(PdfExtractionPlan plan, PdfDocument result, int p, int i)
	{
		var output = PdfLinks.ReadPage(result, i);
		var originals = plan.Links.GetValueOrDefault(p) ?? [];
		int removed = 0, index = 0;
		foreach (var old in originals)
		{
			if (plan.Drops(old)) { removed++; continue; }
			if (index >= output.Count) throw new PdfExtractionException("Link", [p]);
			var item = output[index++];
			if (item.Index != old.Index - removed || !item.Area.Equals(old.Area) || item.Visible != old.Visible ||
				item.Quads.Count != old.Quads.Count || item.Quads.Where((q, n) => !q.SequenceEqual(old.Quads[n])).Any() ||
				item.Target.Kind != old.Target.Kind || item.Target.Address != old.Target.Address ||
				item.Target.Kind == PdfLinkKind.Page && item.Target.Page != plan.Map[old.Target.Page] ||
				!SameView(old.Target.Destination, item.Target.Destination))
				throw new PdfExtractionException("Link", [p]);
		}
		if (index != output.Count) throw new PdfExtractionException("Link", [p]);
	}

	private static bool SameAnnotations(nint before, nint after, HashSet<int>? removed, CancellationToken cancellation)
	{
		int count = FPDFPage_GetAnnotCount(before);
		if (count < 0 || FPDFPage_GetAnnotCount(after) != count - (removed?.Count ?? 0)) return false;
		int target = 0;
		for (int i = 0; i < count; i++)
		{
			cancellation.ThrowIfCancellationRequested();
			if (removed?.Contains(i) == true) continue;
			nint a = FPDFPage_GetAnnot(before, i);
			nint b = FPDFPage_GetAnnot(after, target++);
			try
			{
				if (a == 0 && b == 0) continue;
				if (a == 0 || b == 0 || FPDFAnnot_GetSubtype(a) != FPDFAnnot_GetSubtype(b) ||
					FPDFAnnot_GetFlags(a) != FPDFAnnot_GetFlags(b) ||
					FPDFAnnot_GetRect(a, out var r1) != FPDFAnnot_GetRect(b, out var r2) || !r1.Equals(r2) ||
					FPDFAnnot_HasKey(a, "AP") != FPDFAnnot_HasKey(b, "AP") ||
					AnnotPdfReader.StringValue(a, "NM") != AnnotPdfReader.StringValue(b, "NM") ||
					AnnotPdfReader.StringValue(a, "Contents") != AnnotPdfReader.StringValue(b, "Contents") ||
					AnnotPdfReader.StringValue(a, "PV_Spec") != AnnotPdfReader.StringValue(b, "PV_Spec")) return false;
			}
			finally
			{
				if (a != 0) FPDFPage_CloseAnnot(a);
				if (b != 0) FPDFPage_CloseAnnot(b);
			}
		}
		return true;
	}

	// Check the actual page at each output position, even on unlabeled, equal-sized sheets.
	// Work one page at a time; neither side requires a full-page bitmap or text buffer.
	private static bool SamePageObjects(nint before, nint after, CancellationToken cancellation)
	{
		int count = FPDFPage_CountObjects(before);
		if (count < 0 || count != FPDFPage_CountObjects(after)) return false;
		bool hasText = false;
		for (int i = 0; i < count; i++)
		{
			if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
			nint a = FPDFPage_GetObject(before, i), b = FPDFPage_GetObject(after, i);
			if (a == 0 || b == 0) return false;
			int kind = FPDFPageObj_GetType(a);
			if (kind != FPDFPageObj_GetType(b) ||
				FPDFPageObj_GetBounds(a, out float l, out float d, out float r, out float t) !=
				FPDFPageObj_GetBounds(b, out float l2, out float d2, out float r2, out float t2) ||
				(l, d, r, t) != (l2, d2, r2, t2)) return false;
			hasText |= kind is 1 or 5;
		}
		if (!hasText) return true;

		nint left = FPDFText_LoadPage(before), right = FPDFText_LoadPage(after);
		try
		{
			if (left == 0 || right == 0) return false;
			int chars = FPDFText_CountChars(left);
			if (chars < 0 || chars != FPDFText_CountChars(right)) return false;
			const int chunk = 4096;
			byte[] a = new byte[2 * (Math.Min(chars, chunk) + 1)], b = new byte[a.Length];
			for (int start = 0; start < chars;)
			{
				cancellation.ThrowIfCancellationRequested();
				int length = Math.Min(chars - start, chunk);
				int read = FPDFText_GetText(left, start, length, a);
				if (read < 0 || read > length + 1 || FPDFText_GetText(right, start, length, b) != read ||
					!a.AsSpan(0, 2 * read).SequenceEqual(b.AsSpan(0, 2 * read))) return false;
				start += length;
			}
			return true;
		}
		finally
		{
			if (left != 0) FPDFText_ClosePage(left);
			if (right != 0) FPDFText_ClosePage(right);
		}
	}
}
