using System;
using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderBatch
{
	public string Id { get; init; } = Guid.NewGuid().ToString("N");

	public string SourceDirectory { get; init; } = "";

	public bool Recursive { get; init; }

	public DrawingFolderScheme? Scheme { get; init; }

	public IReadOnlyList<DrawingFolderRow> Rows { get; init; } = Array.Empty<DrawingFolderRow>();

	public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}
