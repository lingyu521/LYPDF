namespace PdfViewer;

public readonly record struct PdfPageMovePreview(int DestinationIndex, bool HasChanges);
