using System;
using System.Collections.Generic;

namespace PdfViewer.Cad;

public sealed record CadPathEntity : CadEntity
{
	public IReadOnlyList<CadPathSegment> Segments { get; init; } = Array.Empty<CadPathSegment>();

	public bool Stroke { get; init; } = true;

	public int FillRule { get; init; }
}
