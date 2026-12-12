using System.Collections.Generic;

namespace PdfViewer;

public sealed record PdfSignatureInventory(IReadOnlyList<PdfSignatureData> Signatures, IReadOnlyList<PdfSignatureWidget> Widgets);
