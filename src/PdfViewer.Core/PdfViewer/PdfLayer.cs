namespace PdfViewer;

public sealed record PdfLayer(int Index, int Depth, string Name, bool Visible, bool Locked, bool ViewReadOnly);
