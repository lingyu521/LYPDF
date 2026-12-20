using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Annotations;

internal sealed record AnnotationAppearanceUsage(HashSet<int> Native, HashSet<int> SharedHatches,
	Dictionary<int, int> SharedShapes, HashSet<int> SharedShapeParts)
{
	// Only immutable membership data is cached. Each document snapshot gets independent specs.
	internal Dictionary<int, string?> DirectMarkups { get; } = new();
	internal Dictionary<int, RevuImageInterop> Images { get; } = new();
	internal HashSet<int> RevisedGroupOvals { get; } = new();
}

internal static class AnnotationAppearanceInterop
{
	private sealed record SharedConstraints(HashSet<string> DuplicateIds,
		List<(int Index, PdfiumNative.FS_RECTF Rect)> Foreign, Dictionary<int, int> GroupParts,
		HashSet<int> ReferencedParts);

	private const string AppearanceDigestKey = "PV_APDigest";
	private const int DigestLength = 64;
	private const int VisibleMask = AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN | AnnotPdfWriter.ANNOT_NOVIEW;

	internal static string DefaultSubject(AnnotSpec spec) => spec.Measurement is { } measurement
		? string.IsNullOrWhiteSpace(measurement.Name) ? MeasurementGeometry.Name(measurement.Kind) : measurement.Name
		: spec.Type switch
		{
			"rect" => "Rectangle",
			"ellipse" => "Ellipse",
			"polygon" => spec.LineStyle == LineStyles.RevisionCloud ? "Cloud" : "Polygon",
			"polyline" => "Polyline",
			"line" => "Line",
			"arc" => "Arc",
			"pen" => "Pen",
			"text" => spec.Callout == AnnotationCallout.Cloud ? "Cloud+" : spec.HasCallout ? "Callout" : "Text Box",
			"stamp" => spec.IsImageAnnotation ? "Image" : "Stamp",
			"snapshot" => "Snapshot",
			"highlight" => "Highlight",
			"underline" => "Underline",
			"strikeout" => "Strikeout",
			"squiggly" => "Squiggly",
			_ => ""
		};

	internal static void RecordAppearance(nint annotation, AnnotSpec spec)
	{
		// Media can share large resources across hundreds of stamps. Its
		// legacy PDF modification-date check avoids rehashing those assets.
		string? digest = spec.RasterBgra != null || spec.VectorPdf != null ? null : Digest(annotation);
		if (PdfiumNative.FPDFAnnot_SetStringValue(annotation, AppearanceDigestKey, digest ?? "") == 0)
			throw new IOException("Cannot record the saved PDF annotation appearance.");
	}

	internal static bool CanRecordAppearance(nint annotation) => Digest(annotation) != null;

	private static string? Digest(nint annotation)
	{
		byte[] digest = new byte[DigestLength];
		return PdfiumNative.FPDFAnnot_GetLypdfAppearanceDigest(annotation, digest, (nuint)digest.Length) != 0
			? Convert.ToHexString(digest)
			: null;
	}

