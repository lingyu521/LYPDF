using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

internal sealed partial class SharedDrawingFrameAsset
{
	internal const string TemplateFormat = "drawing-frame-template";
	internal const string CatalogFormat = "drawing-frame-catalog";
	private const string Geometry = "geometry.display-crop-mm.v2";
	private const string Regions = "recognition.regions.v1";
	private const string Rules = "recognition.lypdf-rules.v1";
	private const string Reader = "org.lypdf";
	private const double EdgeTolerance = 1e-6;
	private static readonly JsonElement CoordinateSystem = JsonSerializer.SerializeToElement(
		new { unit = "mm", space = "displayCrop", xAxis = "right", yAxis = "down", scaleWithPaper = false });

	internal sealed record Entry(string Id, string StandardId, int StandardRevision, JsonElement Standard,
		DrawingTemplateStore.Scheme Scheme)
	{
		internal IEnumerable<DrawingInfoTemplate> Projections => Scheme.Layouts.Select(layout => layout.Template).OfType<DrawingInfoTemplate>();
	}

	internal JsonElement Root { get; }
	internal byte[] Bytes { get; }
	internal IReadOnlyList<Entry> Entries { get; }
	internal IEnumerable<DrawingInfoTemplate> Projections => Entries.SelectMany(entry => entry.Projections);

	private SharedDrawingFrameAsset(JsonElement root, IReadOnlyList<Entry> entries, byte[] bytes)
	{
		Root = root;
		Entries = entries;
		Bytes = bytes;
	}

	internal static SharedDrawingFrameAsset Parse(byte[] bytes, bool allowLocalDraft = false)
	{
		if (bytes.Length == 0 || bytes.Length > DrawingTemplateStore.MaximumFileBytes)
			throw new InvalidDataException("Drawing frame file exceeds 1 MiB.");
		using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
		JsonElement root = doc.RootElement.Clone();
		CheckDuplicateProperties(root);
		JsonElement[] templates;
		if (Text(root, "format") == CatalogFormat)
		{
			Object(root, "format", "schemaVersion", "templates", "extensions");
			Require(Text(root, "schemaVersion") == "1.0.0", "Unsupported drawing-frame catalog schema.");
			templates = Array(root, "templates", 128, required: true);
		}
		else
		{
			templates = [root];
		}
		Unique(templates, template => Id(template, "id"), "template IDs");
		Require(templates.Select(template => Label(template, "name")).Distinct(StringComparer.OrdinalIgnoreCase).Count() == templates.Length,
			"Duplicate drawing-frame template names in one catalog.");
		var entries = templates.Select(template => ReadTemplate(template, allowLocalDraft)).ToArray();
		CheckStandards(entries);
		return new SharedDrawingFrameAsset(root, entries, bytes);
	}

	internal static void CheckStandards(IEnumerable<Entry> entries)
	{
		foreach (var group in entries.GroupBy(entry => (entry.StandardId, entry.StandardRevision)))
		{
			var first = group.First();
			Require(group.All(entry => JsonElement.DeepEquals(first.Standard, entry.Standard)),
				"Two definitions of the same drawing-frame standard revision conflict.");
		}
	}

