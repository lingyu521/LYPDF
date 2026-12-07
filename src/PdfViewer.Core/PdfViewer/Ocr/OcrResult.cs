using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Ocr;

public sealed record OcrResult(IReadOnlyList<OcrLine> Lines, string Source, string ModelVersion, double Milliseconds = 0.0)
{
	public string Text => string.Join("\n", Lines.Select((OcrLine l) => l.Text));

	public bool NeedsReview
	{
		get
		{
			if (Lines.Count != 0)
			{
				return Lines.Any((OcrLine l) => l.Confidence < 0.8);
			}
			return true;
		}
	}
}
