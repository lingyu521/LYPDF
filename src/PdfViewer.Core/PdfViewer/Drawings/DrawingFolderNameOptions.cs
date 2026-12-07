using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderNameOptions
{
	public IReadOnlyList<string> Fields { get; init; } = ["drawingNumber","revision","drawingTitle" ];

	public string Separator { get; init; } = "-";

	public IReadOnlyList<string>? Separators { get; init; }

	public string Prefix { get; init; } = "";

	public string Suffix { get; init; } = "";

	public int SequenceStart { get; init; } = 1;

	public int SequenceDigits { get; init; } = 3;

	public bool OmitEmptyFields { get; init; } = true;

	public const string Discipline = "$discipline";

	public const string OriginalName = "$original";

	public const string Sequence = "$sequence";
}
