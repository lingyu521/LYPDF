using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public static class PageSizePresets
{
	public const string CustomId = "Custom";

	public static IReadOnlyList<PageSizePreset> All { get; } = new PageSizePreset[13]
	{
		new PageSizePreset("A0", "A0", 841.0, 1189.0),
		new PageSizePreset("A1", "A1", 594.0, 841.0),
		new PageSizePreset("A2", "A2", 420.0, 594.0),
		new PageSizePreset("A3", "A3", 297.0, 420.0),
		new PageSizePreset("A4", "A4", 210.0, 297.0),
		new PageSizePreset("A0P1_4", "A0 +1/4", 841.0, 1487.0),
		new PageSizePreset("A0P1_2", "A0 +1/2", 841.0, 1784.0),
		new PageSizePreset("A1P1_4", "A1 +1/4", 594.0, 1051.0),
		new PageSizePreset("A1P1_2", "A1 +1/2", 594.0, 1261.0),
		new PageSizePreset("A2P1_4", "A2 +1/4", 420.0, 743.0),
		new PageSizePreset("A2P1_2", "A2 +1/2", 420.0, 892.0),
		new PageSizePreset("A3P1_4", "A3 +1/4", 297.0, 630.0),
		new PageSizePreset("A3P1_2", "A3 +1/2", 297.0, 841.0)
	};

	private static readonly PageSizePreset[] RecognitionSizes = All.Concat(new PageSizePreset[9]
	{
		new PageSizePreset("A5", "A5", 148.0, 210.0),
		new PageSizePreset("A6", "A6", 105.0, 148.0),
		new PageSizePreset("B0", "B0", 1000.0, 1414.0),
		new PageSizePreset("B1", "B1", 707.0, 1000.0),
		new PageSizePreset("B2", "B2", 500.0, 707.0),
		new PageSizePreset("B3", "B3", 353.0, 500.0),
		new PageSizePreset("B4", "B4", 250.0, 353.0),
		new PageSizePreset("B5", "B5", 176.0, 250.0),
		new PageSizePreset("B6", "B6", 125.0, 176.0)
	}).ToArray();

	public static string RecognizePoints(double widthPt, double heightPt)
	{
		if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0.0 || heightPt <= 0.0)
		{
			return "自定义";
		}
		double shortMm = Math.Min(widthPt, heightPt) * 25.4 / 72.0;
		double longMm = Math.Max(widthPt, heightPt) * 25.4 / 72.0;
		(PageSizePreset, double) tuple = (from p in RecognitionSizes
			select (Preset: p, Error: Math.Max(Math.Abs(shortMm - p.WidthMm), Math.Abs(longMm - p.HeightMm))) into p
			orderby p.Error
			select p).First();
		if (!(tuple.Item2 <= 1.5))
		{
			return "自定义";
		}
		return tuple.Item1.Name;
	}

	public static PageSizePreset Find(string? id)
	{
		if (!string.IsNullOrEmpty(id))
		{
			foreach (PageSizePreset item in All)
			{
				if (string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
				{
					return item;
				}
			}
		}
		return Find("A4");
	}

	public static PageSizePreset Custom(double widthMm, double heightMm)
	{
		return new PageSizePreset("Custom", "自定义", widthMm, heightMm);
	}
}
