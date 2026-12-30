// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using PdfViewer.Annotations;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

// The menu holds a page-local slot from the reader, never a native handle.
// An optional NM is an additional check, not an address.
internal sealed record ExternalDeletionTarget(WeakReference<PdfDocument> Source, int Version, int Slots, string? Name, string Intent)
{
	// Keep ownership out of record equality. Only an actual inventory row has a ticket,
	// never a value copy constructed with a different page, index, flags or contents.
	private static readonly ConditionalWeakTable<ExternalPdfAnnotation, ExternalDeletionTarget> Targets = new();
	internal void Register(ExternalPdfAnnotation row) => Targets.Add(row, this);
	internal static ExternalDeletionTarget? Lookup(ExternalPdfAnnotation row) =>
		Targets.TryGetValue(row, out var target) ? target : null;

	internal static bool Eligible(ExternalPdfAnnotation item) =>
		item.Subtype is FPDF_ANNOT_TEXT or (>= FPDF_ANNOT_FREETEXT and <= FPDF_ANNOT_INK) &&
		(item.Flags & (ExternalPdfAnnotation.LockFlags | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS |
			AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN | AnnotPdfWriter.ANNOT_NOVIEW)) == 0 &&
		!item.IsReply && item.GroupParentIndex < 0 && !item.IsCadShxText && !item.HasInvisibleCadShxAppearance &&
		item.Area.Width > 0 && item.Area.Height > 0 &&
		double.IsFinite(item.Area.X + item.Area.Width) && double.IsFinite(item.Area.Y + item.Area.Height);
}

public sealed partial class PdfDocument
{
	// Collect reverse links before filtering hidden annotations, widgets and popups.
	private sealed class ExternalDeletionChecks
	{
		private readonly HashSet<int> _referenced = [];
		private readonly HashSet<string> _names = new(StringComparer.Ordinal);
		private readonly HashSet<string> _protectedNames = new(StringComparer.Ordinal);
		private WeakReference<PdfDocument>? _source;
		private readonly Dictionary<int, ExternalDeletionTarget> _candidates = [];

		internal void Observe(nint page, nint annot)
		{
			if (FPDFAnnot_HasKey(annot, "Parent") != 0)
				_referenced.Add(GetGroupParentIndex(page, annot, "Parent"));
			if (FPDFAnnot_HasKey(annot, "PV_CloudPart") != 0)
				_referenced.Add(GetGroupParentIndex(page, annot, "PV_CloudPart"));
			if (FPDFAnnot_HasKey(annot, "PV_ParentId") != 0)
				_protectedNames.Add(AnnotPdfReader.StringValue(annot, "PV_ParentId", 8192));
			if (FPDFAnnot_HasKey(annot, "NM") == 0) return;
			string name = AnnotPdfReader.StringValue(annot, "NM", 8192);
			if (!_names.Add(name)) _protectedNames.Add(name);
		}

		internal void Consider(PdfDocument doc, nint annot, int count, ExternalPdfAnnotation item)
		{
			if (!ExternalDeletionTarget.Eligible(item) || AnnotPdfReader.HasOwnedMetadata(annot) || AnnotPdfReader.HasCloudPart(annot) ||
				AnnotPdfReader.IsCloudPart(annot) || FPDFAnnot_HasKey(annot, "PV_ParentId") != 0 ||
				FPDFAnnot_HasKey(annot, "RT") != 0 || FPDFAnnot_HasKey(annot, "GroupNesting") != 0 ||
				FPDFAnnot_HasKey(annot, "Popup") != 0 || FPDFAnnot_HasKey(annot, "Parent") != 0 ||
				FPDFAnnot_HasKey(annot, "StructParent") != 0 || FPDFAnnot_HasKey(annot, "OC") != 0 ||
				FPDFAnnot_HasKey(annot, "A") != 0 || FPDFAnnot_HasKey(annot, "AA") != 0 ||
				FPDFAnnot_HasKey(annot, "FS") != 0 || FPDFAnnot_HasKey(annot, "FT") != 0) return;
			string? name = FPDFAnnot_HasKey(annot, "NM") == 0 ? null : AnnotPdfReader.StringValue(annot, "NM", 8192);
			if (name != null && (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))) return;
			_candidates.Add(item.Index, new(_source ??= new(doc), doc.ContentVersion, count, name,
				AnnotPdfReader.StringValue(annot, "IT", 256)));
		}

