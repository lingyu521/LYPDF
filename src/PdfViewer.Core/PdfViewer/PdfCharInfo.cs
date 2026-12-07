namespace PdfViewer;

public readonly struct PdfCharInfo(double l, double r, double b, double t, uint unicode, double rotation = double.NaN)
{
	public readonly double L = l;

	public readonly double R = r;

	public readonly double B = b;

	public readonly double T = t;

	public readonly uint Unicode = unicode;

	public readonly double Rotation = rotation;

	public double Width => R - L;

	public double Height => T - B;

	public double Cx => (L + R) * 0.5;

	public double Cy => (B + T) * 0.5;

	public bool Degenerate
	{
		get
		{
			if (!(Width <= 0.0))
			{
				return Height <= 0.0;
			}
			return true;
		}
	}
}
