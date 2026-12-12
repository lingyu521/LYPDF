using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer.Ocr;

public sealed record OcrLine(string Text, double Confidence, IReadOnlyList<PdfPoint> Quad)
{
	[JsonIgnore]
	public string? DrawingNumberCorrection { get; init; }
}
