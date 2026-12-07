using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderField(string Key, string Name, string RawText, string Value, bool Required, string Source, bool NeedsReview, IReadOnlyList<string> Warnings, double? Confidence = null);
