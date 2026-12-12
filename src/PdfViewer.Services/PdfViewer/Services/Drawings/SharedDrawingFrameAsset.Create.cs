using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

internal sealed partial class SharedDrawingFrameAsset
{
	private const double NewLayoutToleranceMm = 2;

	internal byte[] AddLayout(Entry entry, DrawingTemplateStore.Layout? source, DrawingTemplatePaper target,
		int standardRevision, string? layoutName, out string layoutId)
	{
		double shortEdge = Math.Min(target.WidthMm, target.HeightMm), longEdge = Math.Max(target.WidthMm, target.HeightMm);
		string orientation = target.Orientation.ToLowerInvariant();
		Require(!entry.Scheme.Layouts.Any(layout => layout.Paper is { } paper &&
			(layout.Orientation == "any" || layout.Orientation == orientation) &&
			Math.Abs(Math.Min(paper.WidthMm, paper.HeightMm) - shortEdge) <= layout.ToleranceMm + NewLayoutToleranceMm &&
			Math.Abs(Math.Max(paper.WidthMm, paper.HeightMm) - longEdge) <= layout.ToleranceMm + NewLayoutToleranceMm),
			"The selected layouts overlap in paper size and orientation.");
		var (root, template) = EditableScheme(entry.Id);
		var standard = (JsonObject)template["standard"]!;
		var papers = (JsonArray)standard["papers"]!;
		var layouts = (JsonArray)template["layouts"]!;
		string label = DrawingFolderPaperCatalog.Recognize(target.WidthMm, target.HeightMm).Paper?.Name
			?? FormattableString.Invariant($"{longEdge:0.#} × {shortEdge:0.#} mm");
		string paperId = "paper_" + Guid.NewGuid().ToString("N");
		layoutId = Guid.NewGuid().ToString("N");
		papers.Add(new JsonObject { ["id"] = paperId, ["label"] = label, ["widthMm"] = target.WidthMm, ["heightMm"] = target.HeightMm });
		var layout = new JsonObject
		{
			["id"] = layoutId, ["name"] = layoutName ?? label,
			["match"] = new JsonObject
			{
				["paperId"] = paperId, ["shortEdgeMm"] = shortEdge, ["longEdgeMm"] = longEdge,
				["displayOrientation"] = orientation, ["toleranceMm"] = NewLayoutToleranceMm
			},
			["referencePage"] = new JsonObject { ["displayWidthMm"] = target.VisibleWidthMm, ["displayHeightMm"] = target.VisibleHeightMm }
		};
		if (source != null)
		{
			var origin = layouts.OfType<JsonObject>().Single(item => item["id"]!.GetValue<string>() == source.Id);
			var extensions = new JsonObject
			{
				["org.lypdf.source"] = new JsonObject { ["layoutId"] = source.Id, ["revision"] = entry.Scheme.Revision }
			};
			if (origin["extensions"]?[Reader] is JsonNode rules)
				extensions.Add(Reader, rules.DeepClone());
			layout["extensions"] = extensions;
			layout["recognition"] = origin["recognition"]!.DeepClone();
		}
		layouts.Add(layout);
		template["revision"] = checked(entry.Scheme.Revision + 1);
		standard["revision"] = standardRevision;
		template["standardRef"]!["revision"] = standardRevision;
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);
	}

	internal byte[] DefineRecognition(Entry entry, DrawingTemplateStore.Layout layout, DrawingInfoTemplate draft, int standardRevision)
	{
		var (root, template) = EditableScheme(entry.Id);
		var node = ((JsonArray)template["layouts"]!).OfType<JsonObject>()
			.Single(item => item["id"]!.GetValue<string>() == layout.Id);
		var standard = (JsonObject)template["standard"]!;
		var standardFields = (JsonArray)(standard["fields"] ??= new JsonArray());
		var labels = standardFields.OfType<JsonObject>()
			.ToDictionary(field => field["id"]!.GetValue<string>(), field => field["label"]!.GetValue<string>(), StringComparer.Ordinal);
		var recognition = EnsureObject(node, "recognition");
		var fields = (JsonArray)(recognition["fields"] ??= new JsonArray());
		var fieldsById = fields.OfType<JsonObject>()
			.ToDictionary(field => field["fieldId"]!.GetValue<string>(), StringComparer.Ordinal);
		var capabilities = (JsonArray)(template["requiredCapabilities"]!["recognition"] ??= new JsonArray());
		AddCapability(Regions);
		int previousFieldCount = standardFields.Count;
		double unit = draft.DefinitionPaper!.UserUnit;
		foreach (var field in draft.Fields)
		{
			if (!labels.TryGetValue(field.Key, out string? label))
			{
				standardFields.Add(new JsonObject { ["id"] = field.Key, ["label"] = field.Name });
				label = field.Name;
			}
			if (!fieldsById.TryGetValue(field.Key, out var item))
			{
				item = new JsonObject { ["fieldId"] = field.Key };
				fields.Add(item);
			}
			item["required"] = field.Required;
			item["singleLine"] = field.SingleLine;
			item["region"] = BottomRightRegion(field.RegionFromCornerMm, unit);
			if (label != field.Name || HasRule("labels", field.Key))
				EnsureObject(ReaderRules(), "labels")[field.Key] = field.Name;
			if (field.Pattern.Length > 0 || HasRule("patterns", field.Key))
				EnsureObject(ReaderRules(), "patterns")[field.Key] = field.Pattern;
		}
		if (draft.RevisionHistory is { } history)
		{
			var historyNode = EnsureObject(ReaderRules(), "revisionHistory");
			historyNode["region"] = BottomRightRegion(history.RegionFromCornerMm, unit);
			historyNode["revisionFieldKey"] = history.RevisionFieldKey;
			historyNode["newestFirst"] = history.NewestFirst;
			historyNode["firstRevision"] = history.FirstRevision;
		}
		else if (node["extensions"]?[Reader] is JsonObject known && known["revisionHistory"] is JsonObject previousHistory)
		{
			ClearRegion(previousHistory);
		}
		if (standardFields.Count != previousFieldCount)
		{
			standard["revision"] = standardRevision;
			template["standardRef"]!["revision"] = standardRevision;
		}
		template["revision"] = checked(entry.Scheme.Revision + 1);
		return JsonSerializer.SerializeToUtf8Bytes(root, DrawingTemplateStore.JsonOptions);

		bool HasRule(string name, string key) => node["extensions"]?[Reader] is JsonObject rules &&
			rules[name] is JsonObject map && map.ContainsKey(key);

		JsonObject ReaderRules()
		{
			AddCapability(Rules);
			return EnsureObject(EnsureObject(node, "extensions"), Reader);
		}

		void AddCapability(string capability)
		{
			if (!capabilities.Any(item => item?.GetValue<string>() == capability))
				capabilities.Add(capability);
		}
	}

	internal static byte[] CreateScheme(string name, IReadOnlyList<DrawingInfoTemplate> sources)
	{
		var papers = new JsonArray();
		var layouts = new JsonArray();
		var layoutMatches = new List<(double Short, double Long, string Orientation)>();
		var fieldNames = new Dictionary<string, string>(StringComparer.Ordinal);
		bool hasRules = false;
		foreach (var source in sources)
		{
			Require(source.SharedLayout == null && source.DefinitionPaper != null, "Only calibrated standalone drawing templates can be combined here.");
			var paper = source.DefinitionPaper!;
			double shortEdge = Math.Min(paper.WidthMm, paper.HeightMm);
			double longEdge = Math.Max(paper.WidthMm, paper.HeightMm);
			string orientation = paper.Orientation.ToLowerInvariant();
			Require(!layoutMatches.Any(match => match.Orientation == orientation &&
				Math.Abs(match.Short - shortEdge) <= 2 * NewLayoutToleranceMm && Math.Abs(match.Long - longEdge) <= 2 * NewLayoutToleranceMm),
				"The selected layouts overlap in paper size and orientation.");
			layoutMatches.Add((shortEdge, longEdge, orientation));
			string paperId = "paper_" + Id();
			string paperLabel = DrawingFolderPaperCatalog.Recognize(paper.WidthMm, paper.HeightMm).Paper?.Name
				?? FormattableString.Invariant($"{longEdge:0.#} × {shortEdge:0.#} mm");
			papers.Add(new JsonObject { ["id"] = paperId, ["label"] = paperLabel, ["widthMm"] = paper.WidthMm, ["heightMm"] = paper.HeightMm });

			var fields = new JsonArray();
			var patterns = new JsonObject();
			foreach (var field in source.Fields)
			{
				Require(!fieldNames.TryGetValue(field.Key, out string? label) || label == field.Name,
					"Selected drawing templates use the same field ID with different names.");
				fieldNames.TryAdd(field.Key, field.Name);
				fields.Add(new JsonObject
				{
					["fieldId"] = field.Key, ["required"] = field.Required, ["singleLine"] = field.SingleLine,
					["region"] = BottomRightRegion(field.RegionFromCornerMm, paper.UserUnit)
				});
				if (field.Pattern.Length > 0)
					patterns.Add(field.Key, field.Pattern);
			}
			var rules = new JsonObject();
			if (patterns.Count > 0)
				rules.Add("patterns", patterns);
			if (source.RevisionHistory is { } history)
			{
				rules.Add("revisionHistory", new JsonObject
				{
					["region"] = BottomRightRegion(history.RegionFromCornerMm, paper.UserUnit), ["revisionFieldKey"] = history.RevisionFieldKey,
					["newestFirst"] = history.NewestFirst, ["firstRevision"] = history.FirstRevision
				});
			}
			var extensions = new JsonObject
			{
				["org.lypdf.source"] = new JsonObject { ["id"] = source.Id, ["revision"] = source.Revision }
			};
			if (rules.Count > 0)
			{
				extensions.Add(Reader, rules);
				hasRules = true;
			}
			layouts.Add(new JsonObject
			{
				["id"] = Id(), ["name"] = paperLabel, ["extensions"] = extensions,
				["match"] = new JsonObject
				{
					["paperId"] = paperId, ["shortEdgeMm"] = shortEdge, ["longEdgeMm"] = longEdge,
					["displayOrientation"] = orientation, ["toleranceMm"] = NewLayoutToleranceMm
				},
				["referencePage"] = new JsonObject { ["displayWidthMm"] = paper.VisibleWidthMm, ["displayHeightMm"] = paper.VisibleHeightMm },
				["recognition"] = new JsonObject { ["fields"] = fields }
			});
		}
		string standardId = Id();
		var standardFields = new JsonArray();
		foreach (var (key, label) in fieldNames)
			standardFields.Add(new JsonObject { ["id"] = key, ["label"] = label });
		var recognition = new JsonArray(Regions);
		if (hasRules)
			recognition.Add(Rules);
		var scheme = new JsonObject
		{
			["format"] = TemplateFormat, ["schemaVersion"] = "2.0.0", ["id"] = Id(), ["revision"] = 1, ["name"] = name,
			["standardRef"] = new JsonObject { ["id"] = standardId, ["revision"] = 1 },
			["standard"] = new JsonObject
			{
				["format"] = "drawing-frame-standard", ["schemaVersion"] = "1.0.0", ["id"] = standardId,
				["revision"] = 1, ["name"] = name, ["papers"] = papers, ["fields"] = standardFields
			},
			["coordinateSystem"] = JsonNode.Parse(CoordinateSystem.GetRawText()),
			["requiredCapabilities"] = new JsonObject { ["read"] = new JsonArray(Geometry), ["recognition"] = recognition },
			["layouts"] = layouts
		};
		return JsonSerializer.SerializeToUtf8Bytes(scheme, DrawingTemplateStore.JsonOptions);

		static string Id() => Guid.NewGuid().ToString("N");
	}

	private static JsonObject BottomRightRegion(PdfRect region, double unit) => new()
	{
		["anchor"] = "bottomRight", ["xMm"] = region.X * unit, ["yMm"] = region.Y * unit,
		["widthMm"] = region.Width * unit, ["heightMm"] = region.Height * unit
	};
}
