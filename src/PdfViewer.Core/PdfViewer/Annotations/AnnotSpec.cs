using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

public sealed class AnnotSpec
{
	// Runtime-only flag for two editable source objects with an indistinguishable page-local name.
	internal bool AmbiguousSourceId { get; set; }

	// Read-only provenance for interleaving original appearances on a private flatten snapshot.
	internal int SourceSlot { get; set; } = -1;

	// Only top-level identity fields are normalized. The shared geometry and
	// assets are read exclusively by the existing save-state fingerprint.
	internal AnnotSpec ForBatchComparison(string id, string? parent, string? group, bool resetDate, AnnotSpec media)
	{
		var copy = (AnnotSpec)MemberwiseClone();
		(copy.Id, copy.ParentId, copy.GroupId) = (id, parent, group);
		if (resetDate && Type != "reply") copy.Created = default;
		if (resetDate) copy.TrackingIssue = TrackingIssue?.ForApplyComparison();
		(copy.RasterBgra, copy.VectorPdf) = (media.RasterBgra, media.VectorPdf);
		return copy;
	}

	public bool IsImageAnnotation { get; set; }

	public string Id { get; set; } = Guid.NewGuid().ToString();

	public MeasurementSpec? Measurement { get; set; }

	public MeasurementScale? PageMeasurementScale { get; set; }

