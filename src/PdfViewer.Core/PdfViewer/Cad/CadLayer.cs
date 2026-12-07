namespace PdfViewer.Cad;

public sealed record CadLayer(string Id, string Name, bool Visible = true, bool Locked = false);
