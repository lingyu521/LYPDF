namespace PdfViewer.Cad;

public sealed record CadPathSegment(CadSegmentKind Kind, CadPoint End, CadPoint Control1 = default(CadPoint), CadPoint Control2 = default(CadPoint), bool Close = false);
