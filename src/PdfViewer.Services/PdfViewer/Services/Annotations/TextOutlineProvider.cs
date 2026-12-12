using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace PdfViewer.Services.Annotations;

public static class TextOutlineProvider
{
	public const string DefaultFontFamily = "SimHei";

	public static TextOutline? Get(string text, string fontFamily = "SimHei", float emSize = 24f, float? layoutWidth = null)
	{
		try
		{
			using var family = new FontFamily(fontFamily);
			return Get(text, family, emSize, layoutWidth);
		}
		catch (ArgumentException) { return null; }
	}

	internal static TextOutline? Get(string text, FontFamily family, float emSize, float? layoutWidth = null)
	{
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		PathData pathData;
		float num;
		try
		{
			using (GraphicsPath graphicsPath = new GraphicsPath())
			{
				if (layoutWidth.HasValue)
				{
					float valueOrDefault = layoutWidth.GetValueOrDefault();
					graphicsPath.AddString(text, family, 0, emSize, new RectangleF(0f, 0f, valueOrDefault, 100000f), StringFormat.GenericTypographic);
				}
				else
				{
					graphicsPath.AddString(text, family, 0, emSize, new PointF(0f, 0f), StringFormat.GenericTypographic);
				}
				graphicsPath.Flatten(null, 0.25f);
				pathData = graphicsPath.PathData;
			}
			num = (float)family.GetCellAscent(FontStyle.Regular) * emSize / (float)family.GetEmHeight(FontStyle.Regular);
		}
		catch (ArgumentException)
		{
			return null;
		}
		PointF[] points = pathData.Points;
		byte[] types = pathData.Types;
		if (points == null || types == null || points.Length < 3)
		{
			return null;
		}
		TextOutline textOutline = new TextOutline
		{
			Ascent = num
		};
		List<PdfPoint> list = new List<PdfPoint>();
		for (int i = 0; i < points.Length; i++)
		{
			if ((types[i] & 7) == 0 && list.Count > 0)
			{
				textOutline.Polys.Add(list);
				list = new List<PdfPoint>();
			}
			list.Add(new PdfPoint(points[i].X, points[i].Y));
		}
		if (list.Count > 0)
		{
			textOutline.Polys.Add(list);
		}
		textOutline.Polys.RemoveAll((List<PdfPoint> p) => p.Count < 3);
		if (textOutline.Polys.Count == 0)
		{
			return null;
		}
		textOutline.MinX = textOutline.Polys.SelectMany((List<PdfPoint> p) => p).Min((PdfPoint p) => p.X);
		textOutline.MaxX = textOutline.Polys.SelectMany((List<PdfPoint> p) => p).Max((PdfPoint p) => p.X);
		textOutline.MinY = textOutline.Polys.SelectMany((List<PdfPoint> p) => p).Min((PdfPoint p) => p.Y);
		textOutline.MaxY = textOutline.Polys.SelectMany((List<PdfPoint> p) => p).Max((PdfPoint p) => p.Y);
		return textOutline;
	}
}
