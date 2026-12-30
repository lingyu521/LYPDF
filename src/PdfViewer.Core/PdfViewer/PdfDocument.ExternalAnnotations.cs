using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using PdfViewer.Annotations;

namespace PdfViewer;

public sealed record ExternalPdfAnnotation(int Page, int Index, int Subtype, PdfRect Area,
	string Subject, string Contents, string Author, uint Color)
{
	internal const int ReadOnlyFlag = 1 << 6;
	internal const int LockedFlag = 1 << 7;
	internal const int LockFlags = ReadOnlyFlag | LockedFlag;

	public int Flags { get; init; }
	public DateTime? Created { get; init; }
	public DateTime? Modified { get; init; }
	public int GroupParentIndex { get; init; } = -1;
	public bool IsReply { get; init; }
	internal string? ParentMarkupId { get; init; }
	public bool HasInvisibleCadShxAppearance { get; init; }
	public uint? StrokeColor { get; init; }
	public uint? FillColor { get; init; }
	public double? LineWidth { get; init; }
	public double? StrokeOpacity { get; init; }
	public double? FillOpacity { get; init; }
	public PdfMarkupLineStyle LineStyle { get; init; }
	public bool CanEditContents { get; init; }
	public (PdfPoint Start, PdfPoint End)? LineEndpoints { get; init; }
	public bool CanAdopt { get; internal init; }
	public bool IsImageMarkup { get; internal init; }
	public bool CanTranslateAsWhole { get; init; }
	public bool IsStyledLine { get; init; }
	public string StyledLineName { get; init; } = string.Empty;
	public double TextPatternScale { get; init; }
	public bool CanEditLineEndpoints { get; init; }
	public IReadOnlyList<PdfPoint>? PolylineVertices { get; init; }
	public bool CanEditPolylineVertices { get; init; }
	public bool IsLocked => (Flags & LockFlags) != 0;
	internal ExternalDeletionTarget? DeletionTarget => ExternalDeletionTarget.Lookup(this);
	public bool CanDelete => DeletionTarget != null;
	public bool CanEditStyledLineAppearance => IsStyledLine && !IsLocked &&
		(CanEditLineEndpoints || CanEditPolylineVertices);
	public bool IsCadShxText => Subtype == PdfiumNative.FPDF_ANNOT_SQUARE &&
		Author.Equals("AutoCAD SHX Text", StringComparison.OrdinalIgnoreCase);

	internal bool MatchesSnapshot(ExternalPdfAnnotation other) =>
		this with { PolylineVertices = other.PolylineVertices } == other &&
		(PolylineVertices ?? []).SequenceEqual(other.PolylineVertices ?? []);
}

public enum PdfMarkupLineStyle
{
	Unknown, Solid, Dashed, Cloudy, Other
}

public sealed partial class PdfDocument
{
	private const int HiddenAnnotation = 1 << 1;
	private const int NoViewAnnotation = 1 << 5;
	private static readonly Regex CadShxEmptyAppearance = new(
		@"\A\s*/GS\s+gs\s+0\s+0\s+0\s+RG\s+(?:[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)\s+){4}re\s+n\s*\z",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	private sealed record ReaderAnnotationPage(List<ExternalPdfAnnotation> External, List<int> Managed, List<int> NonPainting);
	private sealed record ExternalAnnotationInventory(int Version, IReadOnlyList<ExternalPdfAnnotation> Items);

	private readonly Dictionary<int, ReaderAnnotationPage> _readerAnnotationPages = new();
	private readonly Dictionary<int, AnnotationAppearanceUsage> _annotationAppearanceUsage = new();
	private volatile ExternalAnnotationInventory? _externalAnnotationInventory;
	private int _annotationPageCacheVersion = -1;

	public IReadOnlyList<ExternalPdfAnnotation>? LoadedExternalAnnotations =>
		_externalAnnotationInventory is { } current && current.Version == ContentVersion ? current.Items : null;

	// This writer uses the unencrypted, unsigned document history path.
	public bool CanReorderExternalAnnotations => !IsDisposed && AllowsEditRecovery;

	public bool CanChangeExternalAnnotationLocks => !IsDisposed && AllowsEditRecovery;

	public IReadOnlyList<ExternalPdfAnnotation> ReadExternalAnnotationsOnPage(int index)
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		if ((uint)index >= (uint)PageCount)
			return Array.Empty<ExternalPdfAnnotation>();
		if (_annotationPageCacheVersion == ContentVersion && _readerAnnotationPages.TryGetValue(index, out var cached))
			return cached.External.AsReadOnly();

		nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, index);
		if (page == 0)
			return Array.Empty<ExternalPdfAnnotation>();
		try
		{
			return GetReaderAnnotations(index, page).External.AsReadOnly();
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	// Apply to a private document snapshot with PdfiumGate held. Slots for page
	// links, widgets, popups, replies and the desktop overlay are kept in place.
	public void ReorderExternalAnnotations(int index, IReadOnlyList<int> order, IReadOnlySet<int> selected)
	{
		if (!CanReorderExternalAnnotations || (uint)index >= (uint)PageCount)
			throw new InvalidOperationException("External annotation order is not editable in this document.");
		nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, index);
		if (page == 0)
			throw new IOException("Could not load the page to reorder annotations.");
		try
		{
			var external = GetReaderAnnotations(index, page).External.Where(annotation => !annotation.IsReply).ToArray();
			var movableSlots = external.Select(annotation => annotation.Index).ToHashSet();
			if (order.Count != external.Length || !movableSlots.SetEquals(order) ||
				selected.Count == 0 || !selected.IsSubsetOf(movableSlots) ||
				external.Any(annotation => selected.Contains(annotation.Index) && annotation.IsLocked))
				throw new InvalidOperationException("The annotation selection or its edit permissions have changed.");

			int[] permutation = Enumerable.Range(0, PdfiumNative.FPDFPage_GetAnnotCount(page)).ToArray();
			for (int i = 0; i < external.Length; i++)
				permutation[external[i].Index] = order[i];
			if (PdfiumNative.FPDFPage_SetAnnotationOrder(page, permutation, (nuint)permutation.Length) == 0)
				throw new IOException("Could not write the new PDF annotation order.");
			InvalidateReaderSource();
			_readerAnnotationPages.Remove(index);
			_externalAnnotationInventory = null;
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(page);
		}
	}

