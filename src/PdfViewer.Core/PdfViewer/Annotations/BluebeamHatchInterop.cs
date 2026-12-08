using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PdfViewer.Annotations;

internal static class BluebeamHatchInterop
{
	private const int SupportedFlags = AnnotPdfWriter.ANNOT_PRINT |
		AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS;

	private static readonly Dictionary<string, FillStyles> Standard = new(StringComparer.Ordinal)
	{
		["Brick"] = FillStyles.StandardBrick,
		["Diagonal Brick"] = FillStyles.DiagonalBrick,
		["Horizontal"] = FillStyles.Horizontal,
		["Vertical"] = FillStyles.Vertical,
		["Diagonal Down"] = FillStyles.Diag135,
		["Diagonal Up"] = FillStyles.Hatch,
		["Grid"] = FillStyles.Grid,
		["Weave"] = FillStyles.Weave,
		["10% Dots"] = FillStyles.StandardDots10,
		["20% Dots"] = FillStyles.StandardDots20,
		["30% Dots"] = FillStyles.StandardDots30
	};
	private static readonly Dictionary<FillStyles, string> Names = Standard.ToDictionary(entry => entry.Value, entry => entry.Key);
	// Color-independent signatures of the stock Revu 20 cells. A user-defined
	// tile can have any name, including one already used by a stock pattern.
	private static readonly Dictionary<FillStyles, string> StockCells = new()
	{
		[FillStyles.StandardBrick] = "66AD7F76635BCA37700DBD463C27BDA1A2B1B54F0910B556A098357E9C407316",
		[FillStyles.DiagonalBrick] = "737A6EA9F58EC2678814BA2511677A1648D1BCD28F5AD35EE6E1E95E7625098F",
		[FillStyles.Horizontal] = "9762E2FCF3E7AD4C970D02F4753E7FC3EDBB9ABAF9FC3C251D3102900EC9ECD8",
		[FillStyles.Vertical] = "24DF9A7FE7BE948152D254F5AF60FDBF11DDFCAEC2B9BD33790976720DA85E04",
		[FillStyles.Diag135] = "92AB4D43F46E6B7AFDCC7F95B2AA1EB771667C687C302979C69EBA174BD90219",
		[FillStyles.Hatch] = "C0A10D3B77AF2355E475F3D458338D79066A6272D40D4E5B8415EA1660FA8AB9",
		[FillStyles.Grid] = "2284C0B2A9EFBEA013FC7DF0DC1CC01B3F07CCF1F24101DB6CC3218A292168EE",
		[FillStyles.Weave] = "EDA4510731DA7BE3C4AD83038FB00F9A82769B6D6B89538CCCBA9283FE241885",
		[FillStyles.StandardDots10] = "F6CC0F9E14EE0FDEEDE1C1748801AF781A145D2C9762DBD1CA08E52805C63B46",
		[FillStyles.StandardDots20] = "ED653532ADCAB0E6FEB6A7CB2A064579FD3A0C7AE0C6EC88EE8F6754EC367C94",
		[FillStyles.StandardDots30] = "3CD8D1DCC176746F07A808B4BB826786B3200D263E572DB8DDF7CFBBF1366377"
	};

	internal static IReadOnlyList<FillStyles> LypdfStyles { get; } =
		[FillStyles.Cross, FillStyles.Concrete, FillStyles.Reinforced, FillStyles.Earth, FillStyles.Sand];

	internal sealed record CustomTile(string Name, float Width, float Height, double Scale, PdfHatchCell Cell);

	internal static string? Name(FillStyles style) => style switch
	{
		FillStyles.Brick => Names[FillStyles.StandardBrick],
		FillStyles.Dots => Names[FillStyles.StandardDots10],
		_ => Names.GetValueOrDefault(style)
	};

