// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

public enum FlattenProtection { None, Locked, Incomplete, Unsupported, External, Type, Author, GroupAuthor, ReplyAuthor, Stacking }

// Identifiers are local to a page of one source. Never union them across a batch.
internal readonly record struct FlattenMember(string Id, string Type, string Author, string? Group, string? Parent);

public sealed record FlattenItem(int Page, string Kind, ImmutableArray<string> Members, ImmutableArray<string> Authors,
	ImmutableArray<string> Replies, ImmutableArray<string> ReplyAuthors, FlattenProtection Protection)
{
	public FlattenPath? Path { get; internal init; }
	internal ImmutableArray<string> Underlays { get; init; } = [];
	internal ImmutableArray<FlattenMember> Structure { get; init; } = [];

	public FlattenProtection Reason(ISet<string>? kinds, ISet<string>? authors)
	{
		if (Protection is not (FlattenProtection.None or FlattenProtection.Stacking)) return Protection;
		if (kinds != null && !kinds.Contains(Kind)) return FlattenProtection.Type;
		if (authors == null) return Protection;
		if (!Authors.Any(authors.Contains)) return FlattenProtection.Author;
		if (!Authors.All(authors.Contains)) return FlattenProtection.GroupAuthor;
		return ReplyAuthors.All(authors.Contains) ? Protection : FlattenProtection.ReplyAuthor;
	}
}

public static class AnnotationFlattenPlan
{
	public static string Author(string? value) => value?.Trim() ?? "";

