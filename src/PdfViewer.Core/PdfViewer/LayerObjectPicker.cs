// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace PdfViewer;

public sealed record LayerObjectHit(PdfLayer Layer, int[] Membership, bool Locked);

// Call under PdfiumGate. No native handles survive a pick.
public static class LayerObjectPicker
{
	public static LayerObjectHit? Pick(PdfDocument doc, int pageIndex, PdfPoint point, double tolerance,
		IReadOnlyList<PdfLayer> layers, CancellationToken token = default)
	{
		if (layers.Count == 0 || !double.IsFinite(point.X + point.Y + tolerance) || tolerance <= 0) return null;
		var box = doc.GetVisibleBox(pageIndex);
		if (point.X < 0 || point.Y < 0 || point.X > box.Width || point.Y > box.Height) return null;
		var target = box.ToPdf(point);
		var geometry = new ColorProcessingEngine(doc);
		var indices = layers.Select(x => x.Index).ToArray();
		var page = doc.AcquirePage(pageIndex);
		if (page == 0) return null;
		// Prefer exact hits to a nearby line above them in painting order.
		foreach (double r in new[] { Math.Min(.12, tolerance), tolerance })
		{
			var region = new PdfRect(target.X-r, target.Y-r, 2*r, 2*r);
			for (int i = PdfiumNative.FPDFPage_CountObjects(page) - 1; i >= 0; --i)
			{
				token.ThrowIfCancellationRequested();
				if (Visit(PdfiumNative.FPDFPage_GetObject(page,i),Matrix3x2.Identity,[],0,region) is { } hit)
					return hit;
			}
		}
		return null;

		LayerObjectHit? Visit(nint obj, Matrix3x2 parent, PdfLayer[] inherited, int depth, PdfRect region)
		{
			if (obj == 0 || depth > 32 || PdfiumNative.FPDFPageObj_GetIsActive(obj, out var active) != 0 && active == 0)
				return null;
			if (!geometry.TouchesRegion(obj,parent,region)) return null;
			var membership = inherited;
			if (PdfLayers.Matches(doc, obj, indices))
			{
				var own = layers.Where(l => PdfLayers.Matches(doc,obj,[l.Index])).ToArray();
				if (own.Any(l => !l.Visible)) return null;
				membership = [..inherited, ..own];
			}
			if (PdfiumNative.FPDFPageObj_GetType(obj) == 5)
			{
				if (PdfiumNative.FPDFPageObj_GetMatrix(obj,out var matrix) == 0) return null;
				var transform = new Matrix3x2(matrix.a,matrix.b,matrix.c,matrix.d,matrix.e,matrix.f) * parent;
				for (int j = PdfiumNative.FPDFFormObj_CountObjects(obj) - 1; j >= 0; --j)
				{
					token.ThrowIfCancellationRequested();
					if (Visit(PdfiumNative.FPDFFormObj_GetObject(obj,(ulong)j),transform,membership,depth+1,region) is { } hit)
						return hit;
				}
				return null;
			}
			return membership.Length == 0 ? null : new LayerObjectHit(membership[^1],
				membership.Select(x => x.Index).Distinct().ToArray(), membership.Any(x => x.Locked));
		}
	}

	public static int[] VisibilityTargets(IEnumerable<PdfLayer> layers, bool visible, int[]? keep = null) =>
		layers.Where(l => !l.Locked && !l.ViewReadOnly && l.Visible != visible && (keep == null || !keep.Contains(l.Index)))
			.Select(l => l.Index).ToArray();
}
