using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PdfViewer.Annotations;

internal static partial class BluebeamCalloutInterop
{
	internal static bool IsCandidate(nint annotation) =>
		PdfiumNative.FPDFAnnot_GetSubtype(annotation) == PdfiumNative.FPDF_ANNOT_FREETEXT &&
		PdfiumNative.FPDFAnnot_HasKey(annotation, "CL") != 0 &&
		AnnotPdfReader.StringValue(annotation, "IT", 64) == "FreeTextCallout";

	internal static AnnotSpec? Read(nint annotation, nint companion, double pageHeight, AnnotSpec? previous = null, bool plain = false, bool inGroup = false)
	{
		if (plain && (PdfiumNative.FPDFAnnot_GetSubtype(annotation) != PdfiumNative.FPDF_ANNOT_FREETEXT ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "CL") != 0 ||
			AnnotPdfReader.StringValue(annotation, "IT", 64) is not ("" or "FreeText")))
			return null;
		if ((!plain && !IsCandidate(annotation)) || !double.IsFinite(pageHeight) ||
			PdfiumNative.FPDFAnnot_HasKey(annotation, "BsiCLAux") != 0 ||
			(!inGroup && PdfiumNative.FPDFAnnot_HasKey(annotation, "IRT") != 0) ||
			PdfiumNative.FPDFAnnot_GetRect(annotation, out var box) == 0)
			return null;

		bool cloud = AnnotPdfReader.StringValue(annotation, "ITEx", 64) == "PolyText";
		if (cloud != (companion != 0) ||
			!cloud && !inGroup && PdfiumNative.FPDFAnnot_HasKey(annotation, "GroupNesting") != 0 ||
			SharedMarkupFields.ReadNumbers(annotation, "Rotation", 1).Any(value => Math.Abs(value % 360) > 0.001f))
			return null;

