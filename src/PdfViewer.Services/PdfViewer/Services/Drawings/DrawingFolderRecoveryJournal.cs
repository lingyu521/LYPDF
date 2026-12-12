using System;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed record DrawingFolderRecoveryJournal(string JournalPath, string PlanId, DrawingFolderOutputMode Mode, DateTimeOffset UpdatedUtc, string State, int TotalEntries, bool CanUndo, bool NeedsRecovery);
