using System.Collections.Generic;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed record DrawingPageInfo(int Page, double WidthPt, double HeightPt, string PageSize, bool Located, IReadOnlyList<DrawingFieldValue> Fields, string BookmarkTitle, bool NeedsReview, IReadOnlyList<string> Warnings, DrawingRegistrationEvidence? Registration = null, DrawingRevisionCheck? RevisionHistory = null);
