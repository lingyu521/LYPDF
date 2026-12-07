using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

public sealed class AnnotSpec
{
	public bool IsImageAnnotation { get; set; }

	public string Id { get; set; } = Guid.NewGuid().ToString();

	public MeasurementSpec? Measurement { get; set; }

	public MeasurementScale? PageMeasurementScale { get; set; }

	public string Type { get; set; } = "rect";

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public AnnotationCallout Callout { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public CalloutAttachment CalloutAttachment { get; set; }

	[JsonIgnore]
	public bool HasCallout => Type == "text" && (Callout switch
	{
		AnnotationCallout.Arrow => Pts.Count == 4,
		AnnotationCallout.Cloud => Pts.Count == 5,
		_ => false
	});

	public List<List<PdfPoint>>? TextOutline { get; set; }

	public List<PdfPoint> Pts { get; set; } = new List<PdfPoint>();

	public List<PdfRect>? QuadRects { get; set; }

	public List<double>? QuadRotations { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<TextMarkupQuad?>? QuadShapes { get; set; }

	public uint Color { get; set; } = 4294901760u;

	public uint FillColor { get; set; }

	public uint HatchColor { get; set; } = 4294967040u;

	public double Thickness { get; set; } = 0.4252;

	public double FillOpacity { get; set; } = 1.0;

	public bool IsFillHighlight { get; set; }

	[JsonIgnore]
	public bool HasFillContent
	{
		get
		{
			if (RevisionCloudGeometry.IsCloud(this))
				return false;
			bool flag = PdfContentOps.A(FillColor) > 0 || ExternalPattern != null;
			if (!flag)
			{
				FillStyles fillStyle = FillStyle;
				bool flag2 = (uint)fillStyle <= 1u;
				flag = !flag2;
			}
			return flag;
		}
	}

	public FillStyles FillStyle { get; set; }

	public double? FillScaleOverride { get; set; }

	public double FillLineWidth { get; set; } = 0.8;

	public double FillDotSize { get; set; } = 1.0;

	public HatchPattern? ExternalPattern { get; set; }

	public ArrowStyles Arrow { get; set; }

	public ArrowStyles ArrowTail { get; set; }

	public double? TextBoxWidth { get; set; }

	public LineStyles LineStyle { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasLegacyInkLine { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool RequiresSharedMarkupSave { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? CloudIntensity { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasOutlineOnlyCloudAppearance { get; set; }

	public string? Text { get; set; }

	public double FontSize { get; set; } = 14.0;

	public string FontFamily { get; set; } = "SimHei";

	public List<TextFormatRun>? TextRuns { get; set; }

	public bool TextFrame { get; set; }

	public uint? TextFrameColor { get; set; }

	[JsonIgnore]
	public uint EffectiveTextFrameColor => TextFrameColor ?? Color;

	public int TextAlignment { get; set; }

	public int TextVerticalAlignment { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double TextBoxMinWidth { get; set; }

	public double TextBoxMinHeight { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? TextContentWidth { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? TextContentHeight { get; set; }

	public double TextBoxHeight { get; set; }

	public double VectorRotation { get; set; }

	public double OriginalWidthPt { get; set; }

	public double OriginalHeightPt { get; set; }

	public bool KeepAspectRatio { get; set; }

	public bool ImageOutline { get; set; }

	public string Note { get; set; } = "";

	public bool Locked { get; set; }

	public string Author { get; set; } = "";

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Subject { get; set; }

	public DateTime Created { get; set; } = DateTime.Now;

	public string? ParentId { get; set; }

	public string? GroupId { get; set; }

	public double Rotation { get; set; }

	public byte[]? RasterBgra { get; set; }

	public int RasterW { get; set; }

	public int RasterH { get; set; }

	public byte[]? VectorPdf { get; set; }

	public List<List<PdfPoint>>? StampOutline { get; set; }

	public PdfRect StampBox { get; set; }

	public bool? StampFrameEllipse { get; set; }

	public uint StampFrameStroke { get; set; }

	public uint StampFrameFill { get; set; }

	public double StampFrameWidth { get; set; } = 1.0;

	public uint StampOutlineFill { get; set; } = 4278190080u;

	public string StampLabel { get; set; } = "";

	public double EffectiveFillScale
	{
		get
		{
			if (FillScaleOverride.HasValue)
			{
				return FillScaleOverride.Value;
			}
			return HatchLibrary.DefaultScaleFor(FillStyle.ToString());
		}
	}
}
