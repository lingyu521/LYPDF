namespace PdfViewer;

public sealed record PdfLayerMergeResult(int Layers, int References, int TargetIndex, string TargetName);
