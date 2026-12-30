// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Reader = PdfViewer.PdfPageInheritance.SnapshotReader;
using Ref = PdfViewer.PdfPageInheritance.SnapshotReader.Ref;

namespace PdfViewer;

public static partial class PdfPageExtraction
{
	internal static bool CanPreserve(PdfLinkTarget target, int count) => target.Kind switch
	{
		PdfLinkKind.Page => (uint)target.Page < count && ValidView(target.Destination),
		PdfLinkKind.Uri => PdfLinks.TryUri(target.Address, out _),
		_ => false
	};

	private static bool ValidView(BookmarkDestination? destination)
	{
		if (destination == null) return false;
		int expected = destination.View switch
		{
			BookmarkView.XYZ => 3,
			BookmarkView.Fit or BookmarkView.FitB => 0,
			BookmarkView.FitH or BookmarkView.FitV or BookmarkView.FitBH or BookmarkView.FitBV => 1,
			BookmarkView.FitR => 4,
			_ => -1
		};
		return destination.NullableParameters.Length == expected &&
			destination.NullableParameters.All(x => x.HasValue ? double.IsFinite(x.Value) :
				destination.View != BookmarkView.FitR);
	}

	private static List<OutlineItem> PrepareNavigation(PdfDocument source, Dictionary<int, int> map,
		Dictionary<int, IReadOnlyList<PdfLinkAnnotation>> links, bool keepBookmarks,
		CancellationToken cancellation, out int[]? unsafeBookmarks)
	{
		unsafeBookmarks = null;
		List<PdfDocument.PdfBookmark> tree = [];
		if (keepBookmarks)
		{
			try { tree = source.GetBookmarksTree(); }
			catch (IOException) { unsafeBookmarks = []; }
		}
		if (links.Count == 0 && tree.Count == 0) return [];

		// Native GetDest reports only the first action. Inspect the normalized source as well:
		// /Next, /AA and conflicting targets must not be silently discarded during import.
		cancellation.ThrowIfCancellationRequested();
		try
		{
			using var saved = source.SavePageSnapshot("Cannot inspect navigation in the edited PDF.");
			using var lease = saved.Retain();
			var reader = new Reader(lease.Bytes);
			if (links.Count != 0)
			{
				var pages = PageReferences(reader, source.PageCount, cancellation);
				foreach (var (p, items) in links)
				{
					cancellation.ThrowIfCancellationRequested();
					try
					{
						var entries = Annotations(reader, reader.Dictionary(pages[p]));
						foreach (var link in items)
						{
							var annotation = LinkDictionary(reader, entries, link.Index, p);
							if (!SafeAction(reader, annotation, link.Target.Kind))
								throw new PdfExtractionException("Link", [p]);
						}
					}
					catch (IOException ex) when (ex is not PdfExtractionException)
					{
						throw new PdfExtractionException("Link", [p], ex);
					}
				}
			}
			if (tree.Count == 0) return [];
			try
			{
				var invalid = new HashSet<int>();
				WalkOutlines(reader, tree, (_, node, item) =>
				{
					bool group = item.Page == -1 && item.Destination == null &&
						!node.ContainsKey("A") && !node.ContainsKey("Dest") && !node.ContainsKey("AA");
					if (!group && ((uint)item.Page >= source.PageCount || !ValidView(item.Destination) ||
						!SafeAction(reader, node, PdfLinkKind.Page)))
						invalid.Add(item.Page);
				}, cancellation);
				if (invalid.Count == 0) return Project(tree);
				unsafeBookmarks = invalid.Where(x => (uint)x < source.PageCount).ToArray();
			}
			catch (IOException) { unsafeBookmarks = []; }
		}
		catch (IOException ex) when (ex is not PdfExtractionException)
		{
			if (links.Count != 0) throw new PdfExtractionException("Link", links.Keys, ex);
			unsafeBookmarks = [];
		}
		return [];

		// Rebuild local bookmarks without carrying any object number or executable action
		// from the original document. An unselected parent is only a directory.
		List<OutlineItem> Project(IEnumerable<OutlineItem> nodes)
		{
			List<OutlineItem> result = [];
			foreach (var node in nodes)
			{
				var children = Project(node.Children);
				bool keep = map.TryGetValue(node.Page, out int target);
				if (!keep && children.Count == 0) continue;
				result.Add(new OutlineItem
				{
					Title = node.Title, Page = keep ? target : -1, Children = children,
					IsOpen = node.IsOpen, StyleFlags = node.StyleFlags, Color = node.Color,
					Destination = keep ? node.Destination : null
				});
			}
			return result;
		}
	}

	private static bool SafeAction(Reader reader, Dictionary<string, string> node, PdfLinkKind kind)
	{
		if (node.ContainsKey("AA")) return false;
		if (!node.TryGetValue("A", out var value))
			return kind == PdfLinkKind.Page && node.ContainsKey("Dest");
		if (node.ContainsKey("Dest")) return false;
		var action = Reader.ParseDictionary(reader.Resolve(value));
		if (action.ContainsKey("Next") || !action.TryGetValue("S", out string? type)) return false;
		return kind == PdfLinkKind.Uri
			? reader.Resolve(type) == "/URI" && action.ContainsKey("URI")
			: reader.Resolve(type) == "/GoTo" && action.ContainsKey("D");
	}

	private static Ref[] PageReferences(Reader reader, int count, CancellationToken cancellation) =>
		reader.PageSequence(count, cancellation).Select(p => new Ref(p.Number, p.Generation)).ToArray();

