using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed partial class DrawingTemplateStore
{
	public const int MaximumFileBytes = 1024 * 1024;
	private string SharedDirectory => Path.Combine(DirectoryPath, "Shared");

	public sealed record ImportResult(IReadOnlyList<DrawingInfoTemplate> Templates, string? SchemeId);

	public IReadOnlyList<DrawingInfoTemplate> Import(byte[] bytes) => ImportWithSelection(bytes).Templates;

	public ImportResult ImportWithSelection(byte[] bytes)
	{
		if (bytes.Length == 0 || bytes.Length > MaximumFileBytes)
			throw new InvalidDataException("Template file exceeds 1 MiB.");
		using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
		if (document.RootElement.ValueKind != JsonValueKind.Object)
			throw new InvalidDataException("Invalid drawing template object.");
		if (!document.RootElement.TryGetProperty("format", out var format) ||
			format.ValueKind != JsonValueKind.String ||
			format.GetString() is not (SharedDrawingFrameAsset.TemplateFormat or SharedDrawingFrameAsset.CatalogFormat))
			return new ImportResult([ImportCopy(bytes)], null);

		var input = SharedDrawingFrameAsset.Parse(bytes);
		Directory.CreateDirectory(DirectoryPath);
		using var writeLock = OpenWriteLock();
		return StoreNewShared(input);
	}

	private ImportResult StoreNewShared(SharedDrawingFrameAsset input)
	{
		var existing = SharedAssets().ToArray();
		var equivalent = existing.FirstOrDefault(stored => JsonElement.DeepEquals(stored.Asset.Root, input.Root));
		if (equivalent.Asset != null)
			return new ImportResult(equivalent.Asset.Projections.ToArray(), equivalent.Asset.Entries.FirstOrDefault()?.Id);
		var allEntries = existing.SelectMany(stored => stored.Asset.Entries).Concat(input.Entries).ToArray();
		if (allEntries.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count() != allEntries.Length)
			throw new InvalidDataException("A shared drawing-frame template with the same ID is already stored. The original is retained.");
		SharedDrawingFrameAsset.CheckStandards(allEntries);
		var projections = input.Projections.ToArray();
		if (existing.Length >= MaximumTemplates ||
			existing.Sum(stored => stored.Asset.Projections.Count()) + projections.Length > MaximumTemplates)
			throw new IOException("The shared drawing-frame library has reached its capacity.");
		if (projections.Any(value => File.Exists(FileName(value.Id))))
			throw new InvalidDataException("A shared drawing-frame layout ID conflicts with an existing local template.");
		Directory.CreateDirectory(SharedDirectory);
		AtomicFile.WriteNew(Path.Combine(SharedDirectory, Guid.NewGuid().ToString("N") + ".json"), input.Bytes);
		return new ImportResult(projections, input.Entries.FirstOrDefault()?.Id);
	}

	public string CombineCalibratedLayouts(string name, IReadOnlyList<DrawingInfoTemplate> selected)
	{
		if (selected.Count < 2 || selected.Select(template => template.Id).Distinct().Count() != selected.Count)
			throw new InvalidDataException("Select at least two distinct calibrated drawing templates.");
		var current = selected.Select(template => Get(template.Id, template.Revision)).ToArray();
		var bytes = SharedDrawingFrameAsset.CreateScheme(name.Trim(), current);
		return ImportWithSelection(bytes).SchemeId!;
	}

	public Scheme CreateSharedScheme(string name)
	{
		var asset = SharedDrawingFrameAsset.Parse(SharedDrawingFrameAsset.CreateScheme(name.Trim(), []), allowLocalDraft: true);
		Directory.CreateDirectory(DirectoryPath);
		using var writeLock = OpenWriteLock();
		StoreNewShared(asset);
		return asset.Entries.Single().Scheme;
	}

	public byte[] ExportSharedScheme(string id, int revision)
	{
		var (_, asset) = FindScheme(id, revision);
		return asset.ExportScheme(id);
	}

	public void DeleteEmptySharedScheme(string id, int revision)
	{
		using var writeLock = OpenWriteLock();
		var (path, asset) = FindScheme(id, revision);
		if (asset.Entries.Single(entry => entry.Id == id).Scheme.Layouts.Count != 0)
			throw new InvalidDataException("Only empty drawing-frame schemes can be deleted here.");
		if (asset.Entries.Count == 1)
		{
			File.Delete(path);
			return;
		}
		byte[] bytes = asset.RemoveCatalogEntry(id);
		SharedDrawingFrameAsset.Parse(bytes, allowLocalDraft: true);
		AtomicFile.Write(path, bytes);
	}

	public sealed record SupplementResult(Scheme Scheme, Layout Layout, bool Created);

	public SupplementResult SupplementPaper(Scheme expected, DrawingTemplatePaper target, string? sourceLayoutId) =>
		AddPaperLayout(expected, target, sourceLayoutId, null, sourceRequired: true);

	public SupplementResult AddPaperLayout(Scheme expected, DrawingTemplatePaper target, string? sourceLayoutId, string? layoutName = null) =>
		AddPaperLayout(expected, target, sourceLayoutId, layoutName, sourceRequired: false);

	private SupplementResult AddPaperLayout(Scheme expected, DrawingTemplatePaper target, string? sourceLayoutId,
		string? layoutName, bool sourceRequired)
	{
		using var writeLock = OpenWriteLock();
		layoutName = string.IsNullOrWhiteSpace(layoutName) ? null : layoutName.Trim();
		if (!expected.Shared)
		{
			var source = Get(expected.Id, expected.Revision);
			if (FindMatchingLayout(expected, target) is { } existing)
				return new SupplementResult(expected, existing, false);
			if (source.DefinitionPaper == null || source.SharedLayout != null ||
				((sourceLayoutId != null || sourceRequired) && sourceLayoutId != source.Id))
				throw new InvalidDataException("Select a defined source layout to copy.");
			var legacy = SharedDrawingFrameAsset.Parse(SharedDrawingFrameAsset.CreateScheme(source.Name, [source]));
			var entry = legacy.Entries.Single();
			var sourceLayout = sourceLayoutId == null ? null : entry.Scheme.Layouts.Single();
			var bytes = legacy.AddLayout(entry, sourceLayout, target, entry.StandardRevision + 1, layoutName, out string layoutId);
			var appended = SharedDrawingFrameAsset.Parse(bytes);
			StoreNewShared(appended);
			var updated = appended.Entries.Single().Scheme;
			return new SupplementResult(updated, updated.Layouts.Single(layout => layout.Id == layoutId), true);
		}

		var (path, asset) = FindScheme(expected.Id, expected.Revision);
		var current = asset.Entries.Single(item => item.Id == expected.Id);
		if (FindMatchingLayout(current.Scheme, target) is { } match)
			return new SupplementResult(current.Scheme, match, false);
		var sourceMatch = current.Scheme.Layouts.FirstOrDefault(layout => layout.Id == sourceLayoutId && layout.Template != null);
		if ((sourceLayoutId != null || sourceRequired) && sourceMatch == null)
			throw new InvalidDataException("Select a defined source layout to copy.");
		var library = SharedAssets().ToArray();
		if (sourceMatch != null && library.Sum(item => item.Asset.Projections.Count()) >= MaximumTemplates)
			throw new IOException("The shared drawing-frame library has reached its capacity.");
		var appendedBytes = asset.AddLayout(current, sourceMatch, target, NextStandardRevision(library, current.StandardId), layoutName, out string addedId);
		var appendedScheme = SharedDrawingFrameAsset.Parse(appendedBytes, allowLocalDraft: true).Entries.Single(item => item.Id == expected.Id).Scheme;
		AtomicFile.Write(path, appendedBytes);
		return new SupplementResult(appendedScheme, appendedScheme.Layouts.Single(layout => layout.Id == addedId), true);
	}

	public DrawingInfoTemplate SaveUndefinedLayout(Scheme expected, string layoutId, DrawingInfoTemplate calibratedDraft)
	{
		DrawingTemplateRules.Validate(calibratedDraft);
		var paper = calibratedDraft.DefinitionPaper ?? throw new InvalidDataException("A reference PDF page is required.");
		using var writeLock = OpenWriteLock();
		var (path, asset) = FindScheme(expected.Id, expected.Revision);
		var entry = asset.Entries.Single(item => item.Id == expected.Id);
		var layout = entry.Scheme.Layouts.SingleOrDefault(item => item.Id == layoutId);
		if (layout == null || !layout.SupportsRecognitionEditing || calibratedDraft.SharedLayout != null)
			throw new InvalidDataException("This drawing-frame layout cannot be newly defined.");
		if (FindMatchingLayout(entry.Scheme, paper)?.Id != layoutId)
			throw new InvalidDataException("The reference PDF page does not match the selected shared drawing-frame layout.");
		var library = SharedAssets().ToArray();
		if (library.Sum(item => item.Asset.Projections.Count()) >= MaximumTemplates)
			throw new IOException("The shared drawing-frame library has reached its capacity.");
		var bytes = asset.DefineRecognition(entry, layout, calibratedDraft, NextStandardRevision(library, entry.StandardId));
		var projection = SharedDrawingFrameAsset.Parse(bytes, allowLocalDraft: true).Projections.Single(item => item.SharedLayout!.TemplateId == expected.Id &&
			item.SharedLayout.LayoutId == layoutId);
		if (File.Exists(FileName(projection.Id)))
			throw new InvalidDataException("A shared drawing-frame layout ID conflicts with an existing local template.");
		AtomicFile.Write(path, bytes);
		return projection;
	}

	private static int NextStandardRevision(IEnumerable<(string Path, SharedDrawingFrameAsset Asset)> library, string standardId) =>
		checked(library.SelectMany(item => item.Asset.Entries).Where(item => item.StandardId == standardId)
			.Max(item => item.StandardRevision) + 1);

	public static Layout? FindMatchingLayout(Scheme scheme, DrawingTemplatePaper target)
	{
		double shortEdge = Math.Min(target.WidthMm, target.HeightMm), longEdge = Math.Max(target.WidthMm, target.HeightMm);
		bool landscape = target.VisibleWidthMm >= target.VisibleHeightMm;
		var matches = scheme.Layouts.Where(layout => layout.Paper is { } paper &&
			(layout.Orientation == "any" || (layout.Orientation == "landscape") == landscape) &&
			Math.Abs(Math.Min(paper.WidthMm, paper.HeightMm) - shortEdge) <= layout.ToleranceMm + 1e-9 &&
			Math.Abs(Math.Max(paper.WidthMm, paper.HeightMm) - longEdge) <= layout.ToleranceMm + 1e-9).Take(2).ToArray();
		if (matches.Length > 1)
			throw new InvalidDataException("Several layouts match this drawing size and orientation.");
		return matches.FirstOrDefault();
	}

	public void RenameSharedScheme(string id, int revision, string name)
	{
		using var writeLock = OpenWriteLock();
		var (path, asset) = FindScheme(id, revision);
		var updated = asset.RenameScheme(id, revision, name.Trim());
		if (updated != null)
			AtomicFile.Write(path, updated);
	}

	public Scheme RenamePaperLayout(Scheme expected, string layoutId, string name) =>
		EditPaperLayout(expected, layoutId, (asset, entry, layout) => asset.RenameLayout(entry, layout, name.Trim()));

	public Scheme DeletePaperLayout(Scheme expected, string layoutId) =>
		EditPaperLayout(expected, layoutId, (asset, entry, layout) => asset.RemoveLayout(entry, layout));

	private Scheme EditPaperLayout(Scheme expected, string layoutId,
		Func<SharedDrawingFrameAsset, SharedDrawingFrameAsset.Entry, Layout, byte[]?> edit)
	{
		if (!expected.Shared)
			throw new InvalidDataException("Paper layouts can only be edited in a shared drawing-frame scheme.");
		using var writeLock = OpenWriteLock();
		var (path, asset) = FindScheme(expected.Id, expected.Revision);
		var current = asset.Entries.Single(entry => entry.Id == expected.Id);
		var layout = current.Scheme.Layouts.SingleOrDefault(item => item.Id == layoutId)
			?? throw new InvalidDataException("The selected drawing-frame layout no longer exists.");
		if (edit(asset, current, layout) is not { } bytes)
			return current.Scheme;
		var updated = SharedDrawingFrameAsset.Parse(bytes, allowLocalDraft: true).Entries.Single(entry => entry.Id == expected.Id).Scheme;
		AtomicFile.Write(path, bytes);
		return updated;
	}

	private (string Path, SharedDrawingFrameAsset Asset) FindScheme(string id, int revision)
	{
		foreach (var stored in SharedAssets(new List<string>()))
		{
			var scheme = stored.Asset.Entries.FirstOrDefault(entry => entry.Id == id)?.Scheme;
			if (scheme?.Revision == revision)
				return stored;
		}
		throw new IOException("Shared drawing-frame revision changed; reload it before editing.");
	}

	public byte[] Export(DrawingInfoTemplate value)
	{
		DrawingTemplateRules.Validate(value);
		if (value.SharedLayout == null)
			return JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
		var (_, asset, stored) = FindShared(value.Id);
		if (stored == null || stored.Revision != value.Revision)
			throw new IOException("Shared drawing-frame revision changed; reload it before exporting.");
		byte[]? edited = asset!.Edit(stored, value,
			() => NextStandardRevision(SharedAssets(), stored.SharedLayout!.StandardId));
		var exportAsset = edited == null ? asset! : SharedDrawingFrameAsset.Parse(edited, allowLocalDraft: true);
		return exportAsset.ExportScheme(value.SharedLayout.TemplateId);
	}

	private DrawingInfoTemplate SaveShared(DrawingInfoTemplate value, int? expectedRevision, string? layoutName = null)
	{
		var (path, asset, current) = FindShared(value.Id);
		if (current == null || current.Revision != expectedRevision || current.Revision != value.Revision)
			throw new IOException("Shared drawing-frame revision changed; reload it before editing.");
		byte[]? bytes = asset!.Edit(current, value,
			() => NextStandardRevision(SharedAssets(), current.SharedLayout!.StandardId), layoutName);
		if (bytes == null)
			return current;
		var updated = SharedDrawingFrameAsset.Parse(bytes, allowLocalDraft: true).Projections.Single(projection => projection.Id == value.Id);
		AtomicFile.Write(path!, bytes);
		return updated;
	}

	private (string? Path, SharedDrawingFrameAsset? Asset, DrawingInfoTemplate? Template) FindShared(string id)
	{
		foreach (var (path, asset) in SharedAssets())
		{
			var match = asset.Projections.FirstOrDefault(projection => projection.Id == id);
			if (match != null)
				return (path, asset, match);
		}
		return default;
	}

	private IEnumerable<(string Path, SharedDrawingFrameAsset Asset)> SharedAssets(List<string>? unreadable = null)
	{
		if (!Directory.Exists(SharedDirectory))
			yield break;
		string[] paths = Directory.EnumerateFiles(SharedDirectory, "*.json").Take(MaximumTemplates + 1).ToArray();
		if (paths.Length > MaximumTemplates)
			throw new InvalidDataException("Shared drawing-frame library exceeds its limit.");
		foreach (string path in paths)
		{
			SharedDrawingFrameAsset asset;
			try
			{
				asset = SharedDrawingFrameAsset.Parse(ReadBytes(path), allowLocalDraft: true);
			}
			catch (Exception error) when (unreadable != null && error is (IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException))
			{
				unreadable.Add(Path.Combine("Shared", Path.GetFileName(path)));
				continue;
			}
			yield return (path, asset);
		}
	}

	private FileStream OpenWriteLock() => new(Path.Combine(DirectoryPath, ".write.lock"),
		FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