	// Call on a private snapshot with the PDFium gate held. Update only the
	// annotation flags so its appearance, contents and links remain intact.
	public void SetExternalAnnotationLocks(IReadOnlyCollection<ExternalPdfAnnotation> selection, bool locked)
	{
		if (!CanChangeExternalAnnotationLocks || selection.Count == 0 || selection.Any(item => item.IsReply))
			throw new InvalidOperationException("External annotation locks are not editable in this document.");
		foreach (var group in selection.GroupBy(item => item.Page))
		{
			int index = group.Key;
			var current = ReadExternalAnnotationsOnPage(index).ToDictionary(item => item.Index);
			if (group.Any(item => !current.TryGetValue(item.Index, out var original) || !original.MatchesSnapshot(item)))
				throw new InvalidOperationException("The annotation selection or its edit permissions have changed.");
			nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, index);
			if (page == 0)
				throw new IOException("Could not load the page to change annotation locks.");
			try
			{
				foreach (var item in group)
				{
					nint annot = PdfiumNative.FPDFPage_GetAnnot(page, item.Index);
					if (annot == 0)
						throw new IOException("Could not open the identified annotation.");
					try
					{
						int flags = locked ? item.Flags | ExternalPdfAnnotation.LockedFlag :
							item.Flags & ~ExternalPdfAnnotation.LockFlags;
						if (flags != item.Flags && PdfiumNative.FPDFAnnot_SetFlags(annot, flags) == 0)
							throw new IOException("Could not write the PDF annotation lock.");
					}
					finally
					{
						PdfiumNative.FPDFPage_CloseAnnot(annot);
					}
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
			InvalidateReaderSource();
			_readerAnnotationPages.Remove(index);
			_externalAnnotationInventory = null;
		}
	}

	public (bool Stroke, bool Fill) ReadExternalAnnotationColorOptions(ExternalPdfAnnotation item)
	{
		if (!CanChangeExternalAnnotationLocks || (uint)item.Page >= (uint)PageCount)
			return default;
		nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, item.Page);
		if (page == 0)
			return default;
		try
		{
			nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, item.Index);
			if (annotation == 0)
				return default;
			try
			{
				var colors = ExternalMarkupColors.Read(annotation, item);
				return (colors != null, colors?.CanChangeFill == true);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
		}
		finally { PdfiumNative.FPDF_ClosePage(page); }
	}

	// Apply only to a detached document snapshot with PdfiumGate held. The
	// appearance and the Revu line style belong to the original PDF object.
	public void TranslateExternalAnnotation(ExternalPdfAnnotation item, PdfPoint delta)
	{
		if (!item.CanTranslateAsWhole || !float.IsFinite((float)delta.X) || !float.IsFinite((float)delta.Y))
			throw new InvalidOperationException("This PDF annotation cannot be moved.");

		if (item.IsImageMarkup)
		{
			SetExternalImageBounds(item, new(item.Area.X + delta.X, item.Area.Y + delta.Y, item.Area.Width, item.Area.Height));
			return;
		}
		ChangeExternalMarkup(item, (_, annotation) =>
			PdfiumNative.FPDFAnnot_TranslateLypdfStyledLine(annotation, (float)delta.X, -(float)delta.Y) != 0);
	}

