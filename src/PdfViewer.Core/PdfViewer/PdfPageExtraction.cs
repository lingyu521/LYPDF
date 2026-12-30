// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static PdfViewer.PdfiumNative;

namespace PdfViewer;

public sealed class PdfExtractionException : IOException
{
	private readonly int[] _pages;
	public string Code { get; }
	public int[] Pages => (int[])_pages.Clone();

	internal PdfExtractionException(string code, IEnumerable<int>? pages = null, Exception? inner = null)
		: base("PDF page extraction failed (" + code + ").", inner)
	{
		Code = code;
		_pages = pages?.Distinct().ToArray() ?? [];
	}
}

// A plan is tied to a single private, savable document. It never owns a native handle.
public sealed class PdfExtractionPlan
{
	internal readonly PdfDocument Source;
	internal readonly int Version;
	internal readonly int[] Order;
	internal readonly Dictionary<int, int> Map;
	internal readonly Dictionary<int, IReadOnlyList<PdfLinkAnnotation>> Links;
	internal readonly List<OutlineItem> Bookmarks;
	private readonly int[] _bookmarkPages;
	private readonly int[] _droppedPages;

	public int[] Pages => (int[])Order.Clone();
	public bool KeepBookmarks { get; }
	public int DroppedLinkCount { get; }
	public int[] DroppedLinkPages => (int[])_droppedPages.Clone();
	public bool RequiresBookmarkOmission { get; }
	public int[] BookmarkPages => (int[])_bookmarkPages.Clone();

	internal PdfExtractionPlan(PdfDocument source, int[] order, Dictionary<int, int> map,
		Dictionary<int, IReadOnlyList<PdfLinkAnnotation>> links, bool keepBookmarks,
		List<OutlineItem> bookmarks, int[]? unsafeBookmarks)
	{
		Source = source;
		Version = source.ContentVersion;
		Order = order;
		Map = map;
		Links = links;
		KeepBookmarks = keepBookmarks;
		Bookmarks = bookmarks;
		RequiresBookmarkOmission = unsafeBookmarks != null;
		_bookmarkPages = unsafeBookmarks ?? [];
		var dropped = links.Values.SelectMany(group => group).Where(Drops).ToList();
		DroppedLinkCount = dropped.Count;
		_droppedPages = dropped.Select(l => l.Page).Distinct().ToArray();
	}

	internal bool Drops(PdfLinkAnnotation link) =>
		link.Target.Kind == PdfLinkKind.Page && !Map.ContainsKey(link.Target.Page);
}

// Caller holds PdfiumGate for each operation. User interaction and final commit are outside Core.
public static partial class PdfPageExtraction
{
	public static void CheckSource(PdfDocument source)
	{
		ArgumentNullException.ThrowIfNull(source);
		if (source.IsDisposed) throw new PdfExtractionException("Changed");
		if (source.HasSignatures || PdfSignatureProtection.CountSignedSignatures(source.DocPtr) != 0)
			throw new PdfExtractionException("Signed");
		// Import produces an unencrypted file. Do not silently strip protection, even
		// if an owner password gave PDFium a more permissive effective permission mask.
		if (!source.AllowsEditRecovery || FPDF_GetSecurityHandlerRevision(source.DocPtr) != -1 ||
			(FPDF_GetDocPermissions(source.DocPtr) & (1u << 4)) == 0)
			throw new PdfExtractionException("Permission");
	}

	internal static Dictionary<int, int> MapPages(int pageCount, int[] pages)
	{
		if (pages.Length == 0 || pages.Length > pageCount)
			throw new PdfExtractionException("Selection");
		var map = new Dictionary<int, int>(pages.Length);
		for (int i = 0; i < pages.Length; i++)
			if ((uint)pages[i] >= pageCount || !map.TryAdd(pages[i], i))
				throw new PdfExtractionException("Selection");
		return map;
	}

	public static PdfExtractionPlan Preflight(PdfDocument source, int[] pages, bool keepBookmarks,
		CancellationToken cancellation = default)
	{
		cancellation.ThrowIfCancellationRequested();
		CheckSource(source);
		int[] order = pages == null ? [] : (int[])pages.Clone();
		var map = MapPages(source.PageCount, order);

		var links = new Dictionary<int, IReadOnlyList<PdfLinkAnnotation>>();
		List<int> widgets = [], invalidLinks = [];
		foreach (int p in order)
		{
			cancellation.ThrowIfCancellationRequested();
			if (source.HasWidgetOnPage(p))
			{
				widgets.Add(p);
				continue;
			}
			var items = PdfLinks.ReadPage(source, p);
			if (items.Count == 0) continue;
			if (items.Any(link => !CanPreserve(link.Target, source.PageCount)))
				invalidLinks.Add(p);
			links.Add(p, items);
		}
		if (widgets.Count != 0) throw new PdfExtractionException("Widget", widgets);
		if (invalidLinks.Count != 0) throw new PdfExtractionException("Link", invalidLinks);
		var bookmarks = PrepareNavigation(source, map, links, keepBookmarks, cancellation, out var unsafeBookmarks);
		cancellation.ThrowIfCancellationRequested();
		return new(source, order, map, links, keepBookmarks, bookmarks, unsafeBookmarks);
	}