	private static Entry ReadTemplate(JsonElement template, bool allowLocalDraft)
	{
		Object(template, "format", "schemaVersion", "id", "revision", "name", "description", "standardRef",
			"standard", "coordinateSystem", "requiredCapabilities", "layouts", "extensions");
		Require(Text(template, "format") == TemplateFormat && Text(template, "schemaVersion") == "2.0.0",
			"Unsupported drawing-frame template schema.");
		string id = Id(template, "id");
		string name = Label(template, "name");
		int revision = PositiveInteger(template, "revision");
		if (template.TryGetProperty("description", out _))
			Text(template, "description");
		Require(JsonElement.DeepEquals(Property(template, "coordinateSystem"), CoordinateSystem),
			"Drawing frames require physical millimeters in display CropBox coordinates, without scaling.");
		var reference = Property(template, "standardRef");
		Object(reference, "id", "revision");
		var standard = Property(template, "standard");
		Object(standard, "format", "schemaVersion", "id", "revision", "name", "description", "papers", "fields", "roles", "extensions");
		string standardId = Id(standard, "id");
		int standardRevision = PositiveInteger(standard, "revision");
		Require(Text(standard, "format") == "drawing-frame-standard" && Text(standard, "schemaVersion") == "1.0.0" &&
			Id(reference, "id") == standardId && PositiveInteger(reference, "revision") == standardRevision,
			"Drawing-frame standard reference does not match the embedded standard.");
		Label(standard, "name");
		if (standard.TryGetProperty("description", out _))
			Require(Text(standard, "description").Length <= 4096, "Invalid drawing-frame standard description.");
		string? code = null;
		if (Optional(standard, "extensions") is { } extensions &&
			Optional(extensions, "org.drawingframe.identity") is { ValueKind: JsonValueKind.Object } identity &&
			identity.TryGetProperty("code", out _))
		{
			code = Text(identity, "code");
			Require(Regex.IsMatch(code, @"\A[A-Z][A-Z0-9_-]{0,63}\z", RegexOptions.CultureInvariant),
				"Invalid drawing-frame standard code.");
		}
		var papers = Unique(Array(standard, "papers", 256), paper =>
		{
			Object(paper, "id", "label", "widthMm", "heightMm", "extensions");
			Label(paper, "label");
			Number(paper, "widthMm", 0, 10000, positive: true);
			Number(paper, "heightMm", 0, 10000, positive: true);
			return Key(paper, "id");
		}, "paper IDs");
		var fields = Unique(Array(standard, "fields", 256), field =>
		{
			Object(field, "id", "label", "extensions");
			Label(field, "label");
			string key = Text(field, "id");
			Require(key != "page" && Regex.IsMatch(key, @"\A[A-Za-z][A-Za-z0-9_]{0,39}\z", RegexOptions.CultureInvariant),
				"Invalid drawing-frame field ID.");
			return key;
		}, "field IDs");
		var roles = Unique(Array(standard, "roles", 256), role =>
		{
			Object(role, "id", "label", "category", "extensions");
			Label(role, "label");
			Require(Text(role, "category") is "practice" or "team" or "countersign", "Invalid drawing-frame role category.");
			return Key(role, "id");
		}, "role IDs");
		var capabilities = Property(template, "requiredCapabilities");
		Object(capabilities, "read", "recognition", "stamping");
		var read = Capabilities(capabilities, "read", required: true);
		var recognition = Capabilities(capabilities, "recognition");
		bool recognitionEditable = recognition.All(capability => capability == Regions || capability == Rules);
		Capabilities(capabilities, "stamping");
		Require(read.SetEquals([Geometry]), "Unsupported required drawing-frame reading capability.");
		var layouts = Array(template, "layouts", 128, required: true);
		Require(layouts.Length != 0 || allowLocalDraft, "The drawing-frame template has no layout.");
		Unique(layouts, layout => Id(layout, "id"), "layout IDs");
		var summaries = new List<DrawingTemplateStore.Layout>();
		foreach (var layout in layouts)
		{
			Object(layout, "id", "name", "match", "referencePage", "recognition", "stampSlots", "extensions");
			string layoutId = Id(layout, "id");
			string layoutName = Label(layout, "name");
			string displayName = name + " · " + layoutName;
			if (displayName.Length > 120)
				displayName = displayName[..120];
			var match = Property(layout, "match");
			Object(match, "paperId", "shortEdgeMm", "longEdgeMm", "displayOrientation", "toleranceMm", "extensions");
			string paperId = Text(match, "paperId");
			Require(papers.TryGetValue(paperId, out var paper), "Layout references an undeclared paper ID.");
			double width = Number(paper, "widthMm", 0, 10000, positive: true);
			double height = Number(paper, "heightMm", 0, 10000, positive: true);
			double shortEdge = Number(match, "shortEdgeMm", 0, 10000, positive: true);
			double longEdge = Number(match, "longEdgeMm", 0, 10000, positive: true);
			Require(Math.Abs(shortEdge - Math.Min(width, height)) <= EdgeTolerance &&
				Math.Abs(longEdge - Math.Max(width, height)) <= EdgeTolerance, "Layout dimensions differ from the defined paper.");
			string orientation = Text(match, "displayOrientation");
			Require(orientation is "any" or "landscape" or "portrait", "Invalid drawing-frame display orientation.");
			double tolerance = Number(match, "toleranceMm", 0, 10);
			double cropWidth = orientation == "landscape" ? longEdge : orientation == "portrait" ? shortEdge : width;
			double cropHeight = orientation == "landscape" ? shortEdge : orientation == "portrait" ? longEdge : height;
			if (Optional(layout, "referencePage") is { } referencePage)
			{
				Require(referencePage.ValueKind == JsonValueKind.Object, "Invalid drawing-frame reference page.");
				if (referencePage.TryGetProperty("displayWidthMm", out _) || referencePage.TryGetProperty("displayHeightMm", out _))
				{
					cropWidth = Number(referencePage, "displayWidthMm", 0, 10000, positive: true);
					cropHeight = Number(referencePage, "displayHeightMm", 0, 10000, positive: true);
				}
			}
			var definitionPaper = new DrawingTemplatePaper(paperId, width, height, cropWidth, cropHeight, 0, 1.0);
			ValidateSlots(layout, roles);
			var missing = Optional(layout, "stampSlots") is { } slots && slots.GetArrayLength() > 0
				? DrawingTemplateStore.LayoutState.StampOnly : DrawingTemplateStore.LayoutState.Undefined;
			var summary = new DrawingTemplateStore.Layout(layoutId, layoutName, definitionPaper, orientation, missing, null, tolerance)
			{
				SupportsRecognitionEditing = recognitionEditable
			};
			if (Optional(layout, "recognition") is not { } area)
			{
				summaries.Add(summary);
				continue;
			}
			Object(area, "fields", "extensions");
			var regionFields = Unique(Array(area, "fields", 256, required: true), field => Text(field, "fieldId"), "recognition field IDs");
			Require(regionFields.Keys.All(fields.ContainsKey), "Recognition references an undeclared field ID.");
			if (regionFields.Count == 0 || !recognitionEditable)
			{
				summaries.Add(regionFields.Count == 0 ? summary : summary with { State = DrawingTemplateStore.LayoutState.Unsupported });
				continue;
			}
			Require(recognition.Contains(Regions), "Recognition regions require recognition.regions.v1.");
			var readerRules = Optional(layout, "extensions") is { } layoutExtensions ? Optional(layoutExtensions, Reader) : null;
			if (readerRules is { } knownRules && recognition.Contains(Rules))
				Require(knownRules.ValueKind == JsonValueKind.Object, "Invalid LYPDF recognition rules.");
			var patterns = recognition.Contains(Rules) && readerRules is { } config ? Optional(config, "patterns") : null;
			var labels = recognition.Contains(Rules) && readerRules is { } labelConfig ? Optional(labelConfig, "labels") : null;
			var regions = new Dictionary<string, DrawingSharedRegion>(StringComparer.Ordinal);
			var projectedFields = new List<DrawingInfoField>();
			foreach (var (key, field) in regionFields)
			{
				bool required = Boolean(field, "required", true);
				bool singleLine = Boolean(field, "singleLine", true);
				if (Optional(field, "region") is not { } region)
					continue;
				var parsed = Region(region);
				regions.Add(key, parsed);
				string label = labels is { } labelMap && Optional(labelMap, key) != null ? Label(labelMap, key) : Label(fields[key], "label");
				if (label.Length > 80)
					label = label[..80];
				projectedFields.Add(new DrawingInfoField(key, label, AtReference(parsed, cropWidth, cropHeight), required,
					singleLine, patterns is { } patternMap && Optional(patternMap, key) != null ? Text(patternMap, key) : ""));
			}
			if (projectedFields.Count == 0)
			{
				summaries.Add(summary);
				continue;
			}
			var history = recognition.Contains(Rules) && readerRules is { } ruleConfig ? Optional(ruleConfig, "revisionHistory") : null;
			DrawingSharedRegion? revisionRegion = null;
			DrawingRevisionHistoryTemplate? revisionHistory = null;
			if (history is { } definition && Optional(definition, "region") is { } historyRegion)
			{
				revisionRegion = Region(historyRegion);
				revisionHistory = new DrawingRevisionHistoryTemplate(AtReference(revisionRegion, cropWidth, cropHeight),
					Text(definition, "revisionFieldKey"), Boolean(definition, "newestFirst", true),
					definition.TryGetProperty("firstRevision", out _) ? Text(definition, "firstRevision") : "");
			}
			var projection = new DrawingInfoTemplate
			{
				Id = ProjectionId(id, layoutId),
				Revision = revision,
				Name = displayName,
				UpdatedAt = DateTimeOffset.UnixEpoch,
				Fields = projectedFields.ToArray(),
				DefinitionPaper = definitionPaper,
				RevisionHistory = revisionHistory,
				SharedLayout = new DrawingSharedLayout(id, layoutId, standardId, standardRevision, code, shortEdge, longEdge, orientation,
					tolerance, regions.ToFrozenDictionary(StringComparer.Ordinal), revisionRegion)
			};
			DrawingTemplateRules.Validate(projection);
			summaries.Add(summary with { State = DrawingTemplateStore.LayoutState.Ready, Template = projection, SupportsRecognitionEditing = false });
		}
		return new Entry(id, standardId, standardRevision, standard,
			new DrawingTemplateStore.Scheme(id, name, revision, true, summaries));
	}

