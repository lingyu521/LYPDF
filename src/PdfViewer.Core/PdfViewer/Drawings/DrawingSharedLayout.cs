using System;
using System.Collections.Generic;

namespace PdfViewer.Drawings;

public sealed record DrawingSharedRegion(string Anchor, PdfRect Millimeters)
{
	public PdfRect ToDisplay(double width, double height, double userUnit)
	{
		PdfPoint corner = AnchorPoint(Anchor, width, height);
		double scale = DrawingTemplateRules.PointsPerMm / userUnit;
		return new PdfRect(corner.X + Millimeters.X * scale, corner.Y + Millimeters.Y * scale,
			Millimeters.Width * scale, Millimeters.Height * scale);
	}

	public static PdfPoint AnchorPoint(string anchor, double width, double height) => new(
		anchor is "topRight" or "bottomRight" ? width : 0,
		anchor is "bottomLeft" or "bottomRight" ? height : 0);
}

public sealed record DrawingSharedLayout(string TemplateId, string LayoutId, string StandardId, int StandardRevision,
	string? StandardCode, double ShortEdgeMm, double LongEdgeMm, string Orientation, double ToleranceMm,
	IReadOnlyDictionary<string, DrawingSharedRegion> Regions, DrawingSharedRegion? RevisionRegion)
{
	public bool Matches(double width, double height, double visibleWidth, double visibleHeight)
	{
		return width > 0 && height > 0 && visibleWidth > 0 && visibleHeight > 0 &&
			Math.Abs(Math.Min(width, height) - ShortEdgeMm) <= ToleranceMm + 1e-9 &&
			Math.Abs(Math.Max(width, height) - LongEdgeMm) <= ToleranceMm + 1e-9 &&
			(Orientation == "any" || (Orientation == "landscape" ? visibleWidth >= visibleHeight : visibleWidth < visibleHeight));
	}
}
