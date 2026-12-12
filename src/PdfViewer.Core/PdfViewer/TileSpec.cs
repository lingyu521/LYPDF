namespace PdfViewer;

public readonly struct TileSpec(int col, int row, double dipX, double dipY, double dipW, double dipH, double pdfX, double pdfY, double pdfW, double pdfH)
{
	public readonly int Col = col;

	public readonly int Row = row;

	public readonly double DipX = dipX;

	public readonly double DipY = dipY;

	public readonly double DipW = dipW;

	public readonly double DipH = dipH;

	public readonly double PdfX = pdfX;

	public readonly double PdfY = pdfY;

	public readonly double PdfW = pdfW;

	public readonly double PdfH = pdfH;
}
