namespace PdfViewer.Drawings;

public sealed record DrawingFolderOperationEntry(string RowId, string SourcePath, string TargetPath, string SourceSha256, long SourceLength);