	private static string[] Annotations(Reader reader, Dictionary<string, string> page) =>
		page.TryGetValue("Annots", out var entries) ? reader.ArrayItems(entries).ToArray() : [];

	private static Dictionary<string, string> LinkDictionary(Reader reader, string[] entries, int index, int p)
	{
		if ((uint)index >= entries.Length) throw new PdfExtractionException("Link", [p]);
		var dict = Reader.ParseDictionary(reader.Resolve(entries[index]));
		if (!dict.TryGetValue("Subtype", out var type) || reader.Resolve(type) != "/Link")
			throw new PdfExtractionException("Link", [p]);
		return dict;
	}

	// The native bookmark writer owns tree structure. Pair it with the same bounded tree
	// read from PDFium and never follow an unchecked sibling or descendant chain.
	private static void WalkOutlines(Reader reader, IReadOnlyList<OutlineItem> tree,
		Action<Ref, Dictionary<string, string>, OutlineItem> visit, CancellationToken cancellation)
	{
		var root = reader.Dictionary(reader.Root);
		if (!root.TryGetValue("Outlines", out var outlines)) throw new PdfExtractionException("Bookmark");
		Walk(Reader.ParseDictionary(reader.Resolve(outlines)), tree);

		void Walk(Dictionary<string, string> parent, IReadOnlyList<OutlineItem> nodes)
		{
			parent.TryGetValue("First", out string? next);
			foreach (var item in nodes)
			{
				cancellation.ThrowIfCancellationRequested();
				if (next == null) throw new PdfExtractionException("Bookmark");
				var reference = reader.Reference(next);
				var node = reader.Dictionary(reference);
				visit(reference, node, item);
				Walk(node, item.Children);
				node.TryGetValue("Next", out next);
			}
			if (next != null && reader.Resolve(next) != "null") throw new PdfExtractionException("Bookmark");
		}
	}

	private static byte[]? WriteNavigation(PdfBytes bytes, PdfExtractionPlan plan, CancellationToken cancellation)
	{
		var labels = plan.Order.Select((p, i) => new PageLabelRule
			{ PageIndex = i, Prefix = plan.Source.GetPageLabel(p) }).ToList();
		bool labeled = labels.Any(rule => !string.IsNullOrEmpty(rule.Prefix));
		bool remap = plan.Links.Values.SelectMany(x => x)
			.Any(l => l.Target.Kind == PdfLinkKind.Page && !plan.Drops(l));
		if (plan.Bookmarks.Count == 0 && !remap)
		{
			if (!labeled) return null;
			return PdfPageLabels.LabelSuffix(bytes.Span, labels, labels.Count)
				?? throw new PdfExtractionException("Verification");
		}

		// Amend only this new, PDFium-normalized document. There is one incremental
		// section for all selected pages, independent of the number of links.
		var reader = new Reader(bytes);
		var pages = PageReferences(reader, labels.Count, cancellation);
		var changes = new SortedDictionary<int, Dictionary<string, string>>();
		if (labeled)
		{
			var catalog = reader.Dictionary(reader.Root);
			catalog["PageLabels"] = PdfPageLabels.BuildNumsContent(labels);
			changes.Add(reader.Root.Number, catalog);
		}
		if (plan.Bookmarks.Count != 0)
		{
			WalkOutlines(reader, plan.Bookmarks, (reference, node, item) =>
			{
				node.Remove("A");
				node.Remove("Dest");
				if (item.Page >= 0) node["Dest"] = Destination(pages[item.Page], item.Destination!);
				if (item.StyleFlags != 0) node["F"] = (item.StyleFlags & 3).ToString(CultureInfo.InvariantCulture);
				if (item.Color is { Length: 3 } color && color.All(float.IsFinite))
					node["C"] = "[" + string.Join(" ", color.Select(x => Number(x))) + "]";
				changes.Add(reference.Number, node);
			}, cancellation);
		}
		if (remap)
		{
			foreach (var (p, items) in plan.Links)
			{
				cancellation.ThrowIfCancellationRequested();
				var page = pages[plan.Map[p]];
				var dict = reader.Dictionary(page);
				var entries = Annotations(reader, dict);
				int removed = 0;
				foreach (var item in items)
				{
					if (plan.Drops(item)) { removed++; continue; }
					if (item.Target.Kind != PdfLinkKind.Page) continue;
					int index = item.Index - removed;
					var link = LinkDictionary(reader, entries, index, p);
					// Forward page references are often missing after native import. Keep
					// QuadPoints, border, AP, OC and flags; rebuild only the local jump.
					link.Remove("A");
					link["Dest"] = Destination(pages[plan.Map[item.Target.Page]], item.Target.Destination!);
					if (reader.TryReference(entries[index], out var reference))
					{
						if (!changes.TryAdd(reference.Number, link)) throw new PdfExtractionException("Link", [p]);
					}
					else
					{
						entries[index] = Reader.Serialize(link);
						dict["Annots"] = "[" + string.Join(" ", entries) + "]";
						changes[page.Number] = dict;
					}
				}
			}
		}
		return reader.Append(changes, suffixOnly: true);
	}

	private static string Number(double value) => value.ToString("0.#################", CultureInfo.InvariantCulture);

	private static string Destination(Ref target, BookmarkDestination destination)
	{
		var values = destination.NullableParameters.Select(x => x.HasValue ? Number(x.Value) : "null");
		return $"[{Reader.FormatReference(target)} /{destination.View} {string.Join(" ", values)}]";
	}
}