	internal static bool Supports(AnnotSpec spec) =>
		(spec.Type switch { "rect" or "ellipse" => spec.Pts.Count >= 2, "polygon" => spec.Pts.Count >= 3, _ => false }) &&
		spec.Measurement == null && spec.PageMeasurementScale == null && spec.Rotation == 0 &&
		spec.LineStyle == LineStyles.Solid && (spec.ExternalPattern?.PdfCell != null ||
			spec.ExternalPattern == null && (Name(spec.FillStyle) != null || LypdfStyles.Contains(spec.FillStyle))) &&
		PdfContentOps.A(spec.HatchColor) > 0 && spec.FillOpacity > 0;

	internal static bool Write(nint annotation, AnnotSpec spec, double? preferredRatio = null)
	{
		if (!Supports(spec))
			return false;
		float opacity = (float)(Math.Clamp(spec.FillOpacity, 0, 1) * PdfContentOps.A(spec.HatchColor) / 255.0);
		if (spec.ExternalPattern != null || LypdfStyles.Contains(spec.FillStyle))
		{
			if (DescribeCustom(spec) is not { } custom)
				return false;
			string name = custom.Name.All(c => c <= 127) ? custom.Name : "Imported hatch";
			WriteTile(name, PdfHatchCell.Paint(custom.Cell.Operators, spec.HatchColor), custom.Width, custom.Height, custom.Scale);
			if (name != custom.Name && PdfiumNative.FPDFAnnot_SetStringValue(annotation, "PatternName", custom.Name) == 0)
				throw new IOException("Cannot write the PDF hatch name.");
			return true;
		}
		if (HatchLibrary.Find(spec.FillStyle.ToString()) is not { } pattern)
			return false;
		double effectiveScale = spec.EffectiveFillScale;
		double ratio = preferredRatio ?? effectiveScale / HatchLibrary.DefaultScaleFor(pattern.Id);
		if (ratio is < 0.025 or > 64)
			ratio = 1;
		double baseScale = effectiveScale / ratio;
		float width = (float)(pattern.TileW * baseScale);
		float height = (float)(pattern.TileH * baseScale);
		if (width is < 0.05f or > 4096f || height is < 0.05f or > 4096f)
			return false;
		string cell = HatchPatternOps.RenderCellOps(pattern, spec.HatchColor, 0, baseScale,
			spec.FillLineWidth, spec.FillDotSize / ratio);
		// Custom resources can override a built-in. Leave its normal appearance intact
		// if it cannot be represented by the shared line-and-dot tile.
		if (cell.Length == 0 || cell.Length > 64 * 1024)
			return false;
		WriteTile(Name(spec.FillStyle)!, cell, width, height, ratio);
		return true;

		void WriteTile(string name, string operators, float tileWidth, float tileHeight, double tileScale)
		{
			if (PdfiumNative.FPDFAnnot_SetLypdfHatchInfo(annotation, name, operators, tileWidth, tileHeight,
				(float)tileScale, spec.HatchColor, opacity, spec.IsFillHighlight ? 1 : 0) == 0)
				throw new IOException("Cannot write the editable PDF hatch.");
		}
	}

