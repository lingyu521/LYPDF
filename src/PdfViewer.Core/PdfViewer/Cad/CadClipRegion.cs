using System.Collections.Generic;

namespace PdfViewer.Cad;

internal sealed record CadClipRegion(IReadOnlyList<IReadOnlyList<CadPoint>> Contours)
{
	public bool IsConvex
	{
		get
		{
			if (Contours.Count == 1)
			{
				return CadClipping.IsConvex(Contours[0]);
			}
			return false;
		}
	}
}
