using System.Text.Json.Serialization;

namespace PdfViewer;

public readonly struct PdfRect
{
	[JsonInclude]
	public readonly double X;

	[JsonInclude]
	public readonly double Y;

	[JsonInclude]
	public readonly double Width;

	[JsonInclude]
	public readonly double Height;

	[JsonConstructor]
	public PdfRect(double x, double y, double width, double height)
	{
		X = x;
		Y = y;
		Width = width;
		Height = height;
	}
}
