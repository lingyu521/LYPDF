using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderRow
{
	public string Id { get; init; } = Guid.NewGuid().ToString("N");

	public string SourcePath { get; init; } = "";

	public string RelativePath { get; init; } = "";

	public string SourceSha256 { get; init; } = "";

	public long SourceLength { get; init; }

	public DateTimeOffset SourceModifiedUtc { get; init; }

	public bool Included { get; init; } = true;

	public bool ReviewConfirmed { get; init; }

	public int PageCount { get; init; }

	public double WidthMm { get; init; }

	public double HeightMm { get; init; }

	public double VisibleWidthMm { get; init; }

	public double VisibleHeightMm { get; init; }

	public int Rotation { get; init; }

	[JsonIgnore]
	public int ReadRotationQuarterTurns { get; init; }

	public double UserUnit { get; init; } = 1.0;

	public string Orientation { get; init; } = "Landscape";

	public string PaperId { get; init; } = "Custom";

	public string PaperName { get; init; } = "Custom";

	public string PaperFamily { get; init; } = "Custom";

	public double SizeErrorMm { get; init; }

	public DrawingFolderRowStatus Status { get; init; }

	public string Error { get; init; } = "";

	public DrawingFolderTemplateReference? Template { get; init; }

	public DrawingFolderTemplateReference? ManualTemplate { get; init; }

	public string MatchRule { get; init; } = "missing";

	public IReadOnlyList<DrawingFolderField> Fields { get; init; } = Array.Empty<DrawingFolderField>();

	public bool RevisionHistoryNeedsReview { get; init; }

	public DrawingRevisionCheck? RevisionHistory { get; init; }

	public string? RevisionFieldKey { get; init; }

	public IReadOnlyDictionary<string, string> ManualValues { get; init; } = new Dictionary<string, string>();

	public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

	public string NewFileName { get; init; } = "";

	public IReadOnlyList<string>? NameFieldKeys { get; init; }

	public IReadOnlyList<string> NameIssues { get; init; } = Array.Empty<string>();

	public bool HasNamingField(string key) =>
		ManualValues.ContainsKey(key) || Fields.Any(field => field.Key == key);

	// A failed extraction remains visible for review. A manually supplied name can proceed
	// once every part is available; the output preflight still validates the file itself.
	public bool CanUseManualNameAfterReadError =>
		Status == DrawingFolderRowStatus.NeedsReview &&
		Error is not ("sourceChanged" or "sourceSizeLimit") &&
		NameFieldKeys is { Count: > 0 } keys &&
		keys.Any(key => ManualValues.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)) &&
		keys.All(HasNamingField);

	public string Value(string key)
	{
		string text;
		if (!ManualValues.TryGetValue(key, out string value))
		{
			text = Fields.FirstOrDefault((DrawingFolderField field) => field.Key == key)?.Value;
			if (text == null)
			{
				return "";
			}
		}
		else
		{
			text = value;
		}
		return text;
	}
}