	internal static CustomTile? DescribeCustom(AnnotSpec spec)
	{
		if (spec.ExternalPattern is { } external)
		{
			return IsName(external.Name) && external.PdfCell is { } text &&
				spec.EffectiveFillScale is >= 0.025 and <= 64 &&
				PdfHatchCell.Parse(text, external.TileW, external.TileH) is { } cell
				? new CustomTile(external.Name, external.TileW, external.TileH, spec.EffectiveFillScale, cell)
				: null;
		}
		if (!LypdfStyles.Contains(spec.FillStyle) || HatchLibrary.Find(spec.FillStyle.ToString()) is not { } local ||
			local.Elements.Count == 0 || local.Elements.Any(element => element is not (HatchLine or HatchCircle)))
			return null;
		double baseScale = HatchLibrary.DefaultScaleFor(local.Id);
		double ratio = spec.EffectiveFillScale / baseScale;
		if (ratio is < 0.025 or > 64 || !double.IsFinite(ratio))
			return null;
		float width = (float)(local.TileW * baseScale);
		float height = (float)(local.TileH * baseScale);
		var ops = new StringBuilder();
		ops.Append(PdfHatchCell.Number(HatchPatternOps.StrokeWidth(spec.FillLineWidth, baseScale))).Append(" w ");
		foreach (var line in local.Elements.OfType<HatchLine>())
		{
			ops.Append(PdfHatchCell.Number(line.X1 * baseScale)).Append(' ')
				.Append(PdfHatchCell.Number(height - line.Y1 * baseScale)).Append(" m ")
				.Append(PdfHatchCell.Number(line.X2 * baseScale)).Append(' ')
				.Append(PdfHatchCell.Number(height - line.Y2 * baseScale)).Append(" l ");
		}
		if (local.Elements.OfType<HatchLine>().Any())
			ops.Append("S ");
		var dots = local.Elements.OfType<HatchCircle>();
		foreach (var dot in dots)
		{
			ops.Append(PdfContentOps.CirclePath((float)(dot.Cx * baseScale), (float)(height - dot.Cy * baseScale),
				(float)(dot.R * spec.FillDotSize))).Append(' ');
		}
		if (dots.Any())
			ops.Append("f ");
		return PdfHatchCell.Parse(ops.ToString(), width, height) is { } parsed
			? new CustomTile($"LYPDF {local.Id} {parsed.Identity[..12]}", width, height, ratio, parsed)
			: null;
	}

