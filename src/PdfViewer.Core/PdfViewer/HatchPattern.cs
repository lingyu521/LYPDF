using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer;

public sealed class HatchPattern
{
	public string Id { get; set; } = "";

	public string Name { get; set; } = "";

	public float TileW { get; set; }

	public float TileH { get; set; }

	public float DefaultScale { get; set; } = 1f;

	public float DefaultLineWidth { get; set; } = 0.8f;

	public float DefaultDotSize { get; set; } = 1f;

	public List<HatchElement> Elements { get; set; } = new List<HatchElement>();

	public uint? BackgroundArgb { get; set; }

	public uint? ForegroundArgb { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? PdfCell { get; set; }
}
