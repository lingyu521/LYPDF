using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

// Revu stores a flat group as a primary annotation plus /IRT links with /RT /Group.
// The primary need not paint first and may itself be the label. Never infer membership
// from adjacent indices, coincident rectangles or a matching title.
internal static class RevuMarkupInterop
{
	internal const string GroupPrefix = "Revu:";
	private sealed record Candidate(string Id, bool Owned, bool Nested, bool Linked, bool Standalone);

	internal static bool IsUnrotated(nint annotation, string key) =>
		PdfiumNative.FPDFAnnot_HasKey(annotation, key) == 0 ||
		SharedMarkupFields.ReadNumbers(annotation, key, 1) is [var degrees] && degrees % 360 == 0;

	internal static void Collect(nint document, nint page, double height, AnnotationAppearanceUsage usage, long imageBudget)
	{
		int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
		if (count <= 0 || count > 100000) return;
		var items = new Dictionary<int, Candidate>();
		var groups = new Dictionary<int, List<int>>();
		var referenced = new HashSet<int>();
		var ids = new HashSet<string>(StringComparer.Ordinal);
		var ambiguous = new HashSet<string>(StringComparer.Ordinal);
		for (int i = 0; i < count; i++)
		{
			nint a = PdfiumNative.FPDFPage_GetAnnot(page, i);
			if (a == 0) continue;
			try
			{
				string id = AnnotPdfReader.StringValue(a, "NM", 512);
				if (!ids.Add(id)) ambiguous.Add(id);
				bool linked = PdfiumNative.FPDFAnnot_HasKey(a, "IRT") != 0;
				if (!linked && PdfiumNative.FPDFAnnot_HasKey(a, "RT") != 0) continue;
				if (linked)
				{
					nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(a, "IRT");
					if (parent == 0) continue;
					int index;
					try { index = PdfiumNative.FPDFPage_GetAnnotIndex(page, parent); }
					finally { PdfiumNative.FPDFPage_CloseAnnot(parent); }
					if (index < 0) continue;
					if (AnnotPdfReader.StringValue(a, "RT", 32) != "Group")
					{
						referenced.Add(index);
						continue;
					}
					if (!groups.TryGetValue(index, out var children))
						groups[index] = children = new();
					children.Add(i);
				}
				if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl) ||
					usage.Native.Contains(i) || usage.SharedShapeParts.Contains(i) ||
					usage.SharedHatches.Contains(i) || usage.SharedShapes.ContainsKey(i) ||
					(PdfiumNative.FPDFAnnot_GetFlags(a) & (AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN |
						AnnotPdfWriter.ANNOT_NOVIEW | AnnotPdfWriter.ANNOT_READONLY | AnnotPdfWriter.ANNOT_LOCKED |
						AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) != 0) continue;
				bool nested = PdfiumNative.FPDFAnnot_HasKey(a, "GroupNesting") != 0;
				bool owned = AnnotPdfReader.HasOwnedMetadata(a);
				bool standalone = !linked && !nested && !owned && id.Length == 16 &&
					id.All(c => c is >= 'A' and <= 'Z') && (HasRevuSubject(a) ||
					AnnotPdfReader.StringValue(a, "IT", 64) == "SquareImage");
				if (linked || nested || standalone)
					items[i] = new(id, owned, nested, linked, standalone);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(a); }
		}

		foreach (var (parent, children) in groups)
		{
			if (!items.TryGetValue(parent, out var primary) || primary.Linked || !primary.Nested ||
				children.Count > 1024 || children.Any(i => groups.ContainsKey(i) ||
					!items.TryGetValue(i, out var child) || child.Nested)) continue;
			string group = GroupPrefix + primary.Id;
			// Reject the entire set when even one child is locked, unsupported or a reply target.
			if (!Readable(parent, group) || !children.All(i => Readable(i, group))) continue;
			Register(parent, group);
			foreach (int child in children) Register(child, group);
		}
		foreach (var (slot, candidate) in items)
			if (candidate.Standalone && !groups.ContainsKey(slot) && Readable(slot, null))
				Register(slot, null);

		bool Readable(int slot, string? group)
		{
			var item = items[slot];
			if (referenced.Contains(slot) || ambiguous.Contains(item.Id)) return false;
			nint a = PdfiumNative.FPDFPage_GetAnnot(page, slot);
			if (a == 0) return false;
			try
			{
				if (item.Owned) return AnnotPdfReader.ReadOwnedAnnotation(a)?.GroupId == group;
				if (group == null && PdfiumNative.FPDFAnnot_HasKey(a, "Image") != 0)
				{
					var image = RevuImageInterop.Read(document, page, a, imageBudget);
					if (image == null) return false;
					imageBudget -= image.Pixels.Length;
					usage.Images.Add(slot, image);
					return true;
				}
				return PdfiumNative.FPDFAnnot_HasKey(a, "AP") != 0 &&
					PdfDocument.ReadAdoptableMarkup(a, height, inGroup: group != null) is { } spec && spec.Id == item.Id;
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(a); }
		}

		void Register(int slot, string? group)
		{
			if (items[slot].Owned) return;
			usage.DirectMarkups.Add(slot, group);
			usage.SharedShapes.Add(slot, -1);
		}
	}

	private static bool HasRevuSubject(nint a) =>
		AnnotPdfReader.StringValue(a, "Subj", 128) is "Text Box" or "Callout" or "Ellipse" or
			"Rectangle" or "Polygon" or "Cloud" or "Line" or "Polyline" or "PolyLine";
}
