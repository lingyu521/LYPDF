using System.Text.Json.Serialization;

namespace PdfViewer.Drawings;

public sealed record DrawingTemplatePaper(string PaperId, double WidthMm, double HeightMm, double VisibleWidthMm, double VisibleHeightMm, int Rotation, double UserUnit)
{
	[JsonIgnore]
	public string Orientation
	{
		get
		{
			if (!(VisibleWidthMm >= VisibleHeightMm))
			{
				return "Portrait";
			}
			return "Landscape";
		}
	}

	public static DrawingTemplatePaper FromGeometry(DrawingFolderPageGeometry page)
	{
		return new DrawingTemplatePaper(DrawingFolderPaperCatalog.Recognize(page.WidthMm, page.HeightMm).Paper?.Id ?? "Custom", page.WidthMm, page.HeightMm, page.VisibleWidthMm, page.VisibleHeightMm, page.Rotation, page.UserUnit);
	}
}
