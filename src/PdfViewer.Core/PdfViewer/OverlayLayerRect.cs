namespace PdfViewer;

public readonly struct OverlayLayerRect(double x, double y, double w, double h, double padL, double padT, bool empty)
{
	public readonly double X = x;

	public readonly double Y = y;

	public readonly double W = w;

	public readonly double H = h;

	public readonly double PadL = padL;

	public readonly double PadT = padT;

	public readonly bool Empty = empty;

	public static OverlayLayerRect None => new OverlayLayerRect(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, empty: true);
}
