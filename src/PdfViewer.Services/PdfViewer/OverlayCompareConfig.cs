namespace PdfViewer;

public class OverlayCompareConfig
{
	public int DisplayMode { get; set; } = (int)OverlayCompositor.DisplayMode.Blend;

	public string? ComparePath { get; set; }

	public int PageB1 { get; set; }

	public int Align { get; set; }

	public double ToleranceMm { get; set; }

	public int ColorA { get; set; }

	public int ColorB { get; set; }
}