	public string Type { get; set; } = "rect";

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public AnnotationCallout Callout { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public CalloutAttachment CalloutAttachment { get; set; }

	// PDF /CL can place the contact anywhere on the text box. Store the
	// position as fractions of its width and height so it follows a resize.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PdfPoint? CalloutPortPosition { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PdfPoint? CalloutCloudContact { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? CalloutArrowScale { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public uint? CalloutStrokeColor { get; set; }

	[JsonIgnore]
	public uint EffectiveCalloutStrokeColor => CalloutStrokeColor ?? Color;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public uint? CalloutCloudStrokeColor { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? CalloutCloudStrokeWidth { get; set; }

	// Pts keeps its legacy layout, followed by independent leader tips.
	// Moving, copying, snapping and page transforms therefore use the same coordinates.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int ExtraLeaderCount { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool PrimaryLeaderRemoved { get; set; }

	[JsonIgnore]
	public int ShapePointCount => Pts.Count - (Type == "text" && Callout != AnnotationCallout.None &&
		ExtraLeaderCount is > 0 and <= AnnotationCalloutGeometry.MaximumExtraLeaders ? ExtraLeaderCount : 0);

	[JsonIgnore]
	public bool HasCallout => Type == "text" && ExtraLeaderCount is >= 0 and <= AnnotationCalloutGeometry.MaximumExtraLeaders && (Callout switch
	{
		AnnotationCallout.Arrow => ShapePointCount == 4,
		AnnotationCallout.Cloud => ShapePointCount >= 5,
		_ => false
	});

	[JsonIgnore]
	public bool HasPolygonCloud => Type == "text" && HasCallout && Callout == AnnotationCallout.Cloud && ShapePointCount >= 6;

	public List<List<PdfPoint>>? TextOutline { get; set; }

	public List<PdfPoint> Pts { get; set; } = new List<PdfPoint>();

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AnnotationArc? Arc { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<AnnotationCurveSegment>? CurveSegments { get; set; }

	public List<PdfRect>? QuadRects { get; set; }

	public List<double>? QuadRotations { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<TextMarkupQuad?>? QuadShapes { get; set; }

	public static readonly uint DefaultStrokeColor = 0xff000000u | AciPalette.GetRgb(230);

	public uint Color { get; set; } = DefaultStrokeColor;

	public uint FillColor { get; set; }

	public uint HatchColor { get; set; } = 4294967040u;

	public const double DefaultStrokePoints = 0.3 * 72 / 25.4;

	public double Thickness { get; set; } = DefaultStrokePoints;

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
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool UseCalibratedHatch { get; set; }

	public double? FillScaleOverride { get; set; }

	// Revu and LYPDF can use different tile sizes at the same nominal scale.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? FillScaleAt100Percent { get; set; }

	public double FillLineWidth { get; set; } = HatchPatternOps.StandardWidth;

	public double FillDotSize { get; set; } = 1.0;

	public HatchPattern? ExternalPattern { get; set; }

	public ArrowStyles Arrow { get; set; }

	public ArrowStyles ArrowTail { get; set; }

	public double? TextBoxWidth { get; set; }

	public LineStyles LineStyle { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public TextLinePattern? TextLine { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasLegacyInkLine { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool RequiresSharedMarkupSave { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? CloudIntensity { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasOutlineOnlyCloudAppearance { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public CloudOutlineTemplate? ImportedCloudOutline { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PolylineStroke? ImportedPolylineStroke { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool UseFlatLineCaps { get; set; }

	public string? Text { get; set; }

	public double FontSize { get; set; } = 14.0;

	public string FontFamily { get; set; } = "SimHei";

	public List<TextFormatRun>? TextRuns { get; set; }

	public bool TextFrame { get; set; }

	public uint? TextFrameColor { get; set; }

	[JsonIgnore]
	public uint EffectiveTextFrameColor => TextFrameColor ?? Color;

	// Keep the original field readable by consumers that accept only the three PDF /Q values.
	[JsonInclude, JsonPropertyName("TextAlignment")]
	public int PdfTextAlignment { get; private set; }

	[JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool TextJustified { get; private set; }

	[JsonIgnore]
	public int TextAlignment
	{
		get => TextJustified ? 3 : PdfTextAlignment;
		set
		{
			TextJustified = value == 3;
			PdfTextAlignment = TextJustified ? 0 : value;
		}
	}

	public int TextVerticalAlignment { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double TextBoxMinWidth { get; set; }

	public double TextBoxMinHeight { get; set; }

	// Opt in only when drawing a new label. Old documents and manual heights
	// (including zero) must not be reinterpreted when the font changes.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool TextBoxMinHeightFollowsFont { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? TextContentWidth { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public double? TextContentHeight { get; set; }

	public double TextBoxHeight { get; set; }

	// Line advance in em for fixed-width frames. Zero retains the legacy auto-growing layout.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public double TextWrapLineScale { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public RevuTextLayout? ImportedLayout { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public RevuCalloutLayout? ImportedCallout { get; set; }

	[JsonIgnore]
	public bool WrapText => WrapLineScale is >= 0.5 and <= 4 && WrapWidth is > 4 and <= 100000;

	// A minimum need not be the displayed width. Justify against the frame the
	// user sees without changing the authored minimum or the other alignments.
	[JsonIgnore]
	public double WrapWidth
	{
		get
		{
			if (!TextJustified) return TextBoxMinWidth;
			double width = TextAnnotationGeometry.FrameWidth(this);
			return width > 0 ? width : 180;
		}
	}

	[JsonIgnore]
	public double WrapLineScale => TextJustified && TextWrapLineScale == 0 ? 1.4 : TextWrapLineScale;

	public double VectorRotation { get; set; }

	public double OriginalWidthPt { get; set; }

	public double OriginalHeightPt { get; set; }

	public bool KeepAspectRatio { get; set; }

	public bool ImageOutline { get; set; }

	public string Note { get; set; } = "";

	// null reads legacy contents. An explicit empty string means the user cleared the issue.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? IssueDescription { get; set; }

	// A description or a comment alone does not enroll a markup in the register.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AnnotationIssue? TrackingIssue { get; set; }

	[JsonIgnore]
	public bool IssueUsesText => Type == "text" && Draft == null;

	[JsonIgnore]
	public string IssueText
	{
		get
		{
			if (IssueUsesText) return Text ?? "";
			if (IssueDescription != null) return IssueDescription;
			if (string.IsNullOrWhiteSpace(Text)) return Note ?? "";
			if (string.IsNullOrWhiteSpace(Note) || Note == Text) return Text;
			return Text + " · " + Note;
		}
	}

	public bool Locked { get; set; }

	public string Author { get; set; } = "";

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Subject { get; set; }

	public DateTime Created { get; set; } = DateTime.Now;

	public string? ParentId { get; set; }

	public string? GroupId { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DraftPart? Draft { get; set; }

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

	public double StampFrameWidth { get; set; } = DefaultStrokePoints;

	public uint StampOutlineFill { get; set; } = 4278190080u;

	public string StampLabel { get; set; } = "";

	[JsonIgnore]
	public HatchPattern? EffectiveHatchPattern => ExternalPattern ??
		(UseCalibratedHatch ? HatchLibrary.FindCalibratedPreset(FillStyle) : null) ?? HatchLibrary.Find(FillStyle.ToString());

	[JsonIgnore]
	public double DefaultFillScale => GetDefaultFillScale(FillStyle, FillScaleAt100Percent, UseCalibratedHatch);

	public double EffectiveFillScale => FillScaleOverride ?? DefaultFillScale;

	[JsonIgnore]
	public double FillScaleRatio => EffectiveFillScale / DefaultFillScale;

	public static double GetDefaultFillScale(FillStyles style, double? importedScale, bool calibrated = false) =>
		importedScale is double value && double.IsFinite(value) && value > 0 ? value :
		(calibrated ? HatchLibrary.FindCalibratedPreset(style)?.DefaultScale : null) ?? HatchLibrary.DefaultScaleFor(style.ToString());
}
