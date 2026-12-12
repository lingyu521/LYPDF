using System;
using System.Collections.Generic;

namespace PdfViewer;

public sealed record PdfTextEditGeometry(string Text, IReadOnlyList<PdfPoint> Carets, IReadOnlyList<PdfRect> CharacterBounds, bool ExactMapping)
{
	public IReadOnlyList<PdfTextVisualLine> Lines { get; init; } = Array.Empty<PdfTextVisualLine>();
}
