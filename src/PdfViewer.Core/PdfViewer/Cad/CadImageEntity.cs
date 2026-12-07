using System;

namespace PdfViewer.Cad;

public sealed record CadImageEntity : CadEntity
{
	public CadPoint Position { get; init; }

	public CadPoint U { get; init; }

	public CadPoint V { get; init; }

	public int PixelWidth { get; init; }

	public int PixelHeight { get; init; }

	public byte[] BgraPixels { get; init; } = Array.Empty<byte>();
}
