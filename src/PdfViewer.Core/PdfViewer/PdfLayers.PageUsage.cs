// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace PdfViewer;

public static partial class PdfLayers
{
	[DllImport(Dll)]
	private static extern nint FPDFPageObj_GetMark(nint obj, uint index);

	// Call under PdfiumGate. The same OCG name can refer to different objects
	// on every imported sheet. Only the native document index identifies one.
	// Null means that we cannot safely restrict the list to this page.
	public static IReadOnlySet<int>? UsedOnPage(PdfDocument doc, int pageIndex,
		IReadOnlyList<PdfLayer> layers, CancellationToken token = default)
	{
		if (layers.Count == 0) return new HashSet<int>();
		token.ThrowIfCancellationRequested();
		// Thin-line display uses a different PDF document. Match only objects
		// belonging to the same native document as the layer definitions.
		bool temporary = doc.DisableLineWeights;
		var page = temporary ? doc.OpenPage(pageIndex) : doc.AcquirePage(pageIndex);
		if (page == 0) return null;
		try { return CollectUsage(doc, page, layers, token); }
		finally { if (temporary) doc.ClosePage(page); }
	}

	internal static IReadOnlySet<int>? CollectUsage(PdfDocument doc, nint page,
		IReadOnlyList<PdfLayer> layers, CancellationToken token)
	{
		var used = new HashSet<int>();
		var remaining = layers.Select(l => l.Index).ToArray();
		var one = new int[1];
		var seenMarks = new HashSet<nint>();
		int count = PdfiumNative.FPDFPage_CountObjects(page);
		if (count < 0) return null;
		for (int i = 0; i < count && remaining.Length > 0; i++)
			if (!Visit(PdfiumNative.FPDFPage_GetObject(page,i),0)) return null;

		// Some sheets have layers used exclusively by annotations. The native
		// classifier only inspects membership; no deletion or edit is performed.
		int annotations = PdfiumNative.FPDFPage_GetAnnotCount(page);
		if (annotations < 0) return null;
		for (int i=0; i<annotations && used.Count<layers.Count; i++)
		{
			token.ThrowIfCancellationRequested();
			nint annot = PdfiumNative.FPDFPage_GetAnnot(page,i);
			if (annot == 0) return null;
			bool hasOC;
			try { hasOC = PdfiumNative.FPDFAnnot_HasKey(annot,"OC") != 0; }
			finally { PdfiumNative.FPDFPage_CloseAnnot(annot); }
			if (!hasOC) continue;
			var candidates = remaining.Where(id => !used.Contains(id)).ToArray();
			if (!FindAnnotationLayers(i,candidates)) return null;
		}
		return used;

		bool FindAnnotationLayers(int annotation, int[] ids)
		{
			token.ThrowIfCancellationRequested();
			if (ids.Length==0) return true;
			int kind = FPDFLayer_ClassifyDeleteAnnotation(doc.DocPtr,page,annotation,ids,ids.Length);
			if (kind==0) return true;
			if (kind is not (1 or -3)) return false;
			if (ids.Length==1) { used.Add(ids[0]); return true; }
			int mid=ids.Length/2;
			return FindAnnotationLayers(annotation,ids[..mid]) && FindAnnotationLayers(annotation,ids[mid..]);
		}

		bool Visit(nint obj, int depth)
		{
			token.ThrowIfCancellationRequested();
			if (obj==0 || depth>32) return false;
			// A CAD block may contain thousands of paths sharing one marked
			// content item. Check that mark once during this page-handle lifetime.
			int type = PdfiumNative.FPDFPageObj_GetType(obj);
			bool inspect = type is 3 or 5; // images and forms can also have their own /OC
			int marks = PdfiumNative.FPDFPageObj_CountMarks(obj);
			if (marks<0) return false;
			for (int j=0; j<marks; j++)
			{
				var mark=FPDFPageObj_GetMark(obj,(uint)j);
				if (mark==0) return false;
				inspect |= seenMarks.Add(mark);
			}
			if (inspect && Matches(doc,obj,remaining))
			{
				foreach (int index in remaining)
				{
					token.ThrowIfCancellationRequested();
					one[0]=index;
					if (Matches(doc,obj,one)) used.Add(index);
				}
				remaining=remaining.Where(id=>!used.Contains(id)).ToArray();
			}
			if (type!=5) return true;
			int children=PdfiumNative.FPDFFormObj_CountObjects(obj);
			if (children<0) return false;
			for (int i=0; i<children && remaining.Length>0; i++)
				if (!Visit(PdfiumNative.FPDFFormObj_GetObject(obj,(ulong)i),depth+1)) return false;
			return true;
		}
	}
}