	public static void Write(PdfDocument source, PdfExtractionPlan plan, string stagingPath,
		bool confirmRemoveLinks, CancellationToken cancellation = default, Action<int, int>? progress = null)
	{
		ArgumentNullException.ThrowIfNull(plan);
		cancellation.ThrowIfCancellationRequested();
		if (!ReferenceEquals(source, plan.Source) || source.ContentVersion != plan.Version)
			throw new PdfExtractionException("Changed");
		CheckSource(source);
		if (plan.RequiresBookmarkOmission) throw new PdfExtractionException("Bookmark", plan.BookmarkPages);
		if (plan.DroppedLinkCount > 0 && !confirmRemoveLinks)
			throw new PdfExtractionException("Confirmation", plan.DroppedLinkPages);
		string path = Path.GetFullPath(stagingPath);
		progress?.Invoke(0, plan.Order.Length);
		cancellation.ThrowIfCancellationRequested();

		// Never open an existing file for writing, even when the caller passed the source path.
		bool created = false;
		try
		{
			using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
			created = true;
			Import(plan, file, cancellation);
			// Reopen the completed on-disk bytes through an independent PDFium handle.
			// The read-only mapping keeps this exact file locked through verification,
			// without a second temporary PDF or an album-sized managed byte array.
			using var output = new PdfEditSnapshot(PdfInput.FinishEdit(file, null, plan.Order.Length,
				bytes => WriteNavigation(bytes, plan, cancellation)));
			file.Flush(flushToDisk: true);
			cancellation.ThrowIfCancellationRequested();
			using var verified = output.Open(path);
			Verify(plan, verified, cancellation, progress);
			cancellation.ThrowIfCancellationRequested();
			if (source.ContentVersion != plan.Version || source.IsDisposed)
				throw new PdfExtractionException("Changed");
		}
		catch
		{
			if (created) File.Delete(path);
			throw;
		}
	}

	private static void Import(PdfExtractionPlan plan, Stream file, CancellationToken cancellation)
	{
		nint destination = FPDF_CreateNewDocument();
		if (destination == 0) throw new IOException("Cannot create the extraction document.");
		try
		{
			// One import preserves shared layer definitions, fonts and image resources.
			PdfAssemblyLayers.Import(destination, new(plan.Source, plan.Order, ""), 0, false);
			cancellation.ThrowIfCancellationRequested();
			if (FPDF_GetPageCount(destination) != plan.Order.Length)
				throw new PdfExtractionException("Verification");
			if (plan.Bookmarks.Count != 0)
			{
				try { BookmarkObjects.Write(destination, plan.Bookmarks, plan.Order.Length); }
				catch (IOException ex) { throw new PdfExtractionException("Bookmark", inner: ex); }
			}
			RemoveOmittedLinks(destination, plan, cancellation);
			if (!PdfiumSave.SaveTo(destination, file).ok)
				throw new IOException("Cannot serialize the extracted pages.");
			cancellation.ThrowIfCancellationRequested();
		}
		catch (PdfAssemblyLayerException ex)
		{
			throw new PdfExtractionException("Layer", plan.Order, ex);
		}
		finally { FPDF_CloseDocument(destination); }
	}

	private static void RemoveOmittedLinks(nint destination, PdfExtractionPlan plan, CancellationToken cancellation)
	{
		if (plan.DroppedLinkCount == 0) return;
		foreach (int p in plan.DroppedLinkPages)
		{
			cancellation.ThrowIfCancellationRequested();
			nint page = FPDF_LoadPageMetadata(destination, plan.Map[p]);
			if (page == 0) throw new PdfExtractionException("Link", [p]);
			try
			{
				// Annotation indices include non-links. Remove in reverse order and never touch page contents.
				foreach (var link in plan.Links[p].Reverse().Where(plan.Drops))
				{
					nint annotation = FPDFPage_GetAnnot(page, link.Index);
					if (annotation == 0) throw new PdfExtractionException("Link", [p]);
					try
					{
						if (FPDFAnnot_GetSubtype(annotation) != 2) throw new PdfExtractionException("Link", [p]);
					}
					finally { FPDFPage_CloseAnnot(annotation); }
					if (FPDFPage_RemoveAnnot(page, link.Index) == 0) throw new PdfExtractionException("Link", [p]);
				}
			}
			finally { FPDF_ClosePage(page); }
		}
	}
}
