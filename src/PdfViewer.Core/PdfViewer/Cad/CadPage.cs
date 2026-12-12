using System.Collections.Generic;

namespace PdfViewer.Cad;

public sealed record CadPage(int SourcePage, string Label, double WidthMm, double HeightMm, IReadOnlyList<CadEntity> Entities);
