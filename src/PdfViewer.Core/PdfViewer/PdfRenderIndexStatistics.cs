namespace PdfViewer;

public readonly record struct PdfRenderIndexStatistics(bool NativeApiAvailable, bool IndexUsed, bool Built, bool CacheHit, uint FallbackReason, ulong Revision, ulong TotalObjects, ulong CandidateObjects, ulong BboxTests, ulong RenderedObjects, ulong NodesVisited, ulong IndexBytes, ulong LeafCount, ulong SkippedObjects, double BuildMs, double QueryMs);
