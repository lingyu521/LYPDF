using System.Collections.Generic;

namespace PdfViewer;

public sealed record PdfLayerDeletionResult(int Layers, int Pages, int Objects, IReadOnlySet<string> RemovedAnnotationIds);
