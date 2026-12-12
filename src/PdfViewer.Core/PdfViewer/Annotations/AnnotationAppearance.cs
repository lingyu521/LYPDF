using System;
using System.Collections.Generic;
using System.Text.Json;

namespace PdfViewer.Annotations;

public sealed class AnnotationAppearance
{
	[Flags]
	internal enum Property
	{
		None = 0,
		Color = 1,
		Thickness = 2,
		FillOpacity = 4,
		LineStyle = 8,
		FillColor = 0x10,
		HatchColor = 0x20,
		FillStyle = 0x40,
		FillScaleOverride = 0x80,
		FillLineWidth = 0x100,
		FillDotSize = 0x200,
		IsFillHighlight = 0x400,
		ExternalPattern = 0x800,
		Arrow = 0x1000,
		ArrowTail = 0x2000,
		FontFamily = 0x4000,
		FontSize = 0x8000,
		TextRuns = 0x10000,
		TextFrame = 0x20000,
		TextAlignment = 0x40000,
		ImageOutline = 0x80000,
		StampFrameStroke = 0x100000,
		StampFrameFill = 0x200000,
		StampFrameWidth = 0x400000,
		StampOutlineFill = 0x800000,
		TextFrameColor = 0x1000000,
		TextVerticalAlignment = 0x2000000,
		CloudIntensity = 0x4000000
	}

	[Flags]
	private enum Capability
	{
		None = 0,
		Color = 1,
		Stroke = 2,
		Opacity = 4,
		LineStyle = 8,
		Fill = 0x10,
		Arrows = 0x20,
		Font = 0x40,
		Text = 0x80,
		ImageOutline = 0x100,
		VectorStamp = 0x200,
		Highlight = 0x400
	}

	private sealed record Values(uint Color, double Thickness, double FillOpacity, LineStyles LineStyle, uint FillColor, uint HatchColor, FillStyles FillStyle, bool UseCalibratedHatch, double? FillScaleOverride, double? FillScaleAt100Percent, double FillLineWidth, double FillDotSize, bool IsFillHighlight, string? ExternalPatternJson, ArrowStyles Arrow, ArrowStyles ArrowTail, string FontFamily, double FontSize, string? TextRunsJson, bool TextFrame, int TextAlignment, bool ImageOutline, uint StampFrameStroke, uint StampFrameFill, double StampFrameWidth, uint StampOutlineFill, uint? TextFrameColor, int TextVerticalAlignment, double? CloudIntensity, TextLinePattern? TextLine);

	private readonly Values _values;

	private readonly Capability _capabilities;

	private AnnotationAppearance(Values values, Capability capabilities)
	{
		_values = values;
		_capabilities = capabilities;
	}

	public static bool CanCapture(AnnotSpec? annotation)
	{
		if (annotation != null)
		{
			return Capabilities(annotation) != Capability.None;
		}
		return false;
	}

	public static AnnotationAppearance Capture(AnnotSpec annotation)
	{
		ArgumentNullException.ThrowIfNull(annotation, "annotation");
		if (!CanCapture(annotation))
		{
			throw new ArgumentException("The annotation has no paintable appearance.", "annotation");
		}
		return new AnnotationAppearance(Read(annotation), Capabilities(annotation));
	}

