namespace PdfViewer;

public sealed record RegionBookmarkPlacement(RegionBookmarkAnchor Anchor = RegionBookmarkAnchor.BottomRight, bool ScaleWithPage = false);
