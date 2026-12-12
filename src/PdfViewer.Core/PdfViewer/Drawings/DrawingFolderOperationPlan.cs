using System;
using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderOperationPlan
{
	public int SchemaVersion { get; init; } = 1;

	public string Id { get; init; } = Guid.NewGuid().ToString("N");

	public string BatchId { get; init; } = "";

	public string SourceDirectory { get; init; } = "";

	public string OutputDirectory { get; init; } = "";

	public DrawingFolderOutputMode Mode { get; init; }

	public IReadOnlyList<DrawingFolderOperationEntry> Entries { get; init; } = Array.Empty<DrawingFolderOperationEntry>();

	public string PlanHash { get; init; } = "";
}