	public AnnotationAppearanceChange? CreateChange(AnnotSpec target)
	{
		ArgumentNullException.ThrowIfNull(target, "target");
		if (target.Locked || !CanCapture(target))
		{
			return null;
		}
		Capability capability = Capabilities(target);
		Capability capability2 = _capabilities & capability;
		Values values = Read(target);
		Values values2 = values;
		if (capability2.HasFlag(Capability.Color))
		{
			uint num = (_capabilities.HasFlag(Capability.Highlight) ? _values.FillColor : _values.Color);
			values2 = values2 with
			{
				Color = num
			};
			if (capability.HasFlag(Capability.Highlight))
			{
				values2 = values2 with
				{
					FillColor = num
				};
			}
		}
		if (capability2.HasFlag(Capability.Stroke))
		{
			values2 = values2 with
			{
				Thickness = _values.Thickness
			};
		}
		if (capability2.HasFlag(Capability.Opacity))
		{
			values2 = values2 with
			{
				FillOpacity = _values.FillOpacity
			};
		}
		if (capability2.HasFlag(Capability.LineStyle) &&
			(_values.LineStyle != LineStyles.RevisionCloud || RevisionCloudGeometry.Supports(target)) &&
			(_values.LineStyle != LineStyles.TextLine || TextLinePattern.Supports(target)))
		{
			values2 = values2 with
			{
				LineStyle = _values.LineStyle,
				TextLine = _values.TextLine,
				CloudIntensity = _values.LineStyle == LineStyles.RevisionCloud ? _values.CloudIntensity : values2.CloudIntensity
			};
		}
		if (capability2.HasFlag(Capability.Fill))
		{
			values2 = values2 with
			{
				FillColor = _values.FillColor,
				HatchColor = _values.HatchColor,
				FillStyle = _values.FillStyle,
				FillScaleOverride = _values.FillScaleOverride,
				UseCalibratedHatch = _values.UseCalibratedHatch,
				FillScaleAt100Percent = _values.FillScaleAt100Percent,
				FillLineWidth = _values.FillLineWidth,
				FillDotSize = _values.FillDotSize,
				IsFillHighlight = _values.IsFillHighlight,
				ExternalPatternJson = _values.ExternalPatternJson
			};
		}
		if (capability2.HasFlag(Capability.Arrows))
		{
			values2 = values2 with
			{
				Arrow = _values.Arrow,
				ArrowTail = _values.ArrowTail
			};
		}
		if (capability2.HasFlag(Capability.Font))
		{
			values2 = values2 with
			{
				FontFamily = _values.FontFamily,
				FontSize = _values.FontSize,
				TextRunsJson = null
			};
		}
		if (capability2.HasFlag(Capability.Text))
		{
			values2 = values2 with
			{
				TextFrame = _values.TextFrame,
				TextAlignment = _values.TextAlignment,
				TextVerticalAlignment = _values.TextVerticalAlignment,
				FillColor = _values.FillColor,
				FillOpacity = _values.FillOpacity,
				TextFrameColor = _values.TextFrameColor
			};
		}
		if (capability2.HasFlag(Capability.ImageOutline))
		{
			values2 = values2 with
			{
				ImageOutline = _values.ImageOutline
			};
		}
		if (capability2.HasFlag(Capability.VectorStamp))
		{
			values2 = values2 with
			{
				StampFrameStroke = _values.StampFrameStroke,
				StampFrameFill = _values.StampFrameFill,
				StampFrameWidth = _values.StampFrameWidth,
				StampOutlineFill = _values.StampOutlineFill
			};
		}
		Property property = Changes(values, values2);
		if (property != Property.None)
		{
			return new AnnotationAppearanceChange(target.Id, new AnnotationAppearance(values, capability), new AnnotationAppearance(values2, capability), property);
		}
		return null;
	}

