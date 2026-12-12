using System;
using System.Text.Json.Serialization;

namespace PdfViewer.Drawings;

public sealed record DrawingInfoTemplate
{
	public int SchemaVersion { get; init; } = 4;

	public string Id { get; init; } = Guid.NewGuid().ToString("N");

	public int Revision { get; init; } = 1;

	public string Name { get; init; } = "";

	public DrawingInfoField[] Fields { get; init; } = Array.Empty<DrawingInfoField>();

	public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DrawingRevisionHistoryTemplate? RevisionHistory { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DrawingTemplatePaper? DefinitionPaper { get; init; }
	[JsonIgnore]
	public DrawingSharedLayout? SharedLayout { get; init; }
}
