// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

// LYpdfium df80e0ff: ProcessPathPoints writes 're' from points 0 and 2
// when IsRect() succeeds. Its axis test also accepts collinear segments,
// open three-sided paths and some paths with repeated vertices.
internal static class PdfPathSerialization
{
	internal static void PreservePathGeometry(nint owner, int count, bool isForm, CancellationToken cancellation)
	{
		// A regenerated stream includes neighbours outside the colour selection.
		// Visit only direct children of a page or Form about to be serialized.
		for (int i = 0; i < count; i++)
		{
			cancellation.ThrowIfCancellationRequested();
			var obj = isForm ? FPDFFormObj_GetObject(owner, (ulong)i) : FPDFPage_GetObject(owner, i);
			if (obj == 0 || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_PATH)
				continue;
			ProtectPath(obj);
		}
	}

	private static void ProtectPath(nint path)
	{
		int count = FPDFPath_CountSegments(path);
		if (count < 4)
			return;

		// Mirror the native normalization of extra consecutive duplicate points.
		// It cannot classify more than five effective points as a rectangle.
		Span<PdfPoint> points = stackalloc PdfPoint[5];
		int used = 0;
		bool closed = false;
		for (int i = 0; i < count; i++)
		{
			var segment = FPDFPath_GetPathSegment(path, i);
			if (i != 0 && FPDFPathSegment_GetType(segment) != FPDF_SEGMENT_LINETO)
				return;
			if (FPDFPathSegment_GetPoint(segment, out float x, out float y) == 0)
				throw new IOException("无法读取路径顶点。");
			var point = new PdfPoint(x, y);
			bool close = FPDFPathSegment_GetClose(segment) != 0;
			if (used > 0 && count - i + used > 5 && !closed && !close && point.Equals(points[used - 1]))
				continue;
			if (used == 5)
				return;
			points[used++] = point;
			closed = close;
		}
		if (!NeedsProtection(points[..used], closed, used < count))
			return;

		// A final move to an existing vertex paints nothing. The extra move
		// keeps the writer on its explicit m/l/h path, including the last edge.
		if (FPDFPath_MoveTo(path, (float)points[0].X, (float)points[0].Y) == 0)
			throw new IOException("无法保留折线端点，已取消染色。");
	}

	private static bool AxisAligned(PdfPoint a, PdfPoint b) => a.X == b.X || a.Y == b.Y;

	internal static bool NeedsProtection(ReadOnlySpan<PdfPoint> p, bool closed, bool normalized)
	{
		if (p.Length is not (4 or 5) || (p.Length == 5 && !p[0].Equals(p[4])) ||
			p[0].Equals(p[2]) || p[1].Equals(p[3]) || !AxisAligned(p[0], p[3]))
			return false;
		for (int i = 1; i < p.Length; i++)
			if (!AxisAligned(p[i], p[i - 1]))
				return false;
		return normalized || !closed || AxisAligned(p[0], p[2]) || AxisAligned(p[1], p[3]);
	}
}