	internal static AnnotationAppearanceUsage Classify(nint page, double? pageHeight = null)
	{
		var result = new HashSet<int>();
		var sharedHatches = new HashSet<int>();
		var sharedShapes = new Dictionary<int, int>();
		var sharedShapeParts = new HashSet<int>();
		var usage = new AnnotationAppearanceUsage(result, sharedHatches, sharedShapes, sharedShapeParts);
		var upperAppearances = new List<PdfiumNative.FS_RECTF>();
		SharedConstraints? sharedConstraints = null;
		int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
		for (int index = count - 1; index >= 0; index--)
		{
			nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, index);
			if (annotation == 0)
				continue;
			try
			{
				bool owned = AnnotPdfReader.HasOwnedMetadata(annotation);
				bool namedHatch = pageHeight != null && PdfiumNative.FPDFAnnot_HasKey(annotation, "PatternName") != 0;
				if (!owned && !namedHatch && (pageHeight == null || !IsSharedShapeCandidate(annotation)))
					continue;
				bool visible = (PdfiumNative.FPDFAnnot_GetFlags(annotation) & VisibleMask) == 0;
				bool revised = false;
				if (owned)
				{
					string saved = AnnotPdfReader.StringValue(annotation, AppearanceDigestKey, DigestLength * 4 + 2);
					revised = saved.Length != 0
						? !visible || AppearanceChangedOutsideLypdf(annotation, saved)
						: visible && LegacyModifiedOutsideLypdf(annotation);
				}

				bool hasRect = PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) != 0;
				if (AnnotPdfReader.HasCloudPart(annotation))
				{
					nint part = PdfiumNative.FPDFAnnot_GetLinkedAnnot(annotation, "PV_CloudPart");
					try
					{
						revised |= !IntactCloudPart(page, index, part);
						if (hasRect && part != 0 && PdfiumNative.FPDFAnnot_GetRect(part, out var cloud) != 0)
						{
							rect.left = Math.Min(rect.left, cloud.left);
							rect.right = Math.Max(rect.right, cloud.right);
							rect.bottom = Math.Min(rect.bottom, cloud.bottom);
							rect.top = Math.Max(rect.top, cloud.top);
						}
					}
					finally { if (part != 0) PdfiumNative.FPDFPage_CloseAnnot(part); }
				}
				bool overlapsNative = visible && hasRect && upperAppearances.Any(upper => Intersect(rect, upper));
				if (pageHeight != null && (!owned || revised) && visible && hasRect && !overlapsNative &&
					(IsSharedShapeCandidate(annotation) || revised && BluebeamShapeInterop.IsRevisedFillCandidate(annotation)))
				{
					var constraints = sharedConstraints ??= CollectSharedConstraints(page, count);
					int partIndex = constraints.GroupParts.GetValueOrDefault(index, -1);
					if (constraints.ReferencedParts.Contains(partIndex))
						partIndex = -2;
					if (partIndex >= 0)
					{
						nint part = PdfiumNative.FPDFPage_GetAnnot(page, partIndex);
						if (part == 0)
							partIndex = -2;
						else
						{
							try
							{
								if (PdfiumNative.FPDFAnnot_HasKey(part, "Popup") != 0 ||
									PdfiumNative.FPDFAnnot_GetRect(part, out var partBounds) == 0)
									partIndex = -2;
								else
									rect = ContainingRect(rect, partBounds);
							}
							finally { PdfiumNative.FPDFPage_CloseAnnot(part); }
						}
					}

					// Cloud+ has two physically separate paint positions. Admit it as one
					// object only when no foreign appearance can overlap either position.
					int first = partIndex >= 0 ? Math.Min(index, partIndex) : index;
					if (partIndex >= -1 && !upperAppearances.Any(upper => Intersect(rect, upper)) &&
						!OverlapsForeign(rect, first, index, partIndex, constraints) &&
						ReadSharedShape(page, annotation, partIndex, pageHeight!.Value) is { } shape &&
						!constraints.DuplicateIds.Contains(shape.Id))
					{
						sharedShapes.Add(index, partIndex);
						if (partIndex >= 0)
							sharedShapeParts.Add(partIndex);
						continue;
					}
				}
				if (namedHatch && (!owned || revised) && visible && hasRect && !overlapsNative &&
					BluebeamHatchInterop.Read(annotation, pageHeight!.Value) is { } hatch)
				{
					var constraints = sharedConstraints ??= CollectSharedConstraints(page, count);
					if (!constraints.DuplicateIds.Contains(hatch.Id) &&
						!OverlapsForeign(rect, index, index, -1, constraints))
					{
						sharedHatches.Add(index);
						continue;
					}
				}
				if (!owned || (!revised && !overlapsNative))
					continue;
				result.Add(index);
				// Leave these native unless the entire external markup group passes validation.
				if (visible && revised && hasRect && !overlapsNative &&
					PdfiumNative.FPDFAnnot_GetSubtype(annotation) == PdfiumNative.FPDF_ANNOT_CIRCLE &&
					PdfiumNative.FPDFAnnot_HasKey(annotation,"GroupNesting") != 0)
					usage.RevisedGroupOvals.Add(index);
				// If a native mark is above a local mark they must render in the
				// same PDF pass where their appearances overlap.
				if (visible && hasRect)
					upperAppearances.Add(rect);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
		}
		return usage;