		string id = AnnotPdfReader.StringValue(annotation, "NM", 512);
		string text = AnnotPdfReader.StringValue(annotation, "Contents", 16386).Replace("\r\n", "\n").Replace('\r', '\n');
		float[] border = SharedMarkupFields.ReadNumbers(annotation, "RD", 4);
		if (plain && PdfiumNative.FPDFAnnot_HasKey(annotation, "RD") == 0)
			border = [0, 0, 0, 0];
		float[] leader = plain ? [] : SharedMarkupFields.ReadNumbers(annotation, "CL", 6);
		if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text) ||
			border.Length != 4 || border.Any(value => value < 0) || !plain && leader.Length is not (4 or 6))
			return null;
		if (PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(annotation, out var style) == 0 ||
			style.LineStyle is not (0 or 1) || !float.IsFinite(style.Width) || style.Width is < -1 or > 200)
			return null;
		uint stroke = 0xff000000;
		double width = Math.Max(0, style.Width);
		if (!plain && !TryLeaderStroke(annotation, out stroke, out width))
			return null;

		double left = box.left + border[0], right = box.right - border[2];
		double top = pageHeight - box.top + border[3], bottom = pageHeight - box.bottom - border[1];
		// /Rotate describes a counterclockwise turn in PDF coordinates. The editor uses top-left origins.
		var rotation = SharedMarkupFields.ReadNumbers(annotation, "Rotate", 1);
		if (PdfiumNative.FPDFAnnot_HasKey(annotation, "Rotate") != 0 &&
			(rotation.Length != 1 || rotation[0] % 90 != 0)) return null;
		int turn = (int)((rotation.FirstOrDefault() % 360 + 360) % 360);
		double frameWidth = right - left, frameHeight = bottom - top;
		if (turn is 90 or 270) (frameWidth, frameHeight) = (frameHeight, frameWidth);
		if (frameWidth is <= 0 or > 14400 || frameHeight is <= 0 or > 14400 ||
			!double.IsFinite(frameWidth) || !double.IsFinite(frameHeight))
			return null;
		var tip = plain ? default : new PdfPoint(leader[0], pageHeight - leader[1]);
		var port = plain ? default : new PdfPoint(leader[^2], pageHeight - leader[^1]);
		var elbow = leader.Length == 6 ? new PdfPoint(leader[2], pageHeight - leader[3]) :
			new PdfPoint((tip.X + port.X) / 2, (tip.Y + port.Y) / 2);
		if (!plain && (port.X < left - 1 || port.X > right + 1 || port.Y < top - 1 || port.Y > bottom + 1 ||
			Math.Min(Math.Min(Math.Abs(port.X - left), Math.Abs(port.X - right)),
				Math.Min(Math.Abs(port.Y - top), Math.Abs(port.Y - bottom))) > 1))
			return null;

		var endings = SharedMarkupFields.ReadLineEndings(annotation);
		var ending = endings.Length == 1 ? endings[0] : PdfMarkupLineEnding.None;
		if (endings.Length > 1 || endings.Length == 0 && PdfiumNative.FPDFAnnot_HasKey(annotation, "LE") != 0 ||
			ending is not (PdfMarkupLineEnding.None or PdfMarkupLineEnding.OpenArrow or PdfMarkupLineEnding.ClosedArrow) ||
			cloud && ending != PdfMarkupLineEnding.None)
			return null;

		string subject = AnnotPdfReader.StringValue(annotation, "Subj", 8192);
		string css = AnnotPdfReader.StringValue(annotation, "DS", 8192);
		string richText = AnnotPdfReader.StringValue(annotation, "RC", 65536);
		// The editable text model represents plain text and simple font sizing.
		// Keep more complex runs in their original PDF appearance.
		if (UnsupportedRichStyle().IsMatch(css))
			return null;
		string defaultAppearance = AnnotPdfReader.StringValue(annotation, "DA", 8192);
		var font = CssFont().Match(css);
		string family = font.Success ? font.Groups[1].Value.Trim(' ', '\'', '"') : "Helvetica";
		if (family.Length == 0 || family.Length > 128)
			return null;
		double size = ParseSize(font.Success ? font.Groups[2].Value : PdfFontSize().Match(defaultAppearance).Groups[1].Value);
		uint? appearanceInk = PdfColor(defaultAppearance);
		uint? declared = CssColor(css) ?? appearanceInk;
		if (!TryReadUniformStyle(richText, (family, size), out var typeface, declared, out var visibleColor, appearanceInk))
			return null;
		uint textColor = visibleColor ?? declared ?? stroke;
		double lineScale = 0;
		if (!inGroup || frameHeight >= typeface.Size * 2)
		{
			var match = CssLineHeight().Match(css);
			lineScale = double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double advance)
				&& advance / typeface.Size is >= .5 and <= 4 ? advance / typeface.Size : 1.15;
		}
		var alignments = SharedMarkupFields.ReadNumbers(annotation, "Q", 1);
		int horizontal = CssHorizontal().Match(css).Groups[1].Value.ToLowerInvariant() switch
		{
			"left" => 0, "center" => 1, "right" => 2,
			_ => alignments.Length == 1 ? Math.Clamp((int)alignments[0], 0, 2) : 0
		};
		int vertical = CssVertical().Match(css).Groups[1].Value.ToLowerInvariant() switch
		{
			"middle" => 1, "bottom" => 2, _ => 0
		};
		var scales = SharedMarkupFields.ReadNumbers(annotation, "LES", 1);
		double? arrowScale = ending == PdfMarkupLineEnding.None ? null :
			scales.Length == 1 && scales[0] is > 0 and <= 128 ? scales[0] : width;
		var first = turn switch
		{
			90 => new PdfPoint(left, bottom), 180 => new PdfPoint(right, bottom),
			270 => new PdfPoint(right, top), _ => new PdfPoint(left, top)
		};
		var last = AnnotationPlacement.Rotate(first.Offset(frameWidth, frameHeight), first, -turn);
		var localPort = AnnotationPlacement.Rotate(port, first, turn);
		var spec = new AnnotSpec
		{
			Id = id, Type = "text", Text = text, Rotation = -turn,
			Callout = plain ? AnnotationCallout.None : cloud ? AnnotationCallout.Cloud : AnnotationCallout.Arrow,
			CalloutPortPosition = plain ? null : new PdfPoint((localPort.X - first.X) / frameWidth, (localPort.Y - first.Y) / frameHeight),
			CalloutStrokeColor = plain || stroke == textColor ? null : stroke,
			CalloutArrowScale = plain ? null : arrowScale,
			Pts = plain ? [first, last] : [first, last, elbow, tip],
			Arrow = ending switch
			{
				PdfMarkupLineEnding.OpenArrow => ArrowStyles.Hollow,
				PdfMarkupLineEnding.ClosedArrow => ArrowStyles.Full, _ => ArrowStyles.None
			},
			Color = textColor, Thickness = width, TextFrame = style.Width > 0,
			TextFrameColor = style.Width > 0 ? PdfColor(defaultAppearance) ?? stroke : null,
			FillColor = style.Stroke, FillOpacity = style.FillOpacity >= 0 ? Math.Clamp(style.FillOpacity, 0, 1) : 1,
			TextWrapLineScale = lineScale, TextBoxWidth = frameWidth, TextBoxHeight = frameHeight, TextBoxMinWidth = frameWidth, TextBoxMinHeight = frameHeight,
			TextAlignment = horizontal, TextVerticalAlignment = vertical, FontFamily = typeface.Family, FontSize = typeface.Size,
			Locked = (PdfiumNative.FPDFAnnot_GetFlags(annotation) & (AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) != 0,
			Author = AnnotPdfReader.StringValue(annotation, "T", 8192),
			Subject = subject.Length == 0 || subject == (cloud ? "Cloud+" : "Callout") ? null : subject,
			Created = PdfDocument.ReadAnnotationCreationDate(AnnotPdfReader.StringValue(annotation, "CreationDate", 64)) ?? DateTime.UnixEpoch,
			TrackingIssue = previous?.TrackingIssue,
			GroupId = previous?.GroupId
		};
		spec.ImportedLayout = RevuTextLayout.Read(annotation, spec);
		if (PdfiumNative.FPDFAnnot_HasKey(annotation, "CLEx") != 0)
		{
			// The bounded LYpdfium array reader rejects capacities above 16.
			var tips = SharedMarkupFields.ReadNumbers(annotation, "CLEx", 16);
			if (plain || cloud || tips.Length == 0 || tips.Length % 2 != 0 ||
				tips.Any(v => !float.IsFinite(v) || Math.Abs(v) > 1e8)) return null;
			for (int i = 0; i < tips.Length; i += 2)
				spec.Pts.Add(new PdfPoint(tips[i], pageHeight - tips[i + 1]));
			spec.ExtraLeaderCount = tips.Length / 2;
		}
		if (leader.Length == 6)
			spec.ImportedCallout = RevuCalloutLayout.Read(annotation, spec, port, pageHeight);
		return !cloud || AttachCloud(spec, companion, tip, pageHeight, previous?.HasPolygonCloud == true) ? spec : null;
	}

	private static bool AttachCloud(AnnotSpec spec, nint cloud, PdfPoint tip, double pageHeight, bool keepPolygon)
	{
		if (PdfiumNative.FPDFAnnot_GetSubtype(cloud) != PdfiumNative.FPDF_ANNOT_POLYGON ||
			AnnotPdfReader.StringValue(cloud, "RT", 32) != "Group" ||
			AnnotPdfReader.StringValue(cloud, "IT", 64) != "PolygonCloud" ||
			AnnotPdfReader.StringValue(cloud, "ITEx", 64) != "PolyText" ||
			PdfiumNative.FPDFAnnot_GetCloudyBorderIntensity(cloud, out float intensity) == 0 ||
			PdfiumNative.FPDFAnnot_GetLypdfMarkupStyle(cloud, out var style) == 0 ||
			style.Fill != 0 || PdfContentOps.A(style.Stroke) != 255 || style.Width is <= 0 or > 200)
			return false;
		ulong count = PdfiumNative.FPDFAnnot_GetVertices(cloud, [], 0);
		// A PDF may repeat its first vertex to close an otherwise valid contour.
		if (count < 3 || count > AnnotationCalloutGeometry.MaximumCloudVertices + 1)
			return false;
		var raw = new PdfiumNative.FS_POINTF[(int)count];
		if (PdfiumNative.FPDFAnnot_GetVertices(cloud, raw, count) != count)
			return false;
		var vertices = raw.Select(point => new PdfPoint(point.x, pageHeight - point.y)).ToList();
		if (vertices[0].Equals(vertices[^1]))
			vertices.RemoveAt(vertices.Count - 1);
		if (!AnnotationCalloutGeometry.IsValidCloudPolygon(vertices))
			return false;
		var bounds = AnnotationCalloutGeometry.CloudBounds(vertices);
		double right = bounds.X + bounds.Width, bottom = bounds.Y + bounds.Height;
		bool rectangle = !keepPolygon && PdfiumNative.FPDFAnnot_HasKey(cloud, "Curves") == 0 && vertices.Count == 4 &&
			bounds.Width >= AnnotationCalloutGeometry.MinimumCloudSide && bounds.Height >= AnnotationCalloutGeometry.MinimumCloudSide &&
			new[] { bounds.X, right }.All(x => new[] { bounds.Y, bottom }.All(y =>
				vertices.Any(point => Math.Abs(point.X - x) < .001 && Math.Abs(point.Y - y) < .001)));
		spec.Pts.RemoveAt(AnnotationCalloutGeometry.CloudVertexStart);
		if (rectangle)
			spec.Pts.AddRange([new(bounds.X, bounds.Y), new(right, bottom)]);
		else
			spec.Pts.AddRange(vertices);
		if (!BluebeamCurveInterop.Read(cloud, spec, pageHeight))
			return false;
		spec.CalloutCloudContact = new((tip.X - bounds.X) / bounds.Width, (tip.Y - bounds.Y) / bounds.Height);
		spec.CloudIntensity = RevisionCloudGeometry.Intensity(intensity);
		if (style.Stroke != spec.EffectiveCalloutStrokeColor)
			spec.CalloutCloudStrokeColor = style.Stroke;
		if (Math.Abs(style.Width - spec.Thickness) > .001)
			spec.CalloutCloudStrokeWidth = style.Width;
		var cloudShape = AnnotationCalloutGeometry.CloudShape(spec);
		spec.ImportedCloudOutline = BluebeamShapeInterop.ReadCloudOutline(cloud, cloudShape.Pts,
			pageHeight, spec.CloudIntensity.Value, cloudShape.Thickness);
		spec.Locked |= (PdfiumNative.FPDFAnnot_GetFlags(cloud) & (AnnotPdfWriter.ANNOT_LOCKED | AnnotPdfWriter.ANNOT_LOCKEDCONTENTS)) != 0;
		return spec.ImportedCloudOutline != null;
	}

	private static bool TryLeaderStroke(nint annotation, out uint color, out double width)
	{
		color = 0;
		width = 0;
		for (int index = 0, count = Math.Min(64, PdfiumNative.FPDFAnnot_GetObjectCount(annotation)); index < count; index++)
		{
			nint obj = PdfiumNative.FPDFAnnot_GetObject(annotation, index);
			if (obj != 0 && PdfiumNative.FPDFPageObj_GetType(obj) == PdfiumNative.FPDF_PAGEOBJ_PATH &&
				PdfiumNative.FPDFPath_GetDrawMode(obj, out _, out int stroke) != 0 && stroke != 0 &&
				PdfiumNative.FPDFPageObj_GetStrokeWidth(obj, out float lineWidth) != 0 && lineWidth is > 0 and <= 200 &&
				PdfiumNative.FPDFPageObj_GetStrokeColor(obj, out uint r, out uint g, out uint b, out uint a) != 0)
			{
				color = (a << 24) | (r << 16) | (g << 8) | b;
				width = lineWidth;
				return true;
			}
		}
		return false;
	}

	private static double ParseSize(string value) =>
		double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) && size is >= 4 and <= 288 ? size : 12;

	internal static bool TryReadUniformTypeface(string richText, (string Family, double Size) defaults,
		out (string Family, double Size) typeface, uint? defaultColor = null) =>
		TryReadUniformStyle(richText, defaults, out typeface, defaultColor, out _);

	internal static bool TryReadUniformStyle(string richText, (string Family, double Size) defaults,
		out (string Family, double Size) typeface, uint? defaultColor, out uint? visibleColor, uint? appearanceInk = null)
	{
		typeface = defaults;
		visibleColor = null;
		if (UnsupportedRichStyle().IsMatch(richText))
			return false;
		if (!RichSpan().IsMatch(richText))
			return true;

		// Revu can save a fallback typeface on the text runs while keeping an
		// older default style. Use the effective typeface of the visible text.
		try
		{
			using var input = new System.IO.StringReader(richText);
			using var reader = XmlReader.Create(input, new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
			});
			var document = XDocument.Load(reader);
			var inherited = new Dictionary<XElement, ((string Family, double Size) Face, uint? Color)>();
			(string Family, double Size)? uniform = null;
			foreach (var element in document.Descendants())
			{
				var (current, color) = element.Parent is { } parent ? inherited[parent] : (defaults, defaultColor);
				// The body can retain an old colour. Only visible runs must agree,
				// including text directly inside a paragraph and nested spans.
				string style = (string?)element.Attribute("style") ?? "";
				if (defaultColor.HasValue && CssColor(style) is uint overrideColor)
					color = overrideColor;
				if (element.Name.LocalName.Equals("span", StringComparison.OrdinalIgnoreCase) &&
					!ReadSpanTypeface(element, ref current, color))
					return false;
				inherited.Add(element, (current, color));
				if (!element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
					continue;
				if (uniform is { } first && (!first.Family.Equals(current.Family, StringComparison.OrdinalIgnoreCase) ||
					Math.Abs(first.Size - current.Size) >= .001))
					return false;
				if (uniform.HasValue && visibleColor != color) return false;
				uniform = current;
				visibleColor = color;
			}
			// A stale /DS is safe to supersede when /DA corroborates the visible ink.
			if (visibleColor.HasValue && visibleColor != defaultColor && visibleColor != appearanceInk) return false;
			typeface = uniform ?? defaults;
			return true;
		}
		catch (XmlException)
		{
			return false;
		}
	}

	private static bool ReadSpanTypeface(XElement span, ref (string Family, double Size) typeface, uint? defaultColor)
	{
		if (span.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && attribute.Name != "style"))
			return false;
		string style = (string?)span.Attribute("style") ?? "";
		foreach (string rule in style.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			int split = rule.IndexOf(':');
			if (split < 1)
				return false;
			string property = rule[..split].Trim().ToLowerInvariant();
			string value = rule[(split + 1)..].Trim(' ', '\'', '"');
			switch (property)
			{
				case "color" when defaultColor.HasValue && CssColor(rule) == defaultColor:
				case "line-height" when value.EndsWith("pt", StringComparison.OrdinalIgnoreCase) &&
					double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double lineHeight) &&
					lineHeight is > 0 and <= 576:
					break;
				case "font-family" when value.Length is > 0 and <= 128 && !value.Contains(','):
					typeface.Family = value;
					break;
				case "font-size" when value.EndsWith("pt", StringComparison.OrdinalIgnoreCase) &&
					double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double size) &&
					size is >= 4 and <= 288:
					typeface.Size = size;
					break;
				default:
					return false;
			}
		}
		return true;
	}

	private static uint? CssColor(string css) =>
		uint.TryParse(CssTextColor().Match(css).Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint color)
			? 0xFF000000 | color : null;

	private static uint? PdfColor(string appearance)
	{
		var color = PdfTextColor().Match(appearance);
		var values = new byte[3];
		for (int i = 0; i < values.Length; i++)
		{
			if (!double.TryParse(color.Groups[i + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
				value is < 0 or > 1)
				return null;
			values[i] = (byte)Math.Round(255 * value);
		}
		return PdfContentOps.Pack(values[0], values[1], values[2]);
	}

	[GeneratedRegex(@"(?:^|;)\s*font\s*:\s*([^;]+?)\s+([0-9.]+)pt\b", RegexOptions.IgnoreCase)]
	private static partial Regex CssFont();
	[GeneratedRegex(@"(?:^|;)\s*line-height\s*:\s*([0-9.]+)pt\b", RegexOptions.IgnoreCase)]
	private static partial Regex CssLineHeight();
	[GeneratedRegex(@"/[^\s]+\s+([0-9.]+)\s+Tf\b")]
	private static partial Regex PdfFontSize();
	[GeneratedRegex(@"(?:^|;)\s*color\s*:\s*#([0-9a-f]{6})\b", RegexOptions.IgnoreCase)]
	private static partial Regex CssTextColor();
	[GeneratedRegex(@"([0-9.]+)\s+([0-9.]+)\s+([0-9.]+)\s+rg\b")]
	private static partial Regex PdfTextColor();
	[GeneratedRegex(@"(?:^|;)\s*text-align\s*:\s*(left|center|right)\b", RegexOptions.IgnoreCase)]
	private static partial Regex CssHorizontal();
	[GeneratedRegex(@"(?:^|;)\s*text-valign\s*:\s*(top|middle|bottom)\b", RegexOptions.IgnoreCase)]
	private static partial Regex CssVertical();
	[GeneratedRegex(@"\b(?:font-weight|font-style|font-variant|text-decoration|letter-spacing)\s*:|<(?:strong|em)\b", RegexOptions.IgnoreCase)]
	private static partial Regex UnsupportedRichStyle();
	[GeneratedRegex(@"<(?:[\w.-]+:)?span\b", RegexOptions.IgnoreCase)]
	private static partial Regex RichSpan();
}
