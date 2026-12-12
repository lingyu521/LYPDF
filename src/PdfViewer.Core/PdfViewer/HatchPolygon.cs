using System;

namespace PdfViewer;

public sealed class HatchPolygon : HatchElement
{
	public float[] Pts { get; set; } = Array.Empty<float>();
}
