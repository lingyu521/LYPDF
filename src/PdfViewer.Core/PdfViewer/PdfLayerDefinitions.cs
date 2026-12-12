using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PdfViewer;

public sealed class PdfLayerDefinitions
{
	public string Format { get; set; } = "LYPDF.LayerDefinitions";

	public int Version { get; set; } = 1;

	public List<PdfLayerDefinition> Layers { get; set; } = new List<PdfLayerDefinition>();

	public void Validate()
	{
		if (Format != "LYPDF.LayerDefinitions" || Version != 1 || Layers == null || Layers.Count > 10000)
		{
			throw new InvalidDataException("不是受支持的 LYPDF 图层定义文件。");
		}
		int num = -1;
		foreach (PdfLayerDefinition layer in Layers)
		{
			if (layer == null || string.IsNullOrWhiteSpace(layer.Name) || layer.Name.Length > 1024 || layer.Depth < 0 || layer.Depth > 32 || layer.Depth > num + 1)
			{
				throw new InvalidDataException("图层名称或层级无效。");
			}
			num = layer.Depth;
		}
	}

	public static PdfLayerDefinitions Parse(string json)
	{
		if (json.Length > 4194304)
		{
			throw new InvalidDataException("图层定义文件过大。");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(json);
		JsonElement value = jsonDocument.RootElement;
		if (value.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.TryGetProperty("Format", out value) || !jsonDocument.RootElement.TryGetProperty("Version", out value) || !jsonDocument.RootElement.TryGetProperty("Layers", out value))
		{
			throw new InvalidDataException("缺少图层定义格式、版本或图层列表。");
		}
		PdfLayerDefinitions? pdfLayerDefinitions = JsonSerializer.Deserialize<PdfLayerDefinitions>(json, new JsonSerializerOptions
		{
			MaxDepth = 64
		}) ?? throw new InvalidDataException("图层定义文件为空。");
		pdfLayerDefinitions.Validate();
		return pdfLayerDefinitions;
	}
}
