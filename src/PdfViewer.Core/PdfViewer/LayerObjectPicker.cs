// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace PdfViewer;

public sealed record LayerObjectHit(PdfLayer Layer, int[] Membership, bool Locked)
{
	// A leaf can be drawn by several Forms under different parent layers.
	// Isolation must keep every path to it, even though the UI lists the leaf once.
	public LayerObjectHit Merge(LayerObjectHit other)
	{
		if (Layer.Index != other.Layer.Index) throw new ArgumentException("Cannot merge different layers.", nameof(other));
		return this with
		{
			Membership = Membership.Union(other.Membership).ToArray(),
			Locked = Locked && other.Locked
		};
	}
}

// Call under PdfiumGate. No native handles survive a pick.
public static class LayerObjectPicker
{
	public static LayerObjectHit? Pick(PdfDocument doc, int pageIndex, PdfPoint point, double tolerance,
		IReadOnlyList<PdfLayer> layers, CancellationToken token = default) =>
		Find(doc, pageIndex, point, tolerance, layers, firstOnly: true, token).FirstOrDefault();

	public static IReadOnlyList<LayerObjectHit> PickAll(PdfDocument doc, int pageIndex, PdfPoint point, double radius,
		IReadOnlyList<PdfLayer> layers, CancellationToken token = default) =>
		Find(doc, pageIndex, point, radius, layers, firstOnly: false, token);

	private static IReadOnlyList<LayerObjectHit> Find(PdfDocument doc, int pageIndex, PdfPoint point, double tolerance,
		IReadOnlyList<PdfLayer> layers, bool firstOnly, CancellationToken token)
	{
		if (layers.Count == 0 || !double.IsFinite(point.X + point.Y + tolerance) || tolerance <= 0) return [];
		var box = doc.GetVisibleBox(pageIndex);
		if (point.X < 0 || point.Y < 0 || point.X > box.Width || point.Y > box.Height) return [];
		var target = box.ToPdf(point);
		var geometry = new ColorProcessingEngine(doc);
		var indices = layers.Select(x => x.Index).ToArray();
		// The thin-line display document does not own the OCG dictionaries.
		bool temporary = doc.DisableLineWeights;
		var page = temporary ? doc.OpenPage(pageIndex) : doc.AcquirePage(pageIndex);
		if (page == 0) return [];
		var hits = new Dictionary<int, LayerObjectHit>();
		try
		{
			// A single pick prefers a painted object under the center. Multi-pick
			// visits every painted object touching the visible box in a single pass.
			double[] passes = firstOnly ? [Math.Min(.12, tolerance), tolerance] : [tolerance];
			foreach (double r in passes)
			{
				var region = new PdfRect(target.X-r, target.Y-r, 2*r, 2*r);
				for (int i = PdfiumNative.FPDFPage_CountObjects(page) - 1; i >= 0; --i)
				{
					token.ThrowIfCancellationRequested();
					if (Visit(PdfiumNative.FPDFPage_GetObject(page,i),Matrix3x2.Identity,[],0,region)) break;
				}
				if (hits.Count != 0) break;
			}
			return hits.Values.ToArray();
		}
		finally { if (temporary) doc.ClosePage(page); }

		bool Visit(nint obj, Matrix3x2 parent, PdfLayer[] inherited, int depth, PdfRect region)
		{
			if (obj == 0 || depth > 32 || PdfiumNative.FPDFPageObj_GetIsActive(obj, out var active) != 0 && active == 0)
				return false;
			if (!geometry.TouchesRegion(obj,parent,region)) return false;
			var membership = inherited;
			if (PdfLayers.Matches(doc, obj, indices))
			{
				var own = layers.Where(l => PdfLayers.Matches(doc,obj,[l.Index])).ToArray();
				if (own.Any(l => !l.Visible)) return false;
				membership = [..inherited, ..own];
			}
			if (PdfiumNative.FPDFPageObj_GetType(obj) == 5)
			{
				if (PdfiumNative.FPDFPageObj_GetMatrix(obj,out var matrix) == 0) return false;
				var transform = new Matrix3x2(matrix.a,matrix.b,matrix.c,matrix.d,matrix.e,matrix.f) * parent;
				for (int j = PdfiumNative.FPDFFormObj_CountObjects(obj) - 1; j >= 0; --j)
				{
					token.ThrowIfCancellationRequested();
					if (Visit(PdfiumNative.FPDFFormObj_GetObject(obj,(ulong)j),transform,membership,depth+1,region)) return true;
				}
				return false;
			}
			if (membership.Length == 0) return false;
			var layer = membership[^1];
			if (hits.TryGetValue(layer.Index, out var prior) && !prior.Locked &&
				membership.All(x => prior.Membership.Contains(x.Index))) return firstOnly;
			var hit = new LayerObjectHit(layer, membership.Select(x => x.Index).Distinct().ToArray(),
				membership.Any(x => x.Locked));
			hits[layer.Index] = prior == null ? hit : prior.Merge(hit);
			return firstOnly;
		}
	}

	public static int[] VisibilityTargets(IEnumerable<PdfLayer> layers, bool visible, int[]? keep = null) =>
		layers.Where(l => !l.Locked && !l.ViewReadOnly && l.Visible != visible && (keep == null || !keep.Contains(l.Index)))
			.Select(l => l.Index).ToArray();
}
