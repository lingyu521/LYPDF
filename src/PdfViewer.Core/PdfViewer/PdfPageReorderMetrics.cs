namespace PdfViewer;

public sealed record PdfPageReorderMetrics(double TotalMs, double SaveBeforeMs, double PrepareMs, double NativeMoveMs, double SaveAfterMs, double IntegrityMs, double LabelsMs, double MetadataMs, int SaveCount, int VerifiedObjects, int Pages, long SnapshotBytes);