	public void SetExternalImageBounds(ExternalPdfAnnotation item, PdfRect area)
	{
		if (!item.IsImageMarkup || !item.CanTranslateAsWhole || item.IsLocked ||
			!(Math.Abs(area.X) <= 1E8 && Math.Abs(area.Y) <= 1E8 &&
				area.Width is > 0 and <= 1E8 && area.Height is > 0 and <= 1E8))
			throw new InvalidOperationException("Invalid image markup geometry.");
		// Only change /Rect. Keep the original image, appearance and its coordinate system.
		ChangeExternalMarkup(item, (page, annotation) =>
		{
			if (!PdfPageBox.TryReadVisible(page, out var bounds) ||
				AnnotPdfReader.StringValue(annotation, "IT", 64) != "SquareImage") return false;
			var rect = new PdfiumNative.FS_RECTF
			{
				left = (float)(bounds.left + area.X), right = (float)(bounds.left + area.X + area.Width),
				top = (float)(bounds.top - area.Y), bottom = (float)(bounds.top - area.Y - area.Height)
			};
			return rect.right > rect.left && rect.top > rect.bottom && PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) != 0;
		});
	}

	public void SetExternalAnnotationLineEndpoints(ExternalPdfAnnotation item, PdfPoint start, PdfPoint end)
	{
		if (!item.CanEditLineEndpoints)
			throw new InvalidOperationException("This PDF annotation's endpoints cannot be edited.");

		ChangeExternalMarkup(item, (page, annotation) =>
		{
			if (!PdfPageBox.TryReadVisible(page, out var bounds))
				return false;
			var first = new PdfiumNative.FS_POINTF { x = (float)(bounds.left + start.X), y = (float)(bounds.top - start.Y) };
			var second = new PdfiumNative.FS_POINTF { x = (float)(bounds.left + end.X), y = (float)(bounds.top - end.Y) };
			return PdfiumNative.FPDFAnnot_SetLypdfStyledLineEndpoints(annotation, in first, in second) != 0;
		});
	}

	public void SetExternalAnnotationPolylineVertex(ExternalPdfAnnotation item, int index, PdfPoint target)
	{
		if (!item.CanEditPolylineVertices || item.PolylineVertices is not { } current ||
			(uint)index >= (uint)current.Count)
			throw new InvalidOperationException("This PDF annotation's vertices cannot be edited.");

		ChangeExternalMarkup(item, (page, annotation) =>
		{
			if (!PdfPageBox.TryReadVisible(page, out var bounds))
				return false;
			var vertices = new PdfiumNative.FS_POINTF[current.Count];
			for (int i = 0; i < vertices.Length; i++)
			{
				var point = i == index ? target : current[i];
				vertices[i] = new() { x = (float)(bounds.left + point.X), y = (float)(bounds.top - point.Y) };
			}
			return PdfiumNative.FPDFAnnot_SetLypdfStyledPolylineVertices(annotation, vertices, (nuint)vertices.Length) != 0;
		});
	}

	// Call on a detached document snapshot with the PDFium gate held.
	// The edit keeps the original PDF geometry and the Revu line style definition.
	public void SetExternalStyledLineAppearance(ExternalPdfAnnotation item, double? lineWidth, uint? strokeColor)
	{
		if (!item.CanEditStyledLineAppearance)
			throw new InvalidOperationException("This PDF annotation's line appearance cannot be edited.");
		if (lineWidth is double width && (!double.IsFinite(width) || width is < 0.01 or > 20))
			throw new ArgumentOutOfRangeException(nameof(lineWidth));
		if (lineWidth == null && strokeColor == null)
			return;

		int red = -1;
		int green = -1;
		int blue = -1;
		if (strokeColor is uint color)
		{
			red = (int)((color >> 16) & 255);
			green = (int)((color >> 8) & 255);
			blue = (int)(color & 255);
		}

		ChangeExternalMarkup(item, (_, annotation) => PdfiumNative.FPDFAnnot_SetLypdfStyledLineAppearance(
			annotation, (float)(lineWidth ?? -1), red, green, blue) != 0);
	}

	public AnnotSpec CustomizeExternalTextLine(ExternalPdfAnnotation item, TextLinePattern pattern)
	{
		if (!(item.TextPatternScale > 0) || !item.CanEditStyledLineAppearance || !pattern.IsValid())
			throw new InvalidOperationException("Cannot edit this text line.");
		AnnotSpec? adopted = null;
		var (width, height) = GetMediaBox(item.Page);
		ChangeExternalMarkup(item, (_, annotation) =>
		{
			adopted = TextLineInterop.ReadGeometry(annotation, height, pattern);
			if (adopted == null) return false;
			// Existing standard fields, replies, annotation order and creation date stay on the same object.
			if (PdfiumNative.FPDFAnnot_SetStringValue(annotation, "NM", adopted.Id) == 0 ||
				PdfiumNative.FPDFAnnot_SetStringValue(annotation, "PV_Spec",
					System.Text.Json.JsonSerializer.Serialize(adopted, AnnotPdfReader.JsonOptions)) == 0)
				return false;
			AnnotPdfWriter.WriteTextLineAppearance(annotation, adopted, width, height, 0);
			AnnotationAppearanceInterop.RecordAppearance(annotation, adopted);
			return true;
		});
		return adopted!;
	}

	// Native markups stay native until the user explicitly requests an editable copy in place.
	// Re-validate both the inventory and the actual object inside the document snapshot.
	public AnnotSpec AdoptExternalMarkup(ExternalPdfAnnotation item)
	{
		if (!item.CanAdopt || !ReadExternalAnnotationsOnPage(item.Page).Any(x => x.CanAdopt && x.MatchesSnapshot(item)))
			throw new InvalidOperationException("This annotation cannot be converted.");
		AnnotSpec? adopted = null;
		var media = KnownMediaBox(item.Page);
		ChangeExternalMarkup(item, (page, annotation) =>
		{
			adopted = ReadAdoptableMarkup(annotation, media.Top);
			if (adopted == null) throw new IOException("The original markup can no longer be parsed.");
			for (int i = 0, count = PdfiumNative.FPDFPage_GetAnnotCount(page); i < count; i++)
			{
				if (i == item.Index) continue;
				nint other = PdfiumNative.FPDFPage_GetAnnot(page, i);
				if (other == 0) continue;
				try
				{
					if (AnnotPdfReader.StringValue(other, "NM", 512) == adopted.Id)
						throw new IOException("Duplicate annotation identity.");
				}
				finally { PdfiumNative.FPDFPage_CloseAnnot(other); }
			}
			if (PdfiumNative.FPDFAnnot_SetStringValue(annotation, "PV_Spec",
				System.Text.Json.JsonSerializer.Serialize(adopted, AnnotPdfReader.JsonOptions)) == 0)
				return false;
			AnnotationAppearanceInterop.RecordAppearance(annotation, adopted);
			_annotationAppearanceUsage.Remove(item.Page);
			if (GetAnnotationAppearanceUsage(item.Page, page).Native.Contains(item.Index))
				throw new IOException("The original appearance must remain native.");
			return true;
		});
		return adopted!;
	}

	internal static AnnotSpec? ReadAdoptableMarkup(nint annotation, double height, bool inGroup = false)
	{
		const int blocked = AnnotPdfWriter.ANNOT_READONLY | AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS |
			AnnotPdfWriter.ANNOT_INVISIBLE | AnnotPdfWriter.ANNOT_HIDDEN | AnnotPdfWriter.ANNOT_NOVIEW;
		if ((PdfiumNative.FPDFAnnot_GetFlags(annotation) & blocked) != 0 || AnnotPdfReader.HasOwnedMetadata(annotation) ||
			(!inGroup && (PdfiumNative.FPDFAnnot_HasKey(annotation, "GroupNesting") != 0 ||
				PdfiumNative.FPDFAnnot_HasKey(annotation, "IRT") != 0)) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Measure") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Image") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "ITEx") != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "OC") != 0 ||
			!RevuMarkupInterop.IsUnrotated(annotation, "Rotation") ||
			(PdfiumNative.FPDFAnnot_GetSubtype(annotation) != PdfiumNative.FPDF_ANNOT_FREETEXT &&
				!RevuMarkupInterop.IsUnrotated(annotation, "Rotate")) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "AS") != 0) return null;
		return PdfiumNative.FPDFAnnot_GetSubtype(annotation) switch
		{
			PdfiumNative.FPDF_ANNOT_FREETEXT => BluebeamCalloutInterop.Read(annotation, 0, height,
				plain: PdfiumNative.FPDFAnnot_HasKey(annotation, "CL") == 0, inGroup: inGroup),
			PdfiumNative.FPDF_ANNOT_SQUARE or PdfiumNative.FPDF_ANNOT_CIRCLE or PdfiumNative.FPDF_ANNOT_POLYGON or
			PdfiumNative.FPDF_ANNOT_POLYLINE => BluebeamShapeInterop.Read(annotation, height, allowBasic: true, inGroup: inGroup),
			PdfiumNative.FPDF_ANNOT_LINE when StandardLineInterop.IsCandidate(annotation) =>
				StandardLineInterop.Read(annotation, height, null, allowRevu: true, inGroup: inGroup),
			_ => null
		};
	}

	private void ChangeExternalMarkup(ExternalPdfAnnotation item, Func<nint, nint, bool> change)
	{
		if (!CanChangeExternalAnnotationLocks ||
			!ReadExternalAnnotationsOnPage(item.Page).Any(candidate => candidate.MatchesSnapshot(item)))
			throw new InvalidOperationException("This PDF annotation cannot be edited.");

		nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, item.Page);
		if (page == 0)
			throw new IOException("Could not load the page containing the annotation.");
		try
		{
			nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, item.Index);
			if (annotation == 0)
				throw new IOException("Could not open the identified annotation.");
			try
			{
				if (!change(page, annotation))
					throw new IOException("Could not safely edit this PDF annotation.");
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
		}
		finally { PdfiumNative.FPDF_ClosePage(page); }
		InvalidateReaderSource();
		_readerAnnotationPages.Remove(item.Page);
		_externalAnnotationInventory = null;
	}

	// Update selected fields on a private snapshot. Keep geometry, authorship,
	// resources and unrelated appearance operators from the source document.
	public void SetExternalAnnotationDetails(ExternalPdfAnnotation item, string subject, string? contents,
		uint? stroke = null, uint? fill = null)
	{
		if (!CanChangeExternalAnnotationLocks || item.IsReply || item.IsLocked ||
			(contents != null && !item.CanEditContents) ||
			!ReadExternalAnnotationsOnPage(item.Page).Any(candidate => candidate.MatchesSnapshot(item)))
			throw new InvalidOperationException("This PDF annotation's details are not editable.");
		nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, item.Page);
		if (page == 0)
			throw new IOException("Could not open the page containing the annotation.");
		try
		{
			nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, item.Index);
			if (annotation == 0)
				throw new IOException("Could not open the identified annotation.");
			try
			{
				if ((stroke.HasValue || fill.HasValue) && ExternalMarkupColors.Read(annotation, item)?.Write(annotation, stroke, fill) != true)
					throw new IOException("Could not safely change the PDF annotation colors.");
				if ((subject != item.Subject && PdfiumNative.FPDFAnnot_SetStringValue(annotation, "Subj", subject) == 0) ||
					(contents != null && contents != item.Contents && PdfiumNative.FPDFAnnot_SetStringValue(annotation, "Contents", contents) == 0) ||
					PdfiumNative.FPDFAnnot_SetStringValue(annotation, "M", DateTime.UtcNow.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture)) == 0)
					throw new IOException("Could not update the PDF annotation details.");
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
		}
		finally { PdfiumNative.FPDF_ClosePage(page); }
		InvalidateReaderSource();
		_readerAnnotationPages.Remove(item.Page);
		_externalAnnotationInventory = null;
	}

	internal static DateTime? ReadAnnotationCreationDate(string raw)
	{
		var value = raw.AsSpan().Trim();
		if (value.StartsWith("D:", StringComparison.Ordinal))
			value = value[2..];
		int digits = value.IndexOfAny('Z', '+', '-');
		if (digits < 0)
			digits = value.Length;
		if (digits is < 4 or > 14 || digits % 2 != 0 ||
			!DateTime.TryParseExact(string.Concat(value[..digits], "00000101000000".AsSpan(digits)),
				"yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var created))
			return null;
		var zone = value[digits..];
		if (zone.IsEmpty)
			return created;
		if (zone.SequenceEqual("Z"))
			return DateTime.SpecifyKind(created, DateTimeKind.Utc).ToLocalTime();
		if (zone[0] is not ('+' or '-'))
			return null;
		string offset = zone.ToString().Replace("'", "");
		if (offset.Length is not (3 or 5) ||
			!int.TryParse(offset.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hour) || hour > 23)
			return null;
		int minutes = 0;
		if (offset.Length == 5 &&
			(!int.TryParse(offset.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes > 59))
			return null;
		long utcTicks = created.Ticks + (zone[0] == '+' ? -1L : 1L) * (60L * hour + minutes) * TimeSpan.TicksPerMinute;
		return utcTicks >= DateTime.MinValue.Ticks && utcTicks <= DateTime.MaxValue.Ticks
			? new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime() : null;
	}

	// Native entry points, page cache and the rendering mask are scoped to PdfiumGate.
	public IReadOnlyList<ExternalPdfAnnotation> ReadExternalAnnotations(CancellationToken cancellation = default)
	{
		ObjectDisposedException.ThrowIf(IsDisposed, this);
		if (LoadedExternalAnnotations is { } cached)
			return cached;
		var annotations = new List<ExternalPdfAnnotation>();
		for (int index = 0; index < PageCount; index++)
		{
			cancellation.ThrowIfCancellationRequested();
			if (_annotationPageCacheVersion == ContentVersion && _readerAnnotationPages.TryGetValue(index, out var pageInfo))
			{
				annotations.AddRange(pageInfo.External);
				continue;
			}
			nint page = PdfiumNative.FPDF_LoadPageMetadata(DocPtr, index);
			if (page == 0)
				continue;
			try
			{
				annotations.AddRange(GetReaderAnnotations(index, page).External);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
		_externalAnnotationInventory = new(ContentVersion, annotations.AsReadOnly());
		return _externalAnnotationInventory.Items;
	}

	private ReaderAnnotationPage GetReaderAnnotations(int index, nint page)
	{
		var appearance = GetAnnotationAppearanceUsage(index, page);
		if (_readerAnnotationPages.TryGetValue(index, out var cached))
			return cached;
		var info = new ReaderAnnotationPage(new(), new(), new());
		var linkedParents = new HashSet<int>();
		var managedCloudParts = new List<(int Part, int Parent)>();
		int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
		var deletion = count > 0 && AllowsEditRecovery ? new ExternalDeletionChecks() : null;
		if (count > 0)
		{
			bool hasBounds = PdfPageBox.TryReadVisible(page, out var pageBounds);
			var media = KnownMediaBox(index);
			bool canConvert = CanChangeExternalAnnotationLocks && media.IsValid && media.Left == 0 && media.Bottom == 0;
			for (int i = 0; i < count; i++)
			{
				nint annot = PdfiumNative.FPDFPage_GetAnnot(page, i);
				if (annot == 0)
				{
					deletion = null;
					continue;
				}
				try
				{
					bool hasParent = PdfiumNative.FPDFAnnot_HasKey(annot, "IRT") != 0;
					int parent = hasParent ? GetGroupParentIndex(page, annot) : -1;
					if (parent >= 0)
						linkedParents.Add(parent);
					deletion?.Observe(page, annot);
					int flags = PdfiumNative.FPDFAnnot_GetFlags(annot);
					if ((flags & (HiddenAnnotation | NoViewAnnotation)) != 0)
						continue;
					int subtype = PdfiumNative.FPDFAnnot_GetSubtype(annot);
					if (!IsMarkup(subtype))
						continue;
				if (appearance.SharedHatches.Contains(i) || appearance.SharedShapes.ContainsKey(i) ||
					appearance.SharedShapeParts.Contains(i))
					{
						info.Managed.Add(i);
						continue;
					}
					if (!appearance.Native.Contains(i) && AnnotPdfReader.HasOwnedMetadata(annot) &&
						AnnotPdfReader.ReadOwnedAnnotation(annot, AnnotationAssetStorage.For(this)) != null)
					{
						info.Managed.Add(i);
						if (AnnotPdfReader.HasCloudPart(annot))
						{
							nint cloud = PdfiumNative.FPDFAnnot_GetLinkedAnnot(annot, "PV_CloudPart");
							if (cloud != 0)
							{
								try
								{
									int slot = PdfiumNative.FPDFPage_GetAnnotIndex(page, cloud);
									if (slot >= 0)
										managedCloudParts.Add((slot, i));
								}
								finally { PdfiumNative.FPDFPage_CloseAnnot(cloud); }
							}
						}
						continue;
					}
					PdfRect area = default;
					if (hasBounds && PdfiumNative.FPDFAnnot_GetRect(annot, out var rect) != 0)
						area = new(Math.Min(rect.left, rect.right) - pageBounds.left, pageBounds.top - Math.Max(rect.top, rect.bottom),
							Math.Abs(rect.right - rect.left), Math.Abs(rect.top - rect.bottom));
					PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annot, out var style);
					uint color = style.Stroke == 0 ? 0xff808080 : style.Stroke;
					bool isGroupMember = hasParent && AnnotPdfReader.StringValue(annot, "RT", 32) == "Group";
					int groupParent = isGroupMember ? parent : -1;
					string author = AnnotPdfReader.StringValue(annot, "T", 8192);
					(PdfPoint Start, PdfPoint End)? endpoints = null;
					if (AllowsEditRecovery && hasBounds && !hasParent && subtype == PdfiumNative.FPDF_ANNOT_LINE &&
						PdfiumNative.FPDFAnnot_TranslateLypdfStyledLine(annot, 0, 0) != 0 &&
						PdfiumNative.FPDFAnnot_GetLine(annot, out var start, out var end) != 0)
					{
						endpoints = (new(start.x - pageBounds.left, pageBounds.top - start.y),
							new(end.x - pageBounds.left, pageBounds.top - end.y));
					}
					bool imageMarkup = subtype == PdfiumNative.FPDF_ANNOT_SQUARE && !hasParent &&
						(flags & AnnotPdfWriter.ANNOT_INVISIBLE) == 0 &&
						PdfiumNative.FPDFAnnot_HasKey(annot, "Image") != 0 &&
						PdfiumNative.FPDFAnnot_HasKey(annot, "GroupNesting") == 0 &&
						PdfiumNative.FPDFAnnot_HasKey(annot, "AP") != 0 &&
						AnnotPdfReader.StringValue(annot, "IT", 64) == "SquareImage";
					bool isStyledLine = (subtype is PdfiumNative.FPDF_ANNOT_LINE or PdfiumNative.FPDF_ANNOT_POLYLINE) &&
						PdfiumNative.FPDFAnnot_HasKey(annot, "LineStyle") != 0;
					bool nativePolyline = subtype == PdfiumNative.FPDF_ANNOT_POLYLINE && isStyledLine;
					var vertices = nativePolyline && AllowsEditRecovery && hasBounds && !hasParent &&
						PdfiumNative.FPDFAnnot_TranslateLypdfStyledLine(annot, 0, 0) != 0
							? ReadExternalPolylineVertices(annot, pageBounds) : null;
					string styledLineName = subtype == PdfiumNative.FPDF_ANNOT_LINE || nativePolyline
						? AnnotPdfReader.StringValue(annot, "LineStyleName", 1024) : string.Empty;
					info.External.Add(new(index, i, subtype, area, AnnotPdfReader.StringValue(annot, "Subj", 8192),
						AnnotPdfReader.StringValue(annot, "Contents", 65536), author, color)
					{
						Flags = flags,
						Created = ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annot, "CreationDate", 64)),
						Modified = ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annot, "M", 64)),
						GroupParentIndex = groupParent,
						IsReply = hasParent && groupParent < 0,
						ParentMarkupId = parent >= 0 ? ParentMarkupIdOf(annot) : null,
						StrokeColor = style.Stroke == 0 ? null : style.Stroke,
						FillColor = style.Fill == 0 ? null : style.Fill,
						LineWidth = style.Width >= 0 ? style.Width : null,
						StrokeOpacity = style.StrokeOpacity is >= 0 and <= 1 ? style.StrokeOpacity : null,
						FillOpacity = style.FillOpacity is >= 0 and <= 1 ? style.FillOpacity : null,
						LineStyle = (PdfMarkupLineStyle)style.LineStyle,
						LineEndpoints = endpoints,
						CanAdopt = canConvert && !hasParent && !isStyledLine && !appearance.Native.Contains(i) &&
							ReadAdoptableMarkup(annot, media.Top) != null && AnnotationAppearanceInterop.CanRecordAppearance(annot),
						IsImageMarkup = imageMarkup,
						CanTranslateAsWhole = endpoints.HasValue || vertices != null || canConvert && imageMarkup && hasBounds &&
							(flags & (ExternalPdfAnnotation.LockFlags | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) == 0 &&
							area.Width > 0 && area.Height > 0,
						IsStyledLine = isStyledLine,
						StyledLineName = styledLineName,
						TextPatternScale = styledLineName is "Gas" or "Hot Water"
							? PdfiumNative.FPDFAnnot_GetLypdfRevuTextScale(annot) : 0,
						CanEditLineEndpoints = endpoints.HasValue &&
							PdfiumNative.FPDFAnnot_ProbeLypdfStyledLineEndpoints(annot, 0, 0) != 0,
						PolylineVertices = vertices,
						CanEditPolylineVertices = vertices != null &&
							PdfiumNative.FPDFAnnot_ProbeLypdfStyledPolylineVertices(annot, 0, 0) != 0,
						CanEditContents = (subtype is PdfiumNative.FPDF_ANNOT_TEXT or PdfiumNative.FPDF_ANNOT_SQUARE
							or PdfiumNative.FPDF_ANNOT_CIRCLE or PdfiumNative.FPDF_ANNOT_POLYGON or PdfiumNative.FPDF_ANNOT_INK
							or PdfiumNative.FPDF_ANNOT_HIGHLIGHT or PdfiumNative.FPDF_ANNOT_UNDERLINE
							or PdfiumNative.FPDF_ANNOT_STRIKEOUT or PdfiumNative.FPDF_ANNOT_SQUIGGLY) &&
							PdfiumNative.FPDFAnnot_HasKey(annot, "Measure") == 0 &&
							PdfiumNative.FPDFAnnot_HasKey(annot, "RC") == 0,
						HasInvisibleCadShxAppearance = !hasParent && subtype == PdfiumNative.FPDF_ANNOT_SQUARE &&
							author.Equals("AutoCAD SHX Text", StringComparison.OrdinalIgnoreCase) && IsInvisibleCadShx(annot)
					});
					if (!hasParent) deletion?.Consider(this, annot, count, info.External[^1]);
					if (count >= DenseMarkupThreshold && CanReuseOriginalForReading && !hasParent &&
						IsNonPaintingReaderSquare(annot, info.External[^1]))
						info.NonPainting.Add(i);
				}
				finally
				{
					PdfiumNative.FPDFPage_CloseAnnot(annot);
				}
			}
		}
		foreach (var (part, parent) in managedCloudParts)
		{
			int row = info.External.FindIndex(item => item.Index == part && item.GroupParentIndex == parent);
			if (row >= 0)
			{
				info.External.RemoveAt(row);
				info.Managed.Add(part);
			}
		}
		if (linkedParents.Count != 0)
			for (int i = 0; i < info.External.Count; i++)
				if (info.External[i] is var item && linkedParents.Contains(item.Index) &&
					(item.HasInvisibleCadShxAppearance || item.CanTranslateAsWhole || item.CanAdopt))
					info.External[i] = item with
					{
						HasInvisibleCadShxAppearance = false, CanTranslateAsWhole = false, CanAdopt = false,
						CanEditLineEndpoints = false, CanEditPolylineVertices = false
					};
		info.NonPainting.RemoveAll(linkedParents.Contains);
		deletion?.Register(info.External, linkedParents);
		_readerAnnotationPages[index] = info;
		return info;

		// Links, widgets and subordinate popup windows have their own reader paths.
		static bool IsMarkup(int subtype) => subtype is PdfiumNative.FPDF_ANNOT_TEXT or
			(>= PdfiumNative.FPDF_ANNOT_FREETEXT and <= PdfiumNative.FPDF_ANNOT_INK) or 17 or 24 or 28;
	}

	private static IReadOnlyList<PdfPoint>? ReadExternalPolylineVertices(nint annotation, PdfiumNative.FS_RECTF bounds)
	{
		const ulong maxVertices = 512;
		ulong count = PdfiumNative.FPDFAnnot_GetVertices(annotation, [], 0);
		if (count is < 2 or > maxVertices)
			return null;
		var vertices = new PdfiumNative.FS_POINTF[(int)count];
		if (PdfiumNative.FPDFAnnot_GetVertices(annotation, vertices, count) != count ||
			vertices.Any(point => !float.IsFinite(point.x) || !float.IsFinite(point.y)))
			return null;
		return Array.AsReadOnly(vertices.Select(point =>
			new PdfPoint(point.x - bounds.left, bounds.top - point.y)).ToArray());
	}

	internal AnnotationAppearanceUsage GetAnnotationAppearanceUsage(int index, nint page)
	{
		if (_annotationPageCacheVersion != ContentVersion)
		{
			_readerAnnotationPages.Clear();
			_annotationAppearanceUsage.Clear();
			_annotationPageCacheVersion = ContentVersion;
		}
		if (!_annotationAppearanceUsage.TryGetValue(index, out var appearance))
		{
			// Managed annotation points use the zero-origin media box convention.
			var media = KnownMediaBox(index);
			double? height = media.IsValid && media.Left == 0 && media.Bottom == 0 ? media.Top : null;
			appearance = AnnotationAppearanceInterop.Classify(page, height);
			if (height.HasValue && AllowsEditRecovery)
				RevuMarkupInterop.Collect(DocPtr, page, height.Value, appearance, RevuImageInterop.DocumentBudget -
					_annotationAppearanceUsage.Values.Sum(v => v.Images.Values.Sum(image => image.Pixels.LongLength)));
			_annotationAppearanceUsage.Add(index, appearance);
		}
		return appearance;
	}

	private static bool IsInvisibleCadShx(nint annotation)
	{
		if (PdfiumNative.FPDFAnnot_GetBorder(annotation, out _, out _, out float width) == 0 || width != 0 ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "IC") != 0 || PdfiumNative.FPDFAnnot_HasKey(annotation, "Popup") != 0 ||
			PdfiumNative.FPDFAnnot_GetAP(annotation, 1, 0, 0) > 2 || PdfiumNative.FPDFAnnot_GetAP(annotation, 2, 0, 0) > 2)
			return false;
		uint bytes = PdfiumNative.FPDFAnnot_GetAP(annotation, 0, 0, 0);
		if (bytes == 2 || (bytes == 0 && PdfiumNative.FPDFAnnot_HasKey(annotation, "AP") == 0))
			return true;
		if (bytes < 2 || bytes > 1024 || bytes % 2 != 0)
			return false;
		nint buffer = Marshal.AllocHGlobal((int)bytes);
		try
		{
			return PdfiumNative.FPDFAnnot_GetAP(annotation, 0, buffer, bytes) == bytes &&
				CadShxEmptyAppearance.IsMatch(Marshal.PtrToStringUni(buffer, (int)bytes / 2 - 1)!);
		}
		finally
		{
			Marshal.FreeHGlobal(buffer);
		}
	}

	private static string? ParentMarkupIdOf(nint annot)
	{
		nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(annot, "IRT");
		if (parent == 0) return null;
		try { return AnnotPdfReader.StringValue(parent, "NM", 8192); }
		finally { PdfiumNative.FPDFPage_CloseAnnot(parent); }
	}

	private static int GetGroupParentIndex(nint page, nint annot, string key = "IRT")
	{
		nint parent = PdfiumNative.FPDFAnnot_GetLinkedAnnot(annot, key);
		if (parent == 0)
			return -1;
		try
		{
			return PdfiumNative.FPDFPage_GetAnnotIndex(page, parent);
		}
		finally
		{
			PdfiumNative.FPDFPage_CloseAnnot(parent);
		}
	}

	private IDisposable? BeginReaderAnnotationRender(int index, ref nint page, bool showExternalAnnotations, out int flags)
	{
		flags = PdfiumNative.RenderFlags;
		if (!showExternalAnnotations)
			return null;
		var info = GetReaderAnnotations(index, page);
		if (info.External.Count == 0)
			return null;
		flags |= PdfiumNative.FPDF_RENDER_ANNOT;
		if (page == _readerDisplay?._heldPage && ReferenceEquals(info, _readerDisplayInfo))
			return null;
		if (page == _heldPage && info.NonPainting.Count >= DenseMarkupThreshold &&
			CanReuseOriginalForReading && !_disableLineWeights && TryGetReaderDisplay(index, page, info, out var display))
		{
			page = display;
			return null;
		}
		return info.Managed.Count == 0 ? null : new ManagedAnnotationMask(page, info.Managed);
	}

	private sealed class ManagedAnnotationMask : IDisposable
	{
		private readonly List<(nint Handle, int Flags)> _masked = new();

		internal ManagedAnnotationMask(nint page, List<int> indices)
		{
			try
			{
				foreach (int index in indices)
				{
					nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, index);
					if (annotation == 0)
						throw new IOException("Could not access a managed annotation for rendering.");
					int flags = PdfiumNative.FPDFAnnot_GetFlags(annotation);
					_masked.Add((annotation, flags));
					if (PdfiumNative.FPDFAnnot_SetFlags(annotation, flags | HiddenAnnotation) == 0)
						throw new IOException("Could not mask a managed annotation during rendering.");
				}
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		public void Dispose()
		{
			bool restored = true;
			foreach (var (annotation, flags) in _masked)
			{
				try
				{
					restored &= PdfiumNative.FPDFAnnot_SetFlags(annotation, flags) != 0;
				}
				finally
				{
					PdfiumNative.FPDFPage_CloseAnnot(annotation);
				}
			}
			_masked.Clear();
			if (!restored)
				throw new IOException("Could not restore a managed annotation after rendering.");
		}
	}
}
