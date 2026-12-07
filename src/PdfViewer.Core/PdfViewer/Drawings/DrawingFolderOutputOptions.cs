using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderOutputOptions(string OutputDirectory, DrawingFolderOutputMode Mode = DrawingFolderOutputMode.Copy, IReadOnlyCollection<string>? BlockedPaths = null, bool AllowNeedsReview = false);
