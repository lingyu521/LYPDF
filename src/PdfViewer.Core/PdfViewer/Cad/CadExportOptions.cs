namespace PdfViewer.Cad;

public sealed record CadExportOptions
{
	public int[]? Pages { get; init; }

	public CadExportFormat Format { get; init; }

	public CadDrawingVersion Version { get; init; } = CadDrawingVersion.R2018;

	public double Scale { get; init; } = 1.0;

	public bool IgnoreLineWeights { get; init; } = true;

	public CadArrangement Arrangement { get; init; }

	public int Columns { get; init; }

	public double PageGapMm { get; init; } = 20.0;

	public bool PageBlocks { get; init; } = true;

	public bool VisibleOnly { get; init; }

	public bool TextAsOutlines { get; init; }

	public int MaxEntities { get; init; } = 1000000;

	public long MaxImageBytes { get; init; } = 268435456L;
}