	private static Capability Capabilities(AnnotSpec a)
	{
		if (a.PageMeasurementScale != null)
		{
			return Capability.None;
		}
		bool flag = a.Measurement != null;
		if (flag)
		{
			bool flag2;
			switch (a.Type)
			{
			case "line":
			case "polyline":
			case "polygon":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (flag)
		{
			return Capability.Color | Capability.Stroke | Capability.Font;
		}
		switch (a.Type)
		{
		case "rect":
		case "ellipse":
		case "polygon":
			return Capability.Color | Capability.Stroke | Capability.Opacity | Capability.LineStyle | Capability.Fill;
		case "line":
		case "polyline":
			return Capability.Color | Capability.Stroke | Capability.LineStyle | Capability.Arrows;
		case "pen":
			return Capability.Color | Capability.Stroke | Capability.LineStyle;
		case "text":
			return Capability.Color | Capability.Stroke | Capability.Font | Capability.Text;
		case "highlight":
			return Capability.Color | Capability.Opacity | Capability.Highlight;
		case "squiggly":
		case "strikeout":
		case "underline":
			return Capability.Color | Capability.Stroke;
		case "stamp":
		case "snapshot":
			if (a.VectorPdf is { Length: > 0 } || a.RasterBgra is { Length: > 0 })
				return Capability.Color | Capability.Stroke | Capability.Opacity | Capability.ImageOutline;
			if (a.Type == "stamp" && a.StampOutline != null)
				return Capability.Opacity | Capability.VectorStamp;
			break;
		}
		return Capability.None;
	}

	private static Values Read(AnnotSpec a)
	{
		uint color = a.Color;
		double thickness = a.Thickness;
		double fillOpacity = a.FillOpacity;
		LineStyles lineStyle = a.LineStyle;
		uint fillColor = a.FillColor;
		uint hatchColor = a.HatchColor;
		FillStyles fillStyle = a.FillStyle;
		double? fillScaleOverride = a.FillScaleOverride;
		double fillLineWidth = a.FillLineWidth;
		double fillDotSize = a.FillDotSize;
		bool isFillHighlight = a.IsFillHighlight;
		string externalPatternJson = ((a.ExternalPattern == null) ? null : JsonSerializer.Serialize(a.ExternalPattern, AnnotPdfReader.JsonOptions));
		ArrowStyles arrow = a.Arrow;
		ArrowStyles arrowTail = a.ArrowTail;
		string fontFamily = a.FontFamily;
		double fontSize = a.FontSize;
		List<TextFormatRun> textRuns = a.TextRuns;
		return new Values(color, thickness, fillOpacity, lineStyle, fillColor, hatchColor, fillStyle, a.UseCalibratedHatch, fillScaleOverride, a.FillScaleAt100Percent, fillLineWidth, fillDotSize, isFillHighlight, externalPatternJson, arrow, arrowTail, fontFamily, fontSize, (textRuns == null || textRuns.Count <= 0) ? null : JsonSerializer.Serialize(a.TextRuns), a.TextFrame, a.TextAlignment, a.ImageOutline, a.StampFrameStroke, a.StampFrameFill, a.StampFrameWidth, a.StampOutlineFill, a.TextFrameColor, a.TextVerticalAlignment, a.CloudIntensity, a.TextLine);
	}

	private static Property Changes(Values before, Values after)
	{
		Property result = Property.None;
		Add(Property.Color, before.Color != after.Color);
		Add(Property.Thickness, before.Thickness != after.Thickness);
		Add(Property.FillOpacity, before.FillOpacity != after.FillOpacity);
		Add(Property.LineStyle, before.LineStyle != after.LineStyle || before.TextLine != after.TextLine);
		Add(Property.CloudIntensity, before.CloudIntensity != after.CloudIntensity);
		Add(Property.FillColor, before.FillColor != after.FillColor);
		Add(Property.HatchColor, before.HatchColor != after.HatchColor);
		Add(Property.FillStyle, before.FillStyle != after.FillStyle || before.UseCalibratedHatch != after.UseCalibratedHatch);
		Add(Property.FillScaleOverride, before.FillScaleOverride != after.FillScaleOverride || before.FillScaleAt100Percent != after.FillScaleAt100Percent);
		Add(Property.FillLineWidth, before.FillLineWidth != after.FillLineWidth);
		Add(Property.FillDotSize, before.FillDotSize != after.FillDotSize);
		Add(Property.IsFillHighlight, before.IsFillHighlight != after.IsFillHighlight);
		Add(Property.ExternalPattern, before.ExternalPatternJson != after.ExternalPatternJson);
		Add(Property.Arrow, before.Arrow != after.Arrow);
		Add(Property.ArrowTail, before.ArrowTail != after.ArrowTail);
		Add(Property.FontFamily, before.FontFamily != after.FontFamily);
		Add(Property.FontSize, before.FontSize != after.FontSize);
		Add(Property.TextRuns, before.TextRunsJson != after.TextRunsJson);
		Add(Property.TextFrame, before.TextFrame != after.TextFrame);
		Add(Property.TextFrameColor, before.TextFrameColor != after.TextFrameColor);
		Add(Property.TextAlignment, before.TextAlignment != after.TextAlignment);
		Add(Property.TextVerticalAlignment, before.TextVerticalAlignment != after.TextVerticalAlignment);
		Add(Property.ImageOutline, before.ImageOutline != after.ImageOutline);
		Add(Property.StampFrameStroke, before.StampFrameStroke != after.StampFrameStroke);
		Add(Property.StampFrameFill, before.StampFrameFill != after.StampFrameFill);
		Add(Property.StampFrameWidth, before.StampFrameWidth != after.StampFrameWidth);
		Add(Property.StampOutlineFill, before.StampOutlineFill != after.StampOutlineFill);
		return result;
		void Add(Property flag, bool changed)
		{
			if (changed)
			{
				result |= flag;
			}
		}
	}

	internal void Restore(AnnotSpec target, Property changed)
	{
		Values values = _values;
		if (changed.HasFlag(Property.Color))
		{
			target.Color = values.Color;
		}
		if (changed.HasFlag(Property.Thickness))
		{
			target.Thickness = values.Thickness;
		}
		if (changed.HasFlag(Property.FillOpacity))
		{
			target.FillOpacity = values.FillOpacity;
		}
		if (changed.HasFlag(Property.LineStyle))
		{
			target.LineStyle = values.LineStyle;
			target.TextLine = values.TextLine;
		}
		if (changed.HasFlag(Property.CloudIntensity))
			target.CloudIntensity = values.CloudIntensity;
		if (changed.HasFlag(Property.FillColor))
		{
			target.FillColor = values.FillColor;
		}
		if (changed.HasFlag(Property.HatchColor))
		{
			target.HatchColor = values.HatchColor;
		}
		if (changed.HasFlag(Property.FillStyle))
		{
			target.FillStyle = values.FillStyle;
			target.UseCalibratedHatch = values.UseCalibratedHatch;
		}
		if (changed.HasFlag(Property.FillScaleOverride))
		{
			target.FillScaleOverride = values.FillScaleOverride;
			target.FillScaleAt100Percent = values.FillScaleAt100Percent;
		}
		if (changed.HasFlag(Property.FillLineWidth))
		{
			target.FillLineWidth = values.FillLineWidth;
		}
		if (changed.HasFlag(Property.FillDotSize))
		{
			target.FillDotSize = values.FillDotSize;
		}
		if (changed.HasFlag(Property.IsFillHighlight))
		{
			target.IsFillHighlight = values.IsFillHighlight;
		}
		if (changed.HasFlag(Property.ExternalPattern))
		{
			target.ExternalPattern = ((values.ExternalPatternJson == null) ? null : JsonSerializer.Deserialize<HatchPattern>(values.ExternalPatternJson, AnnotPdfReader.JsonOptions));
		}
		if (changed.HasFlag(Property.Arrow))
		{
			target.Arrow = values.Arrow;
		}
		if (changed.HasFlag(Property.ArrowTail))
		{
			target.ArrowTail = values.ArrowTail;
		}
		if (changed.HasFlag(Property.FontFamily))
		{
			target.FontFamily = values.FontFamily;
		}
		if (changed.HasFlag(Property.FontSize))
		{
			target.FontSize = values.FontSize;
		}
		if (changed.HasFlag(Property.TextRuns))
		{
			target.TextRuns = ((values.TextRunsJson == null) ? null : JsonSerializer.Deserialize<List<TextFormatRun>>(values.TextRunsJson));
		}
		if (changed.HasFlag(Property.TextFrame))
		{
			target.TextFrame = values.TextFrame;
		}
		if (changed.HasFlag(Property.TextFrameColor))
		{
			target.TextFrameColor = values.TextFrameColor;
		}
		if (changed.HasFlag(Property.TextAlignment))
		{
			target.TextAlignment = values.TextAlignment;
		}
		if (changed.HasFlag(Property.TextVerticalAlignment))
		{
			target.TextVerticalAlignment = values.TextVerticalAlignment;
		}
		if (changed.HasFlag(Property.ImageOutline))
		{
			target.ImageOutline = values.ImageOutline;
		}
		if (changed.HasFlag(Property.StampFrameStroke))
		{
			target.StampFrameStroke = values.StampFrameStroke;
		}
		if (changed.HasFlag(Property.StampFrameFill))
		{
			target.StampFrameFill = values.StampFrameFill;
		}
		if (changed.HasFlag(Property.StampFrameWidth))
		{
			target.StampFrameWidth = values.StampFrameWidth;
		}
		if (changed.HasFlag(Property.StampOutlineFill))
		{
			target.StampOutlineFill = values.StampOutlineFill;
		}
	}
}