	public static bool TryPages(string text, int count, out HashSet<int> pages)
	{
		pages = [];
		if (count < 1 || string.IsNullOrWhiteSpace(text)) return false;
		if (text.Trim() is "全部" or "*" || text.Trim().Equals("All", StringComparison.OrdinalIgnoreCase))
		{
			pages.UnionWith(Enumerable.Range(0, count));
			return true;
		}
		var result = new HashSet<int>();
		foreach (string term in text.Split(',', '，'))
		{
			var ends = term.Split('-');
			if (ends.Length > 2 || !Number(ends[0], out int first) || !Number(ends[^1], out int last) ||
				first < 1 || last < first || last > count) return false;
			result.UnionWith(Enumerable.Range(first - 1, last - first + 1));
		}
		pages = result;
		return true;
		static bool Number(string value, out int n) => int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n);
	}

	public static List<FlattenItem> InspectDocument(PdfDocument document, IReadOnlyDictionary<int, List<AnnotSpec>> pages,
		IReadOnlyList<ExternalPdfAnnotation> external, CancellationToken token,
		Dictionary<(int Page, string Id), FlattenPath>? originalFills = null)
	{
		var paths = FlattenPath.Inspect(document, pages, external, token, originalFills);
		var items = Inspect(pages, paths.Count == 0 ? external :
			external.Where(a => !paths.ContainsKey((a.Page, a.Index))).ToArray());
		foreach (var path in paths.Values) items.Add(OriginalPath(path));
		RevuLabelUnderlays.Protect(pages, items, token);
		RevuLabelUnderlays.ProtectSymbols(pages, items, external, token);
		RevuGroupFlattening.ProtectLabels(document, external, paths, items, token);
		return items;
	}

	internal static FlattenItem OriginalPath(FlattenPath path) =>
		new(path.Page, path.Kind, [path.Id], [path.Author], [], [], FlattenProtection.None)
		{
			Path = path,
			Structure = [new(path.Id, path.Kind, path.Author, null, null)]
		};

	public static List<FlattenItem> Inspect(IReadOnlyDictionary<int, List<AnnotSpec>> pages,
		IReadOnlyList<ExternalPdfAnnotation> external)
	{
		var result = new List<FlattenItem>();
		// A native reply or opaque group member cannot be safely removed with a managed parent.
		var linked = external.Where(a => !string.IsNullOrEmpty(a.ParentMarkupId))
			.Select(a => (a.Page, a.ParentMarkupId)).ToHashSet();
		foreach (var (page, specs) in pages)
		{
			var byId = specs.ToLookup(a => a.Id, StringComparer.Ordinal);
			var children = specs.Where(a => a.Type == "reply" && !string.IsNullOrEmpty(a.ParentId))
				.ToLookup(a => a.ParentId, StringComparer.Ordinal);
			var roots = specs.Where(a => a.Type != "reply" && a.PageMeasurementScale == null);
			foreach (var group in roots.GroupBy(a => string.IsNullOrWhiteSpace(a.GroupId) ? (false, a.Id) : (true, a.GroupId)))
			{
				var marks = group.ToArray();
				var ids = marks.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
				var replies = new List<AnnotSpec>();
				var queue = new Queue<string>(ids);
				while (queue.TryDequeue(out string? parent))
					foreach (var child in children[parent])
						if (ids.Add(child.Id)) { replies.Add(child); queue.Enqueue(child.Id); }
				bool incomplete = marks.Concat(replies).Any(a => a.AmbiguousSourceId) ||
					ids.Any(id => string.IsNullOrWhiteSpace(id) || byId[id].Count() != 1);
				string kind;
				if (marks.Any(a => a.Draft != null))
				{
					var layout = DraftingSymbols.Read(marks.OrderBy(a => a.Draft?.Index).ToArray());
					incomplete |= layout == null;
					var draft = layout?.Tool.Kind ?? marks.First(a => a.Draft != null).Draft!.Kind;
					kind = "draft:" + (draft == DraftKind.MultilineLevel ? DraftKind.Level : draft);
				}
				else if (group.Key.Item1)
				{
					incomplete |= marks.Length < 2;
					kind = group.Key.Item2!.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal) ? "revu" : "group";
				}
				else kind = Kind(marks[0]);
				var reason = incomplete ? FlattenProtection.Incomplete :
					marks.Concat(replies).Any(a => a.Locked) ? FlattenProtection.Locked :
					ids.Any(id => linked.Contains((page, id))) || marks.Any(a => !Supported(a)) ? FlattenProtection.Unsupported : FlattenProtection.None;
				result.Add(new(page, kind, [.. marks.Select(a => a.Id)],
					[.. marks.Select(a => Author(a.Author)).Distinct(StringComparer.Ordinal)],
					[.. replies.Select(a => a.Id)], [.. replies.Select(a => Author(a.Author))], reason)
				{
					// PDF array order may change when the editor writes a private snapshot.
					Structure = [.. marks.Concat(replies).OrderBy(a => a.Id, StringComparer.Ordinal)
						.Select(a => new FlattenMember(a.Id, a.Type, Author(a.Author),
							string.IsNullOrWhiteSpace(a.GroupId) ? null : a.GroupId, a.Type == "reply" ? a.ParentId : null))]
				});
			}
		}
		// Native objects without an editable appearance are reported, never silently converted.
		// AutoCAD's text helpers have a completely independent command.
		foreach (var group in external.Where(a => !a.IsCadShxText && !a.IsReply)
			.GroupBy(a => (a.Page, Root: a.GroupParentIndex >= 0 ? a.GroupParentIndex : a.Index)))
			result.Add(new(group.Key.Page, "external", [], [.. group.Select(a => Author(a.Author)).Distinct()],
				[], [], FlattenProtection.External));
		return result;
	}

	private static bool Supported(AnnotSpec a) =>
		a.Measurement != null || a.VectorPdf != null || a.Type is "rect" or "ellipse" or "polygon" or "line" or "polyline"
			or "text" or "stamp" or "snapshot" or "highlight" or "underline" or "strikeout" or "squiggly"
			or "pen" or "arc" or "erase" or "caret" || RevisionCloudGeometry.IsCloud(a);

	private static string Kind(AnnotSpec a)
	{
		if (a.Measurement != null) return "measure:" + a.Measurement.Kind;
		if (a.HasCallout) return a.Callout == AnnotationCallout.Cloud ? "cloudNote" : "arrowNote";
		if (RevisionCloudGeometry.IsCloud(a)) return "cloud";
		if (a.Arc != null) return a.HasFillContent ? "arcsector" : a.Arc.IsCircular ? "arc" : "ellipsearc";
		return a.IsImageAnnotation ? "image" : a.Type;
	}
}
