namespace PdfViewer.Cad;

public abstract record CadEntity
{
	public CadStyle Style { get; init; } = new CadStyle();

	public int DrawOrder { get; init; }
}
