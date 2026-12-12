using System.Collections.Generic;

namespace PdfViewer.Services.Drawings;

public sealed record DrawingFieldValue(string Key, string Name, string RawText, string Value, string Source, double? Confidence, string ModelVersion, PdfRect? DisplayRegion, bool NeedsReview, IReadOnlyList<string> Warnings);
