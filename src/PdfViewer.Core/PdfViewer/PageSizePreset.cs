using System.Globalization;

namespace PdfViewer;

public readonly struct PageSizePreset
{
	public string Id { get; }

	public string Name { get; }

	public double WidthMm { get; }

	public double HeightMm { get; }

	public string Display => $"{Name}    {Fmt(WidthMm)} × {Fmt(HeightMm)} mm";

	public PageSizePreset(string id, string name, double widthMm, double heightMm)
	{
		Id = id;
		Name = name;
		WidthMm = widthMm;
		HeightMm = heightMm;
	}

	public static double MmToPt(double mm)
	{
		return mm * 72.0 / 25.4;
	}

	public (double WidthPt, double HeightPt) GetPt(PageOrientation orientation)
	{
		if (orientation != PageOrientation.Landscape)
		{
			return (WidthPt: MmToPt(WidthMm), HeightPt: MmToPt(HeightMm));
		}
		return (WidthPt: MmToPt(HeightMm), HeightPt: MmToPt(WidthMm));
	}

	public string Describe(PageOrientation orientation)
	{
		(double WidthPt, double HeightPt) pt = GetPt(orientation);
		double item = pt.WidthPt;
		double item2 = pt.HeightPt;
		double mm = ((orientation == PageOrientation.Landscape) ? HeightMm : WidthMm);
		double mm2 = ((orientation == PageOrientation.Landscape) ? WidthMm : HeightMm);
		return $"{Fmt(mm)} × {Fmt(mm2)} mm（{item:0} × {item2:0} pt）";
	}

	private static string Fmt(double mm)
	{
		return mm.ToString((mm % 1.0 == 0.0) ? "0" : "0.#", CultureInfo.InvariantCulture);
	}

	public override string ToString()
	{
		return Display;
	}
}
