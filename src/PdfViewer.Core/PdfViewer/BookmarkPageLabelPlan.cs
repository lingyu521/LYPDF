using System.Collections.Generic;

namespace PdfViewer;

public sealed record BookmarkPageLabelPlan(IReadOnlyList<BookmarkPageLabelChange> Changes, IReadOnlyList<PageLabelRule> Rules, int MappedPages, int DuplicateTargets, int SkippedBookmarks);
