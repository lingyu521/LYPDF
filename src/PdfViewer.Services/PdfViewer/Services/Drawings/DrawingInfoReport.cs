using System;
using System.Collections.Generic;

namespace PdfViewer.Services.Drawings;

public sealed record DrawingInfoReport(string SourceSha256, string TemplateId, int TemplateRevision, string TemplateFingerprint, DateTimeOffset RecognizedAt, IReadOnlyList<DrawingPageInfo> Pages, bool FromCache = false);
