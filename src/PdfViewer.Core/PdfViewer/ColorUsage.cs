namespace PdfViewer;

public sealed class ColorUsage
{
	public byte R;

	public byte G;

	public byte B;

	public long Count;

	public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}
