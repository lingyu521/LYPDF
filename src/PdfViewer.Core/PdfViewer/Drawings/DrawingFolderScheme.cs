using System;
using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderScheme
{
	public int SchemaVersion { get; init; } = 1;

	public string Id { get; init; } = Guid.NewGuid().ToString("N");

	public string Name { get; init; } = "";

	public int Revision { get; init; } = 1;

	public double ToleranceMm { get; init; } = 2.0;

	public DrawingFolderTemplateReference? DefaultTemplate { get; init; }

	public IReadOnlyList<DrawingFolderSchemeRule> Rules { get; init; } = Array.Empty<DrawingFolderSchemeRule>();
}
