namespace PdfViewer.Cad;

public readonly record struct CadRect(double Left, double Bottom, double Right, double Top)
{
	public double Width => Right - Left;

	public double Height => Top - Bottom;
}