	internal byte[]? Edit(DrawingInfoTemplate current, DrawingInfoTemplate edited, Func<int> nextStandardRevision,
		string? newLayoutName = null)
	{
		DrawingSharedLayout identity = current.SharedLayout!;
		if (current.Id != edited.Id || current.Revision != edited.Revision)
			throw new InvalidDataException("The shared drawing-frame identity changed.");
		if (newLayoutName == null && current.Name != edited.Name)
			throw new InvalidDataException("Use Rename to change the name of a shared layout.");
		var (root, template) = EditableScheme(identity.TemplateId);
		var layout = ((JsonArray)template["layouts"]!).OfType<JsonObject>()
			.Single(item => item["id"]!.GetValue<string>() == identity.LayoutId);
		var oldFields = current.Fields.ToDictionary(field => field.Key, StringComparer.Ordinal);
		var newFields = edited.Fields.ToDictionary(field => field.Key, StringComparer.Ordinal);
		var standard = (JsonObject)template["standard"]!;
		var standardFields = (JsonArray)standard["fields"]!;
		var standardKeys = standardFields.OfType<JsonObject>()
			.Select(field => field["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
		var addedDefinitions = edited.Fields.Where(field => !standardKeys.Contains(field.Key)).ToArray();
		if (addedDefinitions.Length != 0)
		{
			foreach (var field in addedDefinitions)
				standardFields.Add(new JsonObject { ["id"] = field.Key, ["label"] = field.Name });
			int revision = nextStandardRevision();
			standard["revision"] = revision;
			template["standardRef"]!["revision"] = revision;
		}
		var recognition = (JsonArray)layout["recognition"]!["fields"]!;
		var items = recognition.OfType<JsonObject>().ToDictionary(item => item["fieldId"]!.GetValue<string>(), StringComparer.Ordinal);
		bool changed = false;
		if (newLayoutName != null && layout["name"]!.GetValue<string>() != newLayoutName)
		{
			layout["name"] = newLayoutName;
			changed = true;
		}
		foreach (string key in oldFields.Keys.Concat(newFields.Keys).Distinct(StringComparer.Ordinal))
		{
			var before = oldFields.GetValueOrDefault(key);
			var after = newFields.GetValueOrDefault(key);
			if (before == after)
				continue;
			changed = true;
			if (!items.TryGetValue(key, out var item))
			{
				item = new JsonObject { ["fieldId"] = key };
				recognition.Add(item);
			}
			if (after == null)
			{
				ClearRegion(item);
				continue;
			}
			if (before == null || !before.RegionFromCornerMm.Equals(after.RegionFromCornerMm))
			{
				string anchor = identity.Regions.GetValueOrDefault(key)?.Anchor ?? "bottomRight";
				WriteRegion(item, anchor, after.RegionFromCornerMm);
			}
			if (before == null || before.Required != after.Required)
				item["required"] = after.Required;
			if (before == null || before.SingleLine != after.SingleLine)
				item["singleLine"] = after.SingleLine;
			if (before?.Name != after.Name)
				EnsureObject(ReaderRules(), "labels")[key] = after.Name;
			if ((before?.Pattern ?? "") != after.Pattern)
				EnsureObject(ReaderRules(), "patterns")[key] = after.Pattern;
		}
		if (current.RevisionHistory != edited.RevisionHistory)
		{
			changed = true;
			var history = EnsureObject(ReaderRules(), "revisionHistory");
			if (edited.RevisionHistory is { } next)
			{
				if (current.RevisionHistory == null || !current.RevisionHistory.RegionFromCornerMm.Equals(next.RegionFromCornerMm))
					WriteRegion(history, identity.RevisionRegion?.Anchor ?? "bottomRight", next.RegionFromCornerMm);
				history["revisionFieldKey"] = next.RevisionFieldKey;
				history["newestFirst"] = next.NewestFirst;
				history["firstRevision"] = next.FirstRevision;
			}
			else
			{
				ClearRegion(history);
			}
		}
		if (!changed)
			return null;
		template["revision"] = checked(current.Revision + 1);
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);

		JsonObject ReaderRules()
		{
			var capabilities = (JsonArray)template["requiredCapabilities"]!["recognition"]!;
			if (!capabilities.Any(item => item?.GetValue<string>() == Rules))
				capabilities.Add(Rules);
			return EnsureObject(EnsureObject(layout, "extensions"), Reader);
		}

		void WriteRegion(JsonObject item, string anchor, PdfRect fromBottomRight)
		{
			DrawingTemplatePaper paper = edited.DefinitionPaper ?? throw new InvalidDataException("A reference page is required.");
			Require(identity.Matches(paper.WidthMm, paper.HeightMm, paper.VisibleWidthMm, paper.VisibleHeightMm),
				"The reference PDF page does not match the selected shared drawing-frame layout.");
			PdfPoint corner = DrawingSharedRegion.AnchorPoint(anchor, paper.VisibleWidthMm, paper.VisibleHeightMm);
			var region = EnsureObject(item, "region");
			region["anchor"] = anchor;
			region["xMm"] = fromBottomRight.X * paper.UserUnit + paper.VisibleWidthMm - corner.X;
			region["yMm"] = fromBottomRight.Y * paper.UserUnit + paper.VisibleHeightMm - corner.Y;
			region["widthMm"] = fromBottomRight.Width * paper.UserUnit;
			region["heightMm"] = fromBottomRight.Height * paper.UserUnit;
		}
	}

	internal byte[]? RenameScheme(string id, int revision, string name)
	{
		var (root, template) = EditableScheme(id);
		if (template["name"]!.GetValue<string>() == name)
			return null;
		template["name"] = name;
		template["revision"] = checked(revision + 1);
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);
		Parse(bytes, allowLocalDraft: true);
		return bytes;
	}

