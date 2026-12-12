namespace PdfViewer.Drawings;

public sealed record DrawingRevisionCheck(string[] Entries, string LatestRevision, string DrawingRevision, string[] MissingRevisions, bool NeedsReview, string[] Warnings, string RawText, string Source, PdfRect? DisplayRegion);
