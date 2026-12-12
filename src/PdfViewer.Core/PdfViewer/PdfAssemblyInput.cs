using System.Collections.Generic;

namespace PdfViewer;

public sealed record PdfAssemblyInput(PdfDocument Document, int[] Pages, string Name, int RotateQuarterTurns = 0)
{
	// Keys are physical source page indices, including when a page is used more than once.
	public IReadOnlyDictionary<int, int>? PageRotations { get; init; }

	internal int RotationForPage(int sourcePage)
	{
		int rotation = RotateQuarterTurns;
		if (PageRotations != null && PageRotations.TryGetValue(sourcePage, out int extra))
			rotation += extra;
		return (rotation % 4 + 4) % 4;
	}
}
