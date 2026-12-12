using System;
using System.Collections.Generic;
using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

public sealed record CadExportResult
{
	public string OutputPath { get; init; } = "";

	public string ReportPath { get; init; } = "";

	public string? AssetDirectory { get; init; }

	public string[] Files { get; init; } = Array.Empty<string>();

	public int EntityCount { get; init; }

	public IReadOnlyList<CadPagePlacement> Pages { get; init; } = Array.Empty<CadPagePlacement>();

	public IReadOnlyList<CadLayerMapping> Layers { get; init; } = Array.Empty<CadLayerMapping>();

	public IReadOnlyList<CadFontMapping> Fonts { get; init; } = Array.Empty<CadFontMapping>();

	public IReadOnlyList<CadWarning> Warnings { get; init; } = Array.Empty<CadWarning>();

	public string LibraryVersion { get; init; } = "ACadSharp 3.8.0";
}
