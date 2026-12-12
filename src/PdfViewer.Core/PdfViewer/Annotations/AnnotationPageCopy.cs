using System.Collections.Generic;

namespace PdfViewer.Annotations;

public sealed record AnnotationPageCopy(int Page, string Payload, IReadOnlySet<string> Ids);
