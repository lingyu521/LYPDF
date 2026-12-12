using System;

namespace PdfViewer;

public sealed class BookmarkDestination
{
	public BookmarkView View { get; set; }

	public string? NamedDestination { get; set; }

	public double? X { get; set; }

	public double? Y { get; set; }

	public double? Zoom { get; set; }

	public double[] Parameters { get; set; } = Array.Empty<double>();

	public double?[] NullableParameters { get; set; } = Array.Empty<double?>();

	public BookmarkDestination Clone()
	{
		return new BookmarkDestination
		{
			View = View,
			NamedDestination = NamedDestination,
			X = X,
			Y = Y,
			Zoom = Zoom,
			Parameters = (double[])Parameters.Clone(),
			NullableParameters = (double?[])NullableParameters.Clone()
		};
	}
}
