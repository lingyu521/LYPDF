using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderScanOptions(string SourceDirectory, bool Recursive = false, IReadOnlyCollection<string>? ExcludedDirectories = null, int MaximumFiles = 10000);
