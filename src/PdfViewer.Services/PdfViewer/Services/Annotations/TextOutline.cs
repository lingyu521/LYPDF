using System.Collections.Generic;

namespace PdfViewer.Services.Annotations;

public sealed class TextOutline
{
	public double MinX;

	public double MinY;

	public double MaxX;

	public double MaxY;

	public List<List<PdfPoint>> Polys { get; } = new List<List<PdfPoint>>();

	public double Ascent { get; set; }

	public double Width => MaxX - MinX;

	public double Height => MaxY - MinY;
}
