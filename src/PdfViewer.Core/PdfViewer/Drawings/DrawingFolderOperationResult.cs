using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingFolderOperationResult(string JournalPath, int Succeeded, int Failed, int Skipped, bool Cancelled, bool CanUndo, IReadOnlyList<string> Errors);
