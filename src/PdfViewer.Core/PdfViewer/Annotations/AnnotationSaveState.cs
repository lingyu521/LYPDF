using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace PdfViewer.Annotations;

// A value snapshot of the editable annotations represented by a PDF revision.
// Asset digests keep large bitmap and PDF payloads out of the comparison JSON.
public sealed partial class AnnotationSaveState
{
	private sealed record Entry(string Id, string? RevuGroup, byte[] Metadata, byte[]? Raster, byte[]? Vector)
	{
		internal static Entry Capture(AnnotSpec spec, Dictionary<byte[], byte[]> hashes) => new(spec.Id,
			spec.Draft != null || spec.GroupId?.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal) == true
				? spec.GroupId : null,
			SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(spec, MetadataOptions)),
			Digest(spec.RasterBgra, hashes), Digest(spec.VectorPdf, hashes));

		private static byte[]? Digest(byte[]? asset, Dictionary<byte[], byte[]> hashes)
		{
			if (asset == null)
				return null;
			if (!hashes.TryGetValue(asset, out var digest))
			{
				digest = SHA256.HashData(asset);
				hashes.Add(asset, digest);
			}
			return digest;
		}

		internal bool Matches(Entry other) => Id == other.Id &&
			Metadata.AsSpan().SequenceEqual(other.Metadata) &&
			EqualAsset(Raster, other.Raster) && EqualAsset(Vector, other.Vector);

		private static bool EqualAsset(byte[]? left, byte[]? right) =>
			left == null ? right == null : right != null && left.AsSpan().SequenceEqual(right);
	}

	internal static readonly JsonSerializerOptions MetadataOptions = new(AnnotPdfReader.JsonOptions)
	{
		TypeInfoResolver = new DefaultJsonTypeInfoResolver
		{
			Modifiers =
			{
				info =>
				{
					if (info.Type != typeof(AnnotSpec))
						return;
					foreach (var property in info.Properties)
						if (property.Name is nameof(AnnotSpec.RasterBgra) or nameof(AnnotSpec.VectorPdf))
							property.ShouldSerialize = (_, _) => false;
				}
			}
		}
	};

	private readonly Dictionary<int, Entry[]> _pages;
	private AnnotationSaveState(Dictionary<int, Entry[]> pages) => _pages = pages;

	public static AnnotationSaveState Empty { get; } = new(new());

	public static AnnotationSaveState Capture(IReadOnlyDictionary<int, List<AnnotSpec>> pages)
	{
		var hashes = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
		return new(pages.Where(page => page.Value.Count != 0).ToDictionary(page => page.Key,
			page => page.Value.Select(spec => Entry.Capture(spec, hashes)).ToArray()));
	}

	// Keep the thumbnail cache key bounded even for pages containing large images.
	// Metadata and non-null asset digests are fixed-width. Presence bits distinguish
	// missing assets, empty assets, and the same bytes in different asset slots.
	public static string PageFingerprint(IReadOnlyList<AnnotSpec> annotations)
	{
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		var assets = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
		Span<byte> present = stackalloc byte[2];
		foreach (var spec in annotations)
		{
			var item = Entry.Capture(spec, assets);
			hash.AppendData(item.Metadata);
			present[0] = (byte)(item.Raster == null ? 0 : 1);
			present[1] = (byte)(item.Vector == null ? 0 : 1);
			hash.AppendData(present);
			if (item.Raster != null) hash.AppendData(item.Raster);
			if (item.Vector != null) hash.AppendData(item.Vector);
		}
		return Convert.ToHexString(hash.GetHashAndReset());
	}

	public bool Matches(IReadOnlyDictionary<int, List<AnnotSpec>> pages)
	{
		int count = 0;
		var hashes = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
		foreach (var (index, annotations) in pages)
		{
			if (annotations.Count == 0)
				continue;
			if (!_pages.TryGetValue(index, out var entries) || entries.Length != annotations.Count)
				return false;
			for (int i = 0; i < entries.Length; i++)
				if (entries[i].Id != annotations[i].Id || !entries[i].Matches(Entry.Capture(annotations[i], hashes)))
					return false;
			count++;
		}
		return count == _pages.Count;
	}

	public readonly record struct Delta(int Added, int Modified, int Removed, int Pages);

	private sealed record PageEdit(int Index, Dictionary<string, Entry> Existing, HashSet<string> Deleted,
		HashSet<string> Changed, List<AnnotSpec> Desired, AnnotSpec[] Fresh, HashSet<string> Detached)
	{
		public IEnumerable<AnnotSpec> Writes => Desired.Where(spec => Changed.Contains(spec.Id)).Concat(Fresh);
	}

	// Call on a private edit snapshot while holding the native gate. The source
	// state must describe this snapshot, even during document-level undo.
	public Delta Apply(PdfDocument snapshot, AnnotationSaveState desired,
		IReadOnlyDictionary<int, List<AnnotSpec>> annotations, AnnotationStorageMode storage = AnnotationStorageMode.PackEditedAssets,
		Func<AnnotSpec, AnnotSpec>? prepareWrite = null)
	{
		var edits = new List<PageEdit>();
		foreach (int index in _pages.Keys.Union(desired._pages.Keys))
		{
			if ((uint)index >= (uint)snapshot.PageCount)
				throw new IOException("Annotation changes refer to a missing PDF page.");
			Entry[] before = _pages.GetValueOrDefault(index) ?? [];
			Entry[] after = desired._pages.GetValueOrDefault(index) ?? [];
			var specs = annotations.GetValueOrDefault(index) ?? [];
			var reencode = storage == AnnotationStorageMode.PackEditedAssets ? null :
				specs.Where(spec => AnnotationAssetStorage.HasAssets(spec) ||
					storage == AnnotationStorageMode.LegacyEditableCopy && spec.Callout == AnnotationCallout.Cloud)
					.Select(spec => spec.Id).ToHashSet(StringComparer.Ordinal);
			if (reencode is not { Count: > 0 } && before.Length == after.Length &&
				before.Zip(after).All(pair => pair.First.Matches(pair.Second)))
				continue;

			var existing = before.ToDictionary(item => item.Id, StringComparer.Ordinal);
			var pending = after.ToDictionary(item => item.Id, StringComparer.Ordinal);
			var deleted = existing.Keys.Where(id => !pending.ContainsKey(id)).ToHashSet(StringComparer.Ordinal);
			var changed = pending.Values.Where(item => existing.TryGetValue(item.Id, out var original) &&
				(!original.Matches(item) || reencode?.Contains(item.Id) == true))
				.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
			var detached = new HashSet<string>(StringComparer.Ordinal);
			if (before.Any(s => s.RevuGroup != null))
			{
				// In-place replacement preserves /IRT links. When membership changes, detach
				// all surviving members together so a deleted primary never leaves orphans.
				var broken = before.Where(s => s.RevuGroup != null &&
						(!pending.TryGetValue(s.Id, out var next) || s.RevuGroup != next.RevuGroup))
					.Select(s => s.RevuGroup).ToHashSet(StringComparer.Ordinal);
				foreach (var entry in before)
					if (entry.RevuGroup != null && broken.Contains(entry.RevuGroup) && pending.ContainsKey(entry.Id))
						detached.Add(entry.Id);
				changed.UnionWith(detached);
			}
			if (prepareWrite != null)
				specs = specs.Select(spec => changed.Contains(spec.Id) || !existing.ContainsKey(spec.Id)
					? prepareWrite(spec) : spec).ToList();
			var fresh = specs.Where(item => !existing.ContainsKey(item.Id)).ToArray();
			edits.Add(new(index, existing, deleted, changed, specs, fresh, detached));
		}
		var assets = storage == AnnotationStorageMode.LegacyEditableCopy ? null :
			new AnnotationAssetStorage.WriteSession(snapshot, edits.SelectMany(edit => edit.Writes));
		foreach (var edit in edits)
			ApplyPage(snapshot, edit, assets, storage == AnnotationStorageMode.LegacyEditableCopy);
		return new(edits.Sum(edit => edit.Fresh.Length), edits.Sum(edit => edit.Changed.Count),
			edits.Sum(edit => edit.Deleted.Count), edits.Count);
	}

	// Updating only the rectangle preserves the original compressed /Image, its
	// soft mask and /AP. Style or group edits use the normal LYPDF image writer.
	private static bool TryMoveOriginalImage(nint page, int slot, double height, RevuImageInterop asset, AnnotSpec desired)
	{
		if (desired.Pts.Count != 2 || desired.Type != "stamp" || !desired.IsImageAnnotation) return false;
		nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, slot);
		if (annotation == 0) return false;
		try
		{
			var original = asset.Create(annotation, height);
			original.Pts = desired.Pts;
			original.StampBox = desired.StampBox;
			var hashes = new Dictionary<byte[], byte[]>();
			if (!Entry.Capture(original, hashes).Matches(Entry.Capture(desired, hashes))) return false;
			var rect = PdfContentOps.PtsToPdfRect(desired.Pts[0], desired.Pts[1], 0, height, 0);
			if (!(rect.right > rect.left && rect.top > rect.bottom) ||
				PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) == 0)
				throw new IOException("Cannot update the original image bounds.");
			return true;
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
	}

	private static void ApplyPage(PdfDocument snapshot, PageEdit edit, AnnotationAssetStorage.WriteSession? assets,
		bool combineCloudAppearance)
	{
		var (index, existing, deleted, changed, desired, fresh, detached) = edit;
		nint page = PdfiumNative.FPDF_LoadPage(snapshot.DocPtr, index);
		if (page == IntPtr.Zero)
			throw new IOException("Unable to load the page with annotation changes.");
		try
		{
			int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
			AnnotationAppearanceUsage? appearance = null;
			var replacedParts = new HashSet<int>();
			var previousBlendModes = new HashSet<int>();
			var positions = new Dictionary<string, int>(StringComparer.Ordinal);
			var pageOrder = new string?[count];
			bool syncClouds = !combineCloudAppearance && edit.Writes.Any(spec => spec.Callout == AnnotationCallout.Cloud);
			uint idLimit = checked((uint)(existing.Keys.Select(id => (id.Length + 1L) * 2).DefaultIfEmpty(2).Max()));
			for (int i = 0; existing.Count != 0 && i < count; i++)
			{
				nint handle = PdfiumNative.FPDFPage_GetAnnot(page, i);
				if (handle == IntPtr.Zero)
					continue;
				try
				{
					string id = AnnotPdfReader.StringValue(handle, "NM", idLimit);
					if (!existing.ContainsKey(id))
						continue;
					bool owned = AnnotPdfReader.HasOwnedMetadata(handle);
					bool hasCloudPart = AnnotPdfReader.HasCloudPart(handle);
					bool editing = changed.Contains(id) || deleted.Contains(id);
					if (!owned || (hasCloudPart || PdfiumNative.FPDFAnnot_HasKey(handle, "ITEx") != 0) && editing)
						appearance ??= snapshot.GetAnnotationAppearanceUsage(index, page);
					int partIndex = -1;
					bool sharedShape = appearance != null && appearance.SharedShapes.TryGetValue(i, out partIndex);
					if (!owned && !sharedShape && appearance?.SharedHatches.Contains(i) != true)
						continue;
					if (!positions.TryAdd(id, i))
						throw new IOException("An editable annotation ID is ambiguous on this PDF page.");
					if (changed.Contains(id) && PdfiumNative.FPDFAnnot_HasKey(handle, "BM") != 0)
						previousBlendModes.Add(i);
					pageOrder[i] = id;
					if (deleted.Contains(id) && PdfiumNative.FPDFAnnot_HasKey(handle, "Popup") != 0)
						CollectOwnedPopup(page, i, handle, replacedParts);
					if (editing && sharedShape && partIndex >= 0)
						replacedParts.Add(partIndex);
					syncClouds |= hasCloudPart;
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(handle); }
			}
			if (positions.Count != existing.Count)
				throw new IOException("An editable annotation could not be found on its original PDF page.");

			var (pageW, pageH) = snapshot.GetMediaBox(index);
			foreach (var spec in desired)
			{
				if (!changed.Contains(spec.Id))
					continue;
				int slot = positions[spec.Id];
				if (appearance != null && appearance.Images.TryGetValue(slot, out var image) &&
					TryMoveOriginalImage(page, slot, pageH, image, spec)) continue;
				bool sharedHatch = BluebeamHatchInterop.Supports(spec);
				bool recoverHatch = sharedHatch &&
					(appearance ??= snapshot.GetAnnotationAppearanceUsage(index, page)).SharedHatches.Contains(slot);
				AnnotPdfWriter.AppendAnnotation(page, spec, pageW, pageH, 0, snapshot.DocPtr, assets, combineCloudAppearance,
					replaceBlendMode: previousBlendModes.Contains(slot));
				if (sharedHatch)
					BluebeamHatchInterop.PreserveUnchangedTile(page, slot, PdfiumNative.FPDFPage_GetAnnotCount(page) - 1,
						pageH, recoverHatch, spec, AnnotationAssetStorage.For(snapshot));
				if (detached.Contains(spec.Id))
					CommitDetachedMember(page, slot);
				else if (PdfiumNative.FPDFAnnot_CommitReplacement(page, slot) == 0)
					throw new IOException("Unable to replace an editable annotation in place.");
			}
			for (int i = count - 1; i >= 0; i--)
				if ((replacedParts.Contains(i) || pageOrder[i] is { } id && deleted.Contains(id)) &&
					PdfiumNative.FPDFPage_RemoveAnnot(page, i) == 0)
					throw new IOException("Unable to remove a deleted editable annotation.");
			foreach (var spec in fresh)
				AnnotPdfWriter.AppendAnnotation(page, spec, pageW, pageH, 0, snapshot.DocPtr, assets, combineCloudAppearance);
			if (replacedParts.Count != 0)
				pageOrder = pageOrder.Where((_, slot) => !replacedParts.Contains(slot)).ToArray();
			RestorePageOrder(page, desired, pageOrder, deleted, fresh);
			if (syncClouds)
				AnnotPdfWriter.SyncCloudParts(page);
			if (fresh.Any(item => item.ParentId != null) ||
				desired.Any(item => item.ParentId is { } parent && (changed.Contains(item.Id) || deleted.Contains(parent))))
				AnnotPdfWriter.LinkReplies(page);
			AnnotPdfWriter.LinkDraftGroups(page, desired);
		}
		finally { PdfiumNative.FPDF_ClosePage(page); }
	}

	private static void CollectOwnedPopup(nint page, int slot, nint annotation, HashSet<int> removed)
	{
		nint popup = PdfiumNative.FPDFAnnot_GetLinkedAnnot(annotation, "Popup");
		if (popup == 0) return;
		try
		{
			if (AnnotPdfReader.StringValue(popup, "Subtype", 64) != "Popup") return;
			nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(popup, "Parent");
			if (parent == 0) return;
			try
			{
				int index = PdfiumNative.FPDFPage_GetAnnotIndex(page, popup);
				if (index >= 0 && index != slot && PdfiumNative.FPDFPage_GetAnnotIndex(page, parent) == slot)
					removed.Add(index);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(parent); }
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(popup); }
	}

	private static void CommitDetachedMember(nint page, int slot)
	{
		// Keep the PDF object identity: /Popup and other dictionaries can point back to it.
		// LYpdfium's CommitReplacement clears old group and reply links when its writer
		// markers are retired. Stage them on the disposable save snapshot only, then
		// verify both the markers and the old relationship are gone before saving.
		nint original = PdfiumNative.FPDFPage_GetAnnot(page, slot);
		if (original == 0) throw new IOException("Missing group member.");
		try
		{
			void Retire(string link, string marker)
			{
				if (PdfiumNative.FPDFAnnot_HasKey(original, link) == 0) return;
				if (PdfiumNative.FPDFAnnot_HasKey(original, marker) != 0 ||
					PdfiumNative.FPDFAnnot_SetStringValue(original, marker, "detach") == 0)
					throw new IOException("Unable to retire the original group link.");
			}
			Retire("GroupNesting", "PV_CloudPart");
			Retire("IRT", "PV_ParentId");
			if (PdfiumNative.FPDFAnnot_CommitReplacement(page, slot) == 0 ||
				PdfiumNative.FPDFAnnot_HasKey(original, "GroupNesting") != 0 ||
				PdfiumNative.FPDFAnnot_HasKey(original, "IRT") != 0 ||
				PdfiumNative.FPDFAnnot_HasKey(original, "RT") != 0 ||
				PdfiumNative.FPDFAnnot_HasKey(original, "PV_CloudPart") != 0 ||
				PdfiumNative.FPDFAnnot_HasKey(original, "PV_ParentId") != 0)
				throw new IOException("Unable to detach the original PDF group in place.");
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(original); }
	}

	private static void RestorePageOrder(nint page, List<AnnotSpec> desired, string?[] original,
		HashSet<string> deleted, AnnotSpec[] fresh)
	{
		var remaining = original.Where(id => id == null || !deleted.Contains(id)).ToArray();
		if (remaining.OfType<string>().Concat(fresh.Select(spec => spec.Id))
			.SequenceEqual(desired.Select(spec => spec.Id), StringComparer.Ordinal))
			return;

		var slots = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int i = 0; i < remaining.Length; i++)
			if (remaining[i] is { } id)
				slots.Add(id, i);
		for (int i = 0; i < fresh.Length; i++)
			slots.Add(fresh[i].Id, remaining.Length + i);

		var order = new List<int>(remaining.Length + fresh.Length);
		int next = 0;
		for (int i = 0; i < remaining.Length; i++)
		{
			if (remaining[i] == null)
			{
				order.Add(i);
				continue;
			}
			while (next < desired.Count)
			{
				int slot = slots[desired[next++].Id];
				order.Add(slot);
				if (slot < remaining.Length)
					break;
			}
		}
		for (; next < desired.Count; next++)
			order.Add(slots[desired[next].Id]);
		if (PdfiumNative.FPDFPage_SetAnnotationOrder(page, order.ToArray(), (nuint)order.Count) == 0)
			throw new IOException("Unable to preserve PDF annotation order.");
	}
}
