using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Drawings;

public static class DrawingFolderPaperCatalog
{
	public static IReadOnlyList<DrawingFolderPaper> All { get; } = Build();

	private static DrawingFolderPaper[] Build()
	{
		double[] array = new double[11]
		{
			841.0, 594.0, 420.0, 297.0, 210.0, 148.0, 105.0, 74.0, 52.0, 37.0,
			26.0
		};
		double[] array2 = new double[11]
		{
			1000.0, 707.0, 500.0, 353.0, 250.0, 176.0, 125.0, 88.0, 62.0, 44.0,
			31.0
		};
		List<DrawingFolderPaper> list = new List<DrawingFolderPaper>();
		for (int i = 0; i < array.Length; i++)
		{
			list.Add(new DrawingFolderPaper("A" + i, "A" + i, "A" + i, array[i], (i == 0) ? 1189.0 : array[i - 1], "ISO 216:2007"));
		}
		for (int j = 0; j < array2.Length; j++)
		{
			list.Add(new DrawingFolderPaper("B" + j, "B" + j, "B" + j, array2[j], (j == 0) ? 1414.0 : array2[j - 1], "ISO 216:2007"));
		}
		list.AddRange([			new DrawingFolderPaper("2A0", "2A0", "A0", 1189.0, 1682.0, "ISO 216:2007"),			new DrawingFolderPaper("4A0", "4A0", "A0", 1682.0, 2378.0, "ISO 216:2007"),			new DrawingFolderPaper("A1.0", "A1.0", "A1", 594.0, 1189.0, "ISO 5457:1999"),			new DrawingFolderPaper("A2.1", "A2.1", "A2", 420.0, 841.0, "ISO 5457:1999"),			new DrawingFolderPaper("A2.0", "A2.0", "A2", 420.0, 1189.0, "ISO 5457:1999"),			new DrawingFolderPaper("A3.2", "A3.2", "A3", 297.0, 594.0, "ISO 5457:1999"),			new DrawingFolderPaper("A3.1", "A3.1", "A3", 297.0, 841.0, "ISO 5457:1999"),			new DrawingFolderPaper("A3.0", "A3.0", "A3", 297.0, 1189.0, "ISO 5457:1999")
]);
		foreach (PageSizePreset existing in PageSizePresets.All.Where((PageSizePreset p) => p.Id.Contains('P')))
		{
			if (!list.Any((DrawingFolderPaper v) => v.WidthMm == existing.WidthMm && v.HeightMm == existing.HeightMm))
			{
				list.Add(new DrawingFolderPaper(existing.Id, existing.Name, existing.Id.Substring(0, 2), existing.WidthMm, existing.HeightMm, "Common engineering extension"));
			}
		}
		return list.ToArray();
	}

	public static DrawingFolderPaperMatch Recognize(double widthMm, double heightMm, double toleranceMm = 2.0)
	{
		if (!double.IsFinite(widthMm) || !double.IsFinite(heightMm) || widthMm <= 0.0 || heightMm <= 0.0 || !double.IsFinite(toleranceMm) || toleranceMm < 0.0 || toleranceMm > 10.0)
		{
			throw new ArgumentOutOfRangeException("widthMm");
		}
		double shorter = Math.Min(widthMm, heightMm);
		double longer = Math.Max(widthMm, heightMm);
		(DrawingFolderPaper, double)[] array = (from p in All
			select (Paper: p, Error: Math.Max(Math.Abs(shorter - p.WidthMm), Math.Abs(longer - p.HeightMm))) into p
			where p.Error <= toleranceMm
			orderby p.Error
			select p).ToArray();
		if (array.Length == 0)
		{
			return new DrawingFolderPaperMatch(null, 0.0, Ambiguous: false);
		}
		if (array.Length > 1 && Math.Abs(array[0].Item2 - array[1].Item2) < 0.001)
		{
			return new DrawingFolderPaperMatch(null, array[0].Item2, Ambiguous: true);
		}
		return new DrawingFolderPaperMatch(array[0].Item1, array[0].Item2, Ambiguous: false);
	}
}
