namespace PdfViewer.Drawings;

public sealed record DrawingRevisionHistoryTemplate(PdfRect RegionFromCornerMm, string RevisionFieldKey = "revision", bool NewestFirst = true, string FirstRevision = "");