	internal static AnnotSpec? Read(nint annotation, double pageHeight, AnnotSpec? previous = null)
	{
		string name = AnnotPdfReader.StringValue(annotation, "PatternName", 514);
		if (!IsName(name))
			return null;
		string? type = PdfiumNative.FPDFAnnot_GetSubtype(annotation) switch
		{
			PdfiumNative.FPDF_ANNOT_SQUARE => "rect",
			PdfiumNative.FPDF_ANNOT_CIRCLE => "ellipse",
			PdfiumNative.FPDF_ANNOT_POLYGON => "polygon",
			_ => null
		};
		if (type == null || previous != null && previous.Type != type)
			return null;
		int flags = PdfiumNative.FPDFAnnot_GetFlags(annotation);
		if ((flags & ~SupportedFlags) != 0 || (flags & AnnotPdfWriter.ANNOT_PRINT) == 0 ||
			PdfiumNative.FPDFAnnot_GetLypdfHatchInfo(annotation, out var hatch) == 0 ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			style.Stroke == 0 || style.FillOpacity > 1 || style.StrokeOpacity > 1)
			return null;
		// Revu can omit both border dictionaries for its default 1-pt
		// solid outline, even though its normal appearance draws it.
		bool defaultBorder = style.LineStyle == 0 &&
			PdfiumNative.FPDFAnnot_HasKey(annotation, "BS") == 0 &&
			PdfiumNative.FPDFAnnot_HasKey(annotation, "Border") == 0 &&
			PdfiumNative.FPDFAnnot_HasKey(annotation, "BE") == 0;
		if (!defaultBorder && (style.LineStyle != (int)PdfMarkupLineStyle.Solid || style.Width is < 0 or > 200))
			return null;
		if (PdfHatchCell.Read(annotation, hatch.TileWidth, hatch.TileHeight) is not { } cell)
			return null;
		bool stock = Standard.TryGetValue(name, out var fillStyle) &&
			(StockCells[fillStyle] == cell.Identity || MatchesPreviousStock(previous, name, hatch, cell));
		if (!stock)
			fillStyle = FillStyles.None;
		// LYPDF advertised the older one-dot preset under the 10% name.
		if (fillStyle == FillStyles.StandardDots10 && previous?.FillStyle == FillStyles.Dots)
			fillStyle = FillStyles.Dots;
		// A Revu edit can replace the legacy portrait tile with its standard
		// square tile. Only preserve the legacy model if its tile survived.
		if (fillStyle == FillStyles.StandardBrick && previous?.FillStyle == FillStyles.Brick &&
			Math.Abs(hatch.TileHeight - 1.5 * hatch.TileWidth) < 0.015 * hatch.TileWidth)
			fillStyle = FillStyles.Brick;
		bool sameLocalTile = !stock && previous is { ExternalPattern: null } &&
			DescribeCustom(previous) is { } own && own.Name == name && own.Cell.Identity == cell.Identity;
		if (sameLocalTile)
			fillStyle = previous!.FillStyle;
		bool embedded = !stock && !sameLocalTile;
		HatchPattern? external = embedded ? new HatchPattern
		{
			Id = $"pdf-hatch-{cell.Identity}",
			Name = name,
			TileW = hatch.TileWidth,
			TileH = hatch.TileHeight,
			DefaultScale = 1,
			DefaultLineWidth = cell.LineWidth,
			Elements = cell.Elements,
			PdfCell = cell.Operators
		} : null;
		if ((external ?? HatchLibrary.Find(fillStyle.ToString())) is not { } pattern)
			return null;
		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		if (string.IsNullOrWhiteSpace(id) || !double.IsFinite(pageHeight))
			return null;

		// Revu repeats several dots in an 18-point cell. The local standard
		// presets use one dot per cell and the same nominal coverage.
		bool standardDots = HatchLibrary.IsStandardDotPattern(pattern.Id);
		bool stockDots = stock && (standardDots || fillStyle == FillStyles.Dots) && Math.Abs(hatch.TileWidth - 18) < 0.01 &&
			Math.Abs(hatch.TileHeight - 18) < 0.01;
		double scale = embedded || stockDots && standardDots ? hatch.Scale :
			hatch.Scale * (stockDots ? hatch.TileWidth / 6.0 : hatch.TileWidth) / pattern.TileW;
		if (scale < 0.0001 || scale > 128 || pattern.TileW * scale < 0.5 || pattern.TileH * scale < 0.5)
			return null;
		var spec = previous ?? new AnnotSpec();
		bool sameStyle = previous?.FillStyle == fillStyle && previous?.ExternalPattern?.Id == external?.Id;
		var rect = hatch.Shape;
		List<PdfPoint>? points = type == "polygon" ? ReadVertices(annotation, pageHeight) :
			[new(rect.left, pageHeight - rect.top), new(rect.right, pageHeight - rect.bottom)];
		if (points == null)
			return null;
		spec.Id = id;
		spec.Type = type;
		spec.Pts = points;
		spec.Rotation = 0;
		spec.Color = style.StrokeOpacity >= 0 ? PdfContentOps.WithAlpha(style.Stroke, style.StrokeOpacity) : style.Stroke;
		spec.Thickness = defaultBorder ? 1 : style.Width;
		spec.LineStyle = LineStyles.Solid;
		spec.FillColor = style.Fill;
		spec.HatchColor = stock ? hatch.Color : cell.Color;
		spec.FillOpacity = style.FillOpacity >= 0 ? style.FillOpacity : 1;
		spec.IsFillHighlight = hatch.Multiply != 0;
		spec.FillStyle = fillStyle;
		spec.ExternalPattern = external;
		double defaultScale = embedded ? 1 : HatchLibrary.DefaultScaleFor(pattern.Id);
		spec.FillScaleOverride = HatchLibrary.ScaleTag(scale) == HatchLibrary.ScaleTag(defaultScale) ? null : scale;
		if (!sameStyle)
		{
			spec.FillLineWidth = embedded ? cell.LineWidth : 0.8 / scale;
			spec.FillDotSize = stockDots ? hatch.Scale : 1;
		}
		spec.Locked = (flags & (AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) != 0;
		spec.Author = AnnotPdfReader.StringValue(annotation, "T", 8192);
		spec.Subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		spec.Note = AnnotPdfReader.StringValue(annotation, "Contents", 65536);
		spec.Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch;
		spec.RequiresSharedMarkupSave = false;
		return spec;
	}

	private static bool IsName(string? name) =>
		!string.IsNullOrWhiteSpace(name) && name.Length <= 256 && !name.Any(char.IsControl);

	private static bool MatchesPreviousStock(AnnotSpec? previous, string name,
		PdfiumNative.NativeSharedHatchInfo hatch, PdfHatchCell cell)
	{
		if (previous is not { ExternalPattern: null } || Name(previous.FillStyle) != name ||
			HatchLibrary.Find(previous.FillStyle.ToString()) is not { } pattern)
			return false;
		double baseScale = hatch.TileWidth / pattern.TileW;
		string ops = HatchPatternOps.RenderCellOps(pattern, previous.HatchColor, 0, baseScale,
			previous.FillLineWidth, previous.FillDotSize / hatch.Scale);
		return PdfHatchCell.Parse(ops, hatch.TileWidth, hatch.TileHeight)?.Identity == cell.Identity;
	}

	private static List<PdfPoint>? ReadVertices(nint annotation, double pageHeight)
	{
		ulong count = PdfiumNative.FPDFAnnot_GetVertices(annotation, [], 0);
		if (count is < 3 or > 4096)
			return null;
		var vertices = new PdfiumNative.FS_POINTF[(int)count];
		if (PdfiumNative.FPDFAnnot_GetVertices(annotation, vertices, count) != count ||
			vertices.Any(vertex => !float.IsFinite(vertex.x) || !float.IsFinite(vertex.y)))
			return null;
		var points = vertices.Select(vertex => new PdfPoint(vertex.x, pageHeight - vertex.y)).ToList();
		if (points[0].Equals(points[^1]))
			points.RemoveAt(points.Count - 1);
		return points.Count >= 3 ? points : null;
	}

	internal static void PreserveUnchangedTile(nint page, int index, int stagedIndex, double pageHeight,
		bool recoverFromPdf, AnnotSpec desired, AnnotationAssetStorage.ReadCache assets)
	{
		nint source = PdfiumNative.FPDFPage_GetAnnot(page, index);
		if (source == 0)
			return;
		try
		{
			if (PdfiumNative.FPDFAnnot_HasKey(source, "PatternName") == 0 ||
				PdfiumNative.FPDFAnnot_GetLypdfHatchInfo(source, out var hatch) == 0)
				return;
			var previous = AnnotPdfReader.ReadOwnedAnnotation(source, assets);
			if (recoverFromPdf)
				previous = Read(source, pageHeight, previous);
			if (previous == null || previous.FillStyle != desired.FillStyle ||
				previous.ExternalPattern?.Id != desired.ExternalPattern?.Id ||
				previous.EffectiveFillScale != desired.EffectiveFillScale || previous.FillDotSize != desired.FillDotSize ||
				previous.FillLineWidth != desired.FillLineWidth || previous.FillColor != desired.FillColor ||
				previous.FillOpacity != desired.FillOpacity || previous.IsFillHighlight != desired.IsFillHighlight)
				return;
			nint replacement = PdfiumNative.FPDFPage_GetAnnot(page, stagedIndex);
			if (replacement == 0)
				return;
			try
			{
				if (previous.HatchColor != desired.HatchColor)
				{
					// A recolored local tile can keep the incoming scale. Revu's
					// percentage and the pattern matrix must stay in agreement.
					if (Write(replacement, desired, hatch.Scale))
						AnnotationAppearanceInterop.RecordAppearance(replacement, desired);
					return;
				}
				bool keepAppearance = previous.Color == desired.Color && previous.Thickness == desired.Thickness &&
					previous.LineStyle == desired.LineStyle && previous.Pts.SequenceEqual(desired.Pts);
				if (PdfiumNative.FPDFAnnot_CopyLypdfHatchTile(source, replacement, keepAppearance ? 1 : 0) != 0)
					AnnotationAppearanceInterop.RecordAppearance(replacement, desired);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(replacement); }
		}
		finally { PdfiumNative.FPDFPage_CloseAnnot(source); }
	}
}