		bool OverlapsForeign(PdfiumNative.FS_RECTF rect, int first, int index, int partIndex,
			SharedConstraints constraints) => constraints.Foreign.Any(upper =>
				upper.Index > first && upper.Index != index && upper.Index != partIndex &&
				!sharedHatches.Contains(upper.Index) && !sharedShapes.ContainsKey(upper.Index) &&
				!sharedShapeParts.Contains(upper.Index) && Intersect(rect, upper.Rect));
	}

	private static bool IsSharedShapeCandidate(nint annotation) =>
		BluebeamCalloutInterop.IsCandidate(annotation) || BluebeamShapeInterop.IsCandidate(annotation) ||
		BluebeamArcInterop.IsCandidate(annotation) || StandardLineInterop.IsCandidate(annotation) || TextLineInterop.IsCandidate(annotation);

	internal static AnnotSpec? ReadSharedShape(nint page, nint annotation, int partIndex,
		double pageHeight, AnnotSpec? previous = null)
	{
		if (TextLineInterop.IsCandidate(annotation))
			return partIndex < 0 ? TextLineInterop.ReadRevision(annotation, pageHeight, previous) : null;
		if (StandardLineInterop.IsCandidate(annotation))
			return partIndex < 0 ? StandardLineInterop.Read(annotation, pageHeight, previous) : null;
		if (BluebeamArcInterop.IsCandidate(annotation))
			return partIndex < 0 ? BluebeamArcInterop.Read(annotation, pageHeight, previous) : null;
		if (!BluebeamCalloutInterop.IsCandidate(annotation))
		{
			if (partIndex >= 0) return null;
			return BluebeamShapeInterop.IsCandidate(annotation)
				? BluebeamShapeInterop.Read(annotation, pageHeight, previous)
				: BluebeamShapeInterop.ReadRevisedFill(annotation, pageHeight, previous);
		}
		nint part = partIndex >= 0 ? PdfiumNative.FPDFPage_GetAnnot(page, partIndex) : 0;
		if (partIndex >= 0 && part == 0)
			return null;
		try { return BluebeamCalloutInterop.Read(annotation, part, pageHeight, previous); }
		finally { if (part != 0) PdfiumNative.FPDFPage_CloseAnnot(part); }
	}

	private static SharedConstraints CollectSharedConstraints(nint page, int count)
	{
		var ids = new HashSet<string>(StringComparer.Ordinal);
		var duplicates = new HashSet<string>(StringComparer.Ordinal);
		var foreign = new List<(int, PdfiumNative.FS_RECTF)>();
		var groupParts = new Dictionary<int, int>();
		var referencedParts = new HashSet<int>();
		for (int slot = 0; slot < count; slot++)
		{
			nint other = PdfiumNative.FPDFPage_GetAnnot(page, slot);
			if (other == 0)
				continue;
			try
			{
				string id = AnnotPdfReader.StringValue(other, "NM", 512);
				if (id.Length > 0 && !ids.Add(id))
					duplicates.Add(id);
				if (PdfiumNative.FPDFAnnot_HasKey(other, "IRT") != 0)
				{
					nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(other, "IRT");
					if (parent != 0)
					{
						try
						{
							int parentIndex = PdfiumNative.FPDFPage_GetAnnotIndex(page, parent);
							if (parentIndex >= 0)
							{
								referencedParts.Add(parentIndex);
								if (AnnotPdfReader.StringValue(other, "RT", 32) == "Group" &&
									!groupParts.TryAdd(parentIndex, slot))
									groupParts[parentIndex] = -2;
							}
						}
						finally { PdfiumNative.FPDFPage_CloseAnnot(parent); }
					}
				}
				// Keep geometry in the native pass if a foreign appearance must
				// remain above it. The PDF metadata is scanned once for the page.
				if (!AnnotPdfReader.HasOwnedMetadata(other) &&
					(PdfiumNative.FPDFAnnot_GetFlags(other) & VisibleMask) == 0 &&
					PdfiumNative.FPDFAnnot_HasKey(other, "AP") != 0 &&
					PdfiumNative.FPDFAnnot_GetRect(other, out var bounds) != 0)
					foreign.Add((slot, bounds));
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(other); }
		}
		return new(duplicates, foreign, groupParts, referencedParts);
	}

	private static PdfiumNative.FS_RECTF ContainingRect(PdfiumNative.FS_RECTF a, PdfiumNative.FS_RECTF b)
	{
		a.left = Math.Min(a.left, b.left);
		a.right = Math.Max(a.right, b.right);
		a.bottom = Math.Min(a.bottom, b.bottom);
		a.top = Math.Max(a.top, b.top);
		return a;
	}

	private static bool IntactCloudPart(nint page, int parentIndex, nint part)
	{
		if (part == 0 || !AnnotPdfReader.IsCloudPart(part) || PdfiumNative.FPDFPage_GetAnnotIndex(page, part) < 0 ||
			(PdfiumNative.FPDFAnnot_GetFlags(part) & VisibleMask) != 0 ||
			AnnotPdfReader.StringValue(part, "RT", 32) != "Group")
			return false;
		nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(part, "IRT");
		if (parent == 0)
			return false;
		try
		{
			if (PdfiumNative.FPDFPage_GetAnnotIndex(page, parent) != parentIndex)
				return false;
			string saved = AnnotPdfReader.StringValue(part, AppearanceDigestKey, DigestLength * 4 + 2);
			return saved.Length != 0 && !AppearanceChangedOutsideLypdf(part, saved);
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(parent); }
	}

	private static bool AppearanceChangedOutsideLypdf(nint annotation, string saved)
	{
		string? current = Digest(annotation);
		if (current == saved)
			return false;
		// Revu can reserialize floats in unrelated annotation dictionaries on save.
		// Preserve editability if the rendered stream data and modification date agree.
		return current == null || saved.Length != DigestLength * 2 ||
			!current.AsSpan(DigestLength).SequenceEqual(saved.AsSpan(DigestLength)) || LegacyModifiedOutsideLypdf(annotation);
	}

	private static bool LegacyModifiedOutsideLypdf(nint annotation)
	{
		string created = AnnotPdfReader.StringValue(annotation, "CreationDate", 64);
		string modified = AnnotPdfReader.StringValue(annotation, "M", 64);
		// Earlier LYPDF writers set both fields from AnnotSpec.Created.
		return created.Length != 0 && modified.Length != 0 && created != modified;
	}

	private static bool Intersect(PdfiumNative.FS_RECTF a, PdfiumNative.FS_RECTF b) =>
		Math.Min(a.left, a.right) < Math.Max(b.left, b.right) &&
		Math.Min(b.left, b.right) < Math.Max(a.left, a.right) &&
		Math.Min(a.bottom, a.top) < Math.Max(b.bottom, b.top) &&
		Math.Min(b.bottom, b.top) < Math.Max(a.bottom, a.top);
}
