using System.Collections.Generic;

namespace PdfViewer.Cad;

public sealed record CadScene(IReadOnlyList<CadPage> Pages, IReadOnlyList<CadLayer> Layers, IReadOnlyList<CadWarning> Warnings);