		internal void Register(List<ExternalPdfAnnotation> rows, HashSet<int> parents)
		{
			foreach (var row in rows)
				if (_candidates.TryGetValue(row.Index, out var key) && !parents.Contains(row.Index) &&
					!_referenced.Contains(row.Index) && (key.Name == null || !_protectedNames.Contains(key.Name)))
					key.Register(row);
		}
	}

	public bool CanDeleteExternalAnnotations(IReadOnlyCollection<ExternalPdfAnnotation> selection)
	{
		if (!CanChangeExternalAnnotationLocks || selection is not { Count: > 0 }) return false;
		var unique = new HashSet<(int Page, int Index)>();
		foreach (var item in selection)
			if (item?.DeletionTarget is not { } key || !key.Source.TryGetTarget(out var source) ||
				source != this || key.Version != ContentVersion || (uint)item.Page >= (uint)PageCount ||
				(uint)item.Index >= (uint)key.Slots || !unique.Add((item.Page, item.Index))) return false;
		return true;
	}

	// Caller holds PdfiumGate. Only mutate a disposable copy of the current session.
	// Validate the entire batch first. Any native failure discards the whole copy.
	public void DeleteExternalAnnotations(IReadOnlyCollection<ExternalPdfAnnotation> selection)
	{
		ArgumentNullException.ThrowIfNull(selection);
		var items = selection.ToArray();
		if (!CanChangeExternalAnnotationLocks || items.FirstOrDefault()?.DeletionTarget is not { } first ||
			!first.Source.TryGetTarget(out var source) || !source.CanDeleteExternalAnnotations(items) ||
			source == this || source.PageCount != PageCount || !Editable(source) || !Editable(this))
			throw Changed();

		var targets = items.GroupBy(item => item.Page).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Index).ToArray());
		var handles = new Dictionary<int, nint>();
		var rectangles = new HashSet<FS_RECTF>();
		try
		{
			foreach (var (index, group) in targets)
			{
				nint page = OpenPage(this, index);
				handles.Add(index, page);
				_readerAnnotationPages.Remove(index);
				_annotationAppearanceUsage.Remove(index);
				var current = GetReaderAnnotations(index, page).External.ToDictionary(a => a.Index);
				var original = source.ReadExternalAnnotationsOnPage(index).ToDictionary(a => a.Index);
				nint live = OpenPage(source, index);
				try
				{
					foreach (var item in group)
					{
						if (!ReferenceEquals(original.GetValueOrDefault(item.Index), item) ||
							!current.TryGetValue(item.Index, out var copy) || !copy.CanDelete || !copy.MatchesSnapshot(item) ||
							copy.DeletionTarget!.Slots != item.DeletionTarget!.Slots ||
							copy.DeletionTarget.Name != item.DeletionTarget.Name ||
							copy.DeletionTarget.Intent != item.DeletionTarget.Intent ||
							!SameAppearance(live, page, item.Index, rectangles)) throw Changed();
					}
				}
				finally { FPDF_ClosePage(live); }
			}

			CheckDeletionReferences(handles, targets, rectangles);
			InvalidateReaderSource();
			InvalidatePageHandle();
			_externalAnnotationInventory = null;
			foreach (var (index, group) in targets)
			{
				nint page = handles[index];
				int count = FPDFPage_GetAnnotCount(page);
				foreach (var item in group)
					if (FPDFPage_RemoveAnnot(page, item.Index) == 0 || FPDFPage_GetAnnotCount(page) != --count)
						throw new IOException("Could not remove the selected PDF annotation.");
			}
		}
		finally
		{
			foreach (var page in handles.Values) FPDF_ClosePage(page);
		}

		static bool Editable(PdfDocument doc) => FPDF_GetSecurityHandlerRevision(doc.DocPtr) == -1 &&
			(FPDF_GetDocPermissions(doc.DocPtr) & (1u << 5)) != 0 && PdfSignatureProtection.CountSignedSignatures(doc.DocPtr) == 0;
	}

	private static InvalidOperationException Changed() =>
		new("The PDF annotation selection, its relationships or permissions have changed.");

	private static nint OpenPage(PdfDocument doc, int index)
	{
		nint page = FPDF_LoadPageMetadata(doc.DocPtr, index);
		return page != 0 ? page : throw new IOException("Could not read the PDF annotation page.");
	}

	// Do not decode large native appearances while loading the reader's inventory.
	private static bool SameAppearance(nint live, nint copy, int slot, HashSet<FS_RECTF> rectangles)
	{
		nint a = FPDFPage_GetAnnot(live, slot), b = FPDFPage_GetAnnot(copy, slot);
		try
		{
			if (a == 0 || b == 0 || FPDFPage_GetAnnotIndex(live, a) != slot || FPDFPage_GetAnnotIndex(copy, b) != slot)
				return false;
			if (FPDFAnnot_GetRect(b, out var box) == 0) return false;
			rectangles.Add(box);
			if (FPDFAnnot_HasKey(a, "AP") == 0) return FPDFAnnot_HasKey(b, "AP") == 0;
			byte[] original = new byte[64], candidate = new byte[64];
			return FPDFAnnot_GetLypdfAppearanceDigest(a, original, 64) != 0 &&
				FPDFAnnot_GetLypdfAppearanceDigest(b, candidate, 64) != 0 && original.AsSpan().SequenceEqual(candidate);
		}
		finally
		{
			if (a != 0) FPDFPage_CloseAnnot(a);
			if (b != 0) FPDFPage_CloseAnnot(b);
		}
	}

	// Malformed files may refer to a selected dictionary from another page, or
	// repeat the same indirect object in Annots. Never orphan a reply or popup.
	private void CheckDeletionReferences(Dictionary<int, nint> pages, Dictionary<int, ExternalPdfAnnotation[]> targets,
		HashSet<FS_RECTF> rectangles)
	{
		var selected = targets.ToDictionary(p => p.Key, p => p.Value.Select(a => a.Index).ToHashSet());
		for (int index = 0; index < PageCount; ++index)
		{
			bool borrowed = pages.TryGetValue(index, out nint page);
			if (!borrowed) page = OpenPage(this, index);
			try
			{
				int count = FPDFPage_GetAnnotCount(page);
				if (count < 0) throw Changed();
				for (int i = 0; i < count; ++i)
				{
					nint annot = FPDFPage_GetAnnot(page, i);
					if (annot == 0) throw Changed();
					try
					{
						CheckReference(annot, index, i);
						CheckLink(annot, "IRT");
						CheckLink(annot, "Parent");
						CheckLink(annot, "PV_CloudPart");
						CheckLink(annot, "Popup");
					}
					finally { FPDFPage_CloseAnnot(annot); }
				}
			}
			finally { if (!borrowed) FPDF_ClosePage(page); }
		}

		void CheckReference(nint annot, int index, int position)
		{
			// GetAnnotIndex scans the array. Only an identical native box can alias a target.
			if (FPDFAnnot_GetRect(annot, out var box) == 0 || !rectangles.Contains(box)) return;
			foreach (var (owner, targetPage) in pages)
			{
				int slot = FPDFPage_GetAnnotIndex(targetPage, annot);
				if (selected[owner].Contains(slot) && (index != owner || slot != position)) throw Changed();
			}
		}

		void CheckLink(nint annot, string key)
		{
			if (FPDFAnnot_HasKey(annot, key) == 0) return;
			nint linked = FPDFAnnot_GetLinkedAnnot(annot, key);
			if (linked == 0) return;
			try { CheckReference(linked, -1, -1); }
			finally { FPDFPage_CloseAnnot(linked); }
		}
	}
}