	internal byte[]? RenameLayout(Entry entry, DrawingTemplateStore.Layout layout, string name)
	{
		if (layout.Name == name)
			return null;
		var (root, template) = EditableScheme(entry.Id);
		var node = FindLayoutNode(template, layout.Id);
		node["name"] = name;
		template["revision"] = checked(entry.Scheme.Revision + 1);
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);
	}

	internal byte[] RemoveLayout(Entry entry, DrawingTemplateStore.Layout layout)
	{
		var (root, template) = EditableScheme(entry.Id);
		((JsonArray)template["layouts"]!).Remove(FindLayoutNode(template, layout.Id));
		template["revision"] = checked(entry.Scheme.Revision + 1);
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);
	}

	internal byte[] RemoveCatalogEntry(string id)
	{
		var (root, template) = EditableScheme(id);
		((JsonArray)root["templates"]!).Remove(template);
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);
	}

	internal byte[] ExportScheme(string id)
	{
		var selected = Entries.Single(entry => entry.Id == id);
		Require(selected.Scheme.Layouts.Count != 0, "Add a paper layout before exporting this drawing-frame scheme.");
		string[] emptyIds = Entries.Where(entry => entry.Scheme.Layouts.Count == 0).Select(entry => entry.Id).ToArray();
		if (emptyIds.Length == 0)
			return Bytes;
		// Keep local drafts in the library while allowing the finished entries to be exchanged.
		var (root, _) = EditableScheme(id);
		var templates = (JsonArray)root["templates"]!;
		foreach (var draft in templates.OfType<JsonObject>().Where(node => emptyIds.Contains(node["id"]!.GetValue<string>())).ToArray())
			templates.Remove(draft);
		return Parse(JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions)).Bytes;
	}

	private static JsonObject FindLayoutNode(JsonObject template, string layoutId) => ((JsonArray)template["layouts"]!).OfType<JsonObject>()
		.Single(item => item["id"]!.GetValue<string>() == layoutId);

	private (JsonObject Root, JsonObject Template) EditableScheme(string id)
	{
		var root = (JsonObject)JsonNode.Parse(Root.GetRawText())!;
		var template = root["templates"] is JsonArray group
			? group.OfType<JsonObject>().Single(item => item["id"]!.GetValue<string>() == id)
			: root;
		return (root, template);
	}

	private static void ClearRegion(JsonObject item)
	{
		if (item["region"] is JsonObject region && region["extensions"] is JsonNode extension)
			EnsureObject(item, "extensions")["org.lypdf.cleared-region"] = extension.DeepClone();
		item["region"] = null;
	}

	private static JsonObject EnsureObject(JsonObject owner, string name)
	{
		if (owner[name] is JsonObject obj)
			return obj;
		Require(owner[name] == null, "A drawing-frame extension conflicts with the edit.");
		var result = new JsonObject();
		owner[name] = result;
		return result;
	}

	private static PdfRect AtReference(DrawingSharedRegion region, double width, double height)
	{
		PdfRect absolute = region.ToDisplay(width, height, DrawingTemplateRules.PointsPerMm);
		Require(DrawingTemplateRules.Inside(absolute, new PdfRect(0, 0, width, height)),
			"Drawing-frame recognition region lies outside its reference page.");
		return new PdfRect(absolute.X - width, absolute.Y - height, absolute.Width, absolute.Height);
	}

	private static DrawingSharedRegion Region(JsonElement region)
	{
		Object(region, "anchor", "xMm", "yMm", "widthMm", "heightMm", "extensions");
		string anchor = Text(region, "anchor");
		Require(anchor is "topLeft" or "topRight" or "bottomLeft" or "bottomRight", "Invalid drawing-frame anchor.");
		return new DrawingSharedRegion(anchor, new PdfRect(Number(region, "xMm", -10000, 10000), Number(region, "yMm", -10000, 10000),
			Number(region, "widthMm", 0, 10000, positive: true), Number(region, "heightMm", 0, 10000, positive: true)));
	}

	private static void ValidateSlots(JsonElement layout, Dictionary<string, JsonElement> roles)
	{
		Unique(Array(layout, "stampSlots", 256), slot =>
		{
			Object(slot, "roleId", "enabled", "components", "extensions");
			string role = Text(slot, "roleId");
			Require(roles.ContainsKey(role), "Drawing-frame stamp slot references an undeclared role.");
			Boolean(slot, "enabled");
			var components = Property(slot, "components");
			Object(components, "signature", "personName", "date");
			foreach (var item in components.EnumerateObject())
			{
				var component = item.Value;
				Object(component, "placement", "size", "fit", "sourcePageIndex", "fontSizePt", "sizeFallback", "format", "extensions");
				if (Property(component, "placement") is { ValueKind: not JsonValueKind.Null } placement)
				{
					Object(placement, "anchor", "xMm", "yMm", "rotationDeg", "extensions");
					Require(Text(placement, "anchor") is "topLeft" or "topRight" or "bottomLeft" or "bottomRight" &&
						Number(placement, "rotationDeg", 0, 270) is 0 or 90 or 180 or 270, "Invalid stamp placement.");
					Number(placement, "xMm", -10000, 10000);
					Number(placement, "yMm", -10000, 10000);
				}
				var size = Property(component, "size");
				Object(size, "widthMm", "heightMm", "extensions");
				foreach (string key in new[] { "widthMm", "heightMm" })
					if (Property(size, key).ValueKind != JsonValueKind.Null)
						Number(size, key, 0, 10000, positive: true);
				if (component.TryGetProperty("fit", out _))
					Require(Text(component, "fit") is "contain" or "stretch", "Invalid stamp fit.");
				if (component.TryGetProperty("sourcePageIndex", out _))
					Number(component, "sourcePageIndex", 0, 0);
				if (Optional(component, "fontSizePt") != null)
					Number(component, "fontSizePt", 0, 200, positive: true);
				if (component.TryGetProperty("sizeFallback", out _))
					Require(Text(component, "sizeFallback") is "none" or "signatureOrDefault", "Invalid stamp size fallback.");
				if (component.TryGetProperty("format", out _))
					Require(Text(component, "format") == "yyyy.MM.dd", "Invalid stamp date format.");
			}
			return role;
		}, "stamp role IDs");
	}

	private static string ProjectionId(string template, string layout) => Convert.ToHexStringLower(
		SHA256.HashData(Encoding.ASCII.GetBytes(template + layout)).AsSpan(0, 16));

	private static void CheckDuplicateProperties(JsonElement value)
	{
		if (value.ValueKind == JsonValueKind.Object)
		{
			var names = new HashSet<string>(StringComparer.Ordinal);
			foreach (var property in value.EnumerateObject())
			{
				Require(names.Add(property.Name), "Duplicate drawing-frame property: " + property.Name + ".");
				CheckDuplicateProperties(property.Value);
			}
		}
		else if (value.ValueKind == JsonValueKind.Array)
		{
			foreach (var item in value.EnumerateArray())
				CheckDuplicateProperties(item);
		}
	}

	private static void Object(JsonElement value, params string[] keys)
	{
		Require(value.ValueKind == JsonValueKind.Object, "Invalid drawing-frame object.");
		foreach (var property in value.EnumerateObject())
			Require(keys.Contains(property.Name), "Unknown drawing-frame property: " + property.Name + ".");
		if (value.TryGetProperty("extensions", out var extensions))
		{
			Require(extensions.ValueKind == JsonValueKind.Object, "Invalid drawing-frame extensions object.");
			foreach (var extension in extensions.EnumerateObject())
				Require(Regex.IsMatch(extension.Name, @"\A[a-z][a-z0-9]*(?:[.-][a-z0-9]+)+\z", RegexOptions.CultureInvariant),
					"Invalid drawing-frame extension namespace.");
		}
	}

	private static Dictionary<string, JsonElement> Unique(IEnumerable<JsonElement> values, Func<JsonElement, string> key, string name)
	{
		var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
		foreach (var value in values)
			Require(entries.TryAdd(key(value), value), "Duplicate drawing-frame " + name + ".");
		return entries;
	}

	private static HashSet<string> Capabilities(JsonElement owner, string name, bool required = false)
	{
		var capabilities = Array(owner, name, 32, required);
		var result = new HashSet<string>(StringComparer.Ordinal);
		foreach (var value in capabilities)
			Require(value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) &&
				result.Add(value.GetString()!), "Invalid or repeated drawing-frame capability.");
		return result;
	}

	private static JsonElement Property(JsonElement owner, string name)
	{
		if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(name, out var value))
			throw new InvalidDataException("Missing drawing-frame property: " + name + ".");
		return value;
	}

	private static JsonElement? Optional(JsonElement owner, string name) =>
		owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

	private static JsonElement[] Array(JsonElement owner, string name, int limit, bool required = false)
	{
		if (!owner.TryGetProperty(name, out var value) && !required)
			return [];
		Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= limit, "Invalid drawing-frame array: " + name + ".");
		return value.EnumerateArray().ToArray();
	}

	private static string Text(JsonElement owner, string name)
	{
		var value = Property(owner, name);
		Require(value.ValueKind == JsonValueKind.String, "Invalid drawing-frame text: " + name + ".");
		return value.GetString()!;
	}

	private static string Label(JsonElement owner, string name)
	{
		string text = Text(owner, name);
		Require(text.Length <= 120 && !string.IsNullOrWhiteSpace(text), "Invalid drawing-frame label: " + name + ".");
		return text;
	}

	private static string Id(JsonElement owner, string name)
	{
		string text = Text(owner, name);
		Require(Regex.IsMatch(text, @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant), "Invalid drawing-frame UUID: " + name + ".");
		return text;
	}

	private static string Key(JsonElement owner, string name)
	{
		string text = Text(owner, name);
		Require(Regex.IsMatch(text, @"\A[A-Za-z][A-Za-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant),
			"Invalid drawing-frame ID: " + name + ".");
		return text;
	}

	private static int PositiveInteger(JsonElement owner, string name)
	{
		var value = Property(owner, name);
		if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number) || number < 1)
			throw new InvalidDataException("Invalid drawing-frame revision.");
		return number;
	}

	private static bool Boolean(JsonElement owner, string name, bool? fallback = null)
	{
		if (!owner.TryGetProperty(name, out var value) && fallback.HasValue)
			return fallback.Value;
		Require(value.ValueKind is JsonValueKind.True or JsonValueKind.False, "Invalid drawing-frame flag: " + name + ".");
		return value.GetBoolean();
	}

	private static double Number(JsonElement owner, string name, double min, double max, bool positive = false)
	{
		var value = Property(owner, name);
		if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !double.IsFinite(number) ||
			number < min || number > max || (positive && number == 0))
			throw new InvalidDataException("Invalid drawing-frame length or number: " + name + ".");
		return number;
	}

	private static void Require(bool condition, string message)
	{
		if (!condition)
			throw new InvalidDataException(message);
	}
}
