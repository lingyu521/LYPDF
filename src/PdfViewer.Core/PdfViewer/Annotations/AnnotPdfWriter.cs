using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PdfViewer.Annotations;

public static partial class AnnotPdfWriter
{
	public const int ANNOT_INVISIBLE = 1;

	public const int ANNOT_HIDDEN = 2;

	public const int ANNOT_PRINT = 4;

	public const int ANNOT_NOZOOM = 8;

	public const int ANNOT_NOROTATE = 16;

	public const int ANNOT_NOVIEW = 32;

	public const int ANNOT_READONLY = 64;

	public const int ANNOT_LOCKED = 128;

	public const int ANNOT_TOGGLENOVIEW = 256;

	public const int ANNOT_LOCKEDCONTENTS = 512;

	public static void WriteAnnotation(nint page, AnnotSpec a, double pageW, double pageH, int pageRotate = 0, nint doc = 0,
		bool combineCloudAppearance = false)
	{
		if (a.PageMeasurementScale == null && SubtypeOf(a.Type) < 0)
			return;
		int end = PdfiumNative.FPDFPage_GetAnnotCount(page);
		AppendAnnotation(page, a, pageW, pageH, pageRotate, doc, combineCloudAppearance: combineCloudAppearance);
		var matches = new List<int>();
		bool syncClouds = a.Callout == AnnotationCallout.Cloud && !combineCloudAppearance;
		for (int index = 0; index < end; index++)
		{
			nint handle = PdfiumNative.FPDFPage_GetAnnot(page, index);
			if (handle == IntPtr.Zero)
				continue;
			try
			{
				if (AnnotPdfReader.StringValue(handle, "NM") != a.Id)
					continue;
				syncClouds |= AnnotPdfReader.HasCloudPart(handle);
				PdfLayers.CopyAnnotationMembership(page, index, end);
				matches.Add(index);
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(handle); }
		}
		for (int index = matches.Count - 1; index >= 0; index--)
			if (PdfiumNative.FPDFPage_RemoveAnnot(page, matches[index]) == 0)
				throw new InvalidOperationException("Cannot replace annotation " + a.Id);
		if (syncClouds)
			SyncCloudParts(page);
	}

	// A temporary page is immediately flattened into a Form XObject. Storing PV_Spec here
	// would duplicate each raster and glyph outline as JSON in unreachable PDF objects.
	public static void WriteFlattenAppearance(nint page, AnnotSpec spec, double width, double height, int rotation, nint doc) =>
		AppendAnnotation(page, spec, width, height, rotation, doc, combineCloudAppearance: true, appearanceOnly: true);

	internal static void AppendAnnotation(nint page, AnnotSpec a, double pageW, double pageH, int pageRotate, nint doc,
		AnnotationAssetStorage.WriteSession? assets = null, bool combineCloudAppearance = false, bool appearanceOnly = false,
		bool replaceBlendMode = false)
	{
		using (InvariantCultureScope.Enter())
		{
			int num = a.PageMeasurementScale != null ? PdfiumNative.FPDF_ANNOT_TEXT : SubtypeOf(a.Type);
			if (a.PageMeasurementScale == null && a.Type == "line")
			{
				if (a.Measurement != null)
					num = PdfiumNative.FPDF_ANNOT_INK;
				else if (a.LineStyle == LineStyles.Wavy)
					num = PdfiumNative.FPDF_ANNOT_POLYLINE;
			}
			if (num < 0)
			{
				throw new IOException("Unsupported editable annotation type: " + a.Type);
			}
			nint num3 = PdfiumNative.FPDFPage_CreateAnnot(page, num);
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("Cannot create an editable annotation.");
			}
			try
			{
				var packed = assets?.Write(num3, a);
				if (!appearanceOnly && packed == null)
					WriteExtDict(num3, a);
				else
					WriteIdentity(num3, a);
				if (a.PageMeasurementScale != null)
				{
					PdfiumNative.FS_RECTF rect = new PdfiumNative.FS_RECTF
					{
						left = 0f,
						bottom = 0f,
						right = 1f,
						top = 1f
					};
					PdfiumNative.FPDFAnnot_SetRect(num3, ref rect);
				}
				else if (a.Measurement != null)
				{
					WriteMeasurement(page, num3, a, pageW, pageH, pageRotate, doc);
				}
				else if (RevisionCloudGeometry.IsCloud(a))
				{
					WriteRevisionCloud(num3, a, pageW, pageH, pageRotate);
				}
				else
				{
					switch (a.Type)
					{
					case "rect":
					case "ellipse":
						WriteShape(num3, a, pageW, pageH, pageRotate, doc);
						break;
					case "line":
						WriteLine(num3, a, pageW, pageH, pageRotate);
						break;
					case "arc":
						WriteArc(num3, a, pageW, pageH, pageRotate);
						break;
					case "pen":
						WriteInk(num3, a, pageW, pageH, pageRotate);
						break;
					case "polyline":
						WritePolyline(num3, a, pageW, pageH, pageRotate, closed: false, doc);
						break;
					case "polygon":
						WritePolyline(num3, a, pageW, pageH, pageRotate, closed: true, doc);
						break;
					case "text":
						WriteFreeText(page, num3, a, pageW, pageH, pageRotate, combineCloudAppearance);
						break;
					case "reply":
					{
						PdfPoint pdfPoint = a.Pts.FirstOrDefault();
						PdfiumNative.FS_RECTF rect2 = new PdfiumNative.FS_RECTF
						{
							left = (float)pdfPoint.X,
							right = (float)pdfPoint.X + 16f,
							top = (float)(pageH - pdfPoint.Y),
							bottom = (float)(pageH - pdfPoint.Y - 16.0)
						};
						PdfiumNative.FPDFAnnot_SetRect(num3, ref rect2);
						PdfiumNative.FPDFAnnot_SetStringValue(num3, "Contents", a.Text ?? "");
						break;
					}
					case "highlight":
					case "squiggly":
					case "strikeout":
					case "underline":
						WriteOrientedTextMarkup(num3, a, pageW, pageH, pageRotate);
						break;
					case "stamp":
						if (a.VectorPdf != null)
						{
							WriteVectorMediaStamp(num3, a, pageW, pageH, pageRotate, doc, assets, packed?.VectorHash);
						}
						else if (a.RasterBgra != null)
						{
							WriteRasterStamp(num3, a, pageW, pageH, pageRotate, doc, assets, packed?.RasterHash);
						}
						else
						{
							WriteVectorStamp(num3, a, pageW, pageH, pageRotate);
						}
						break;
					case "snapshot":
						if (a.VectorPdf != null)
						{
							WriteVectorMediaStamp(num3, a, pageW, pageH, pageRotate, doc, assets, packed?.VectorHash);
						}
						else
						{
							WriteRasterStamp(num3, a, pageW, pageH, pageRotate, doc, assets, packed?.RasterHash);
						}
						break;
					}
				}
				WriteIsoCommonKeys(num3, a);
				if (a.PageMeasurementScale != null)
				{
					PdfiumNative.FPDFAnnot_SetFlags(num3, 98);
				}
				if (a.Type != "text")
				{
					SetColor(num3, (a.Type == "highlight") ? a.FillColor : a.Color, 0);
				}
				WriteSharedShapeStyle(num3, a);
				BluebeamHatchInterop.Write(num3, a);
				// CommitReplacement retains the original /BM on solid fills. Override it
				// before hashing the new AP or Revu will restore Multiply on its next edit.
				if (replaceBlendMode && a.Type is ("rect" or "ellipse" or "polygon" or "arc") &&
					(!a.IsFillHighlight || !a.HasFillContent) && PdfiumNative.FPDFAnnot_SetBlendMode(num3, "Normal") == 0)
					throw new IOException("Cannot reset the PDF fill blend mode.");
				if (!appearanceOnly) AnnotationAppearanceInterop.RecordAppearance(num3, a);
				if (packed != null)
					assets!.Complete(num3, packed);
			}
			finally
			{
				PdfiumNative.FPDFPage_CloseAnnot(num3);
			}
		}
	}

	public static int SubtypeOf(string type)
	{
		return type switch
		{
			"rect" => 5, 
			"ellipse" => 6, 
			"line" => PdfiumNative.FPDF_ANNOT_LINE,
			"arc" => PdfiumNative.FPDF_ANNOT_CIRCLE,
			"pen" => 15, 
			"polyline" => 8, 
			"polygon" => 7, 
			"text" => 3, 
			"reply" => 1, 
			"highlight" => 9, 
			"underline" => 10, 
			"squiggly" => 11, 
			"strikeout" => 12, 
			"stamp" => 13, 
			"snapshot" => 13, 
			_ => -1, 
		};
	}

	private static void WriteExtDict(nint an, AnnotSpec a)
	{
		if (PdfiumNative.FPDFAnnot_SetStringValue(an, "PV_Spec", JsonSerializer.Serialize(a, AnnotPdfReader.JsonOptions)) == 0)
			throw new IOException("Cannot write editable annotation metadata.");
		Dictionary<string, object> dictionary = new Dictionary<string, object>
		{
			["Id"] = a.Id,
			["Type"] = a.Type,
			["FillStyle"] = (int)a.FillStyle,
			["LineStyle"] = (int)a.LineStyle,
			["Arrow"] = (int)a.Arrow,
			["ArrowTail"] = (int)a.ArrowTail,
			["Note"] = a.Note ?? "",
			["Author"] = a.Author ?? "",
			["Created"] = a.Created.Ticks,
			["FillOpacity"] = a.FillOpacity,
			["FontSize"] = a.FontSize,
			["Thickness"] = a.Thickness,
			["ColorArgb"] = (int)a.Color,
			["FillColorArgb"] = (int)a.FillColor,
			["HatchColorArgb"] = (int)a.HatchColor,
			["IsFillHighlight"] = a.IsFillHighlight,
			["Locked"] = a.Locked,
			["FillScale"] = a.EffectiveFillScale,
			["FillLineWidth"] = a.FillLineWidth,
			["FillDotSize"] = a.FillDotSize,
			["Rotation"] = a.Rotation,
			["IsVectorStamp"] = a.Type == "stamp",
			["StampLabel"] = a.StampLabel ?? "",
			["VectorSourcePage"] = -1,
			["VectorSourcePts"] = Array.Empty<object>(),
			["ExternalPdfPath"] = "",
			["ParentId"] = a.ParentId ?? "",
			["GroupId"] = a.GroupId ?? "",
			["Pts"] = a.Pts.Select((PdfPoint p) => new { p.X, p.Y }).ToArray()
		};
		if (a.ExternalPattern != null)
		{
			dictionary["ExternalPattern"] = a.ExternalPattern;
		}
		if (a.Type == "text")
		{
			uint? textFrameColor = a.TextFrameColor;
			if (textFrameColor.HasValue)
			{
				uint valueOrDefault = textFrameColor.GetValueOrDefault();
				dictionary["TextFrameColor"] = valueOrDefault;
			}
			dictionary["TextFrame"] = a.TextFrame;
			dictionary["TextVerticalAlignment"] = a.TextVerticalAlignment;
			dictionary["TextBoxMinHeight"] = a.TextBoxMinHeight;
			if (a.TextBoxMinWidth > 0)
				dictionary["TextBoxMinWidth"] = a.TextBoxMinWidth;
			if (a.TextContentWidth is double naturalWidth && a.TextContentHeight is double naturalHeight)
			{
				dictionary["TextContentWidth"] = naturalWidth;
				dictionary["TextContentHeight"] = naturalHeight;
			}
		}
		PdfiumNative.FPDFAnnot_SetStringValue(an, "PV_Ext", JsonSerializer.Serialize(dictionary));
		WriteIdentity(an, a);
		WriteIsoCommonKeys(an, a);
	}

	private static void WriteIdentity(nint an, AnnotSpec a)
	{
		if (PdfiumNative.FPDFAnnot_SetStringValue(an, "NM", a.Id) == 0)
			throw new IOException("Cannot write editable annotation identity.");
		if (a.PageMeasurementScale == null && !string.IsNullOrEmpty(a.Author) &&
			PdfiumNative.FPDFAnnot_SetStringValue(an, "T", a.Author) == 0)
			throw new IOException("Cannot write the PDF annotation author.");
		// FreeText, measurements and replies supply their own standard contents below.
		string? contents = a.IssueDescription ?? a.Note;
		if ((!string.IsNullOrEmpty(contents) || a.IssueDescription != null) &&
			a.Type is not ("text" or "reply") && a.Measurement == null && a.PageMeasurementScale == null &&
			PdfiumNative.FPDFAnnot_SetStringValue(an, "Contents", contents ?? "") == 0)
			throw new IOException("Cannot write the PDF annotation description.");
		string subject = a.Subject ?? AnnotationAppearanceInterop.DefaultSubject(a);
		if (a.PageMeasurementScale == null && PdfiumNative.FPDFAnnot_SetStringValue(an, "Subj", subject) == 0)
			throw new IOException("Cannot write the PDF annotation subject.");
	}

	private static void WriteSharedShapeStyle(nint annotation, AnnotSpec spec)
	{
		if (spec.Measurement != null || spec.PageMeasurementScale != null ||
			spec.Type is not ("rect" or "ellipse" or "polygon" or "polyline" or "line" or "arc") ||
			spec.LineStyle == LineStyles.RevisionCloud || (spec.LineStyle == LineStyles.Wavy && spec.Type is not ("line" or "polyline")) ||
			!double.IsFinite(spec.Thickness) || spec.Thickness < 0)
			return;

		float[] dashes = spec.ImportedPolylineStroke?.ActiveDashes(spec.LineStyle) ??
			PdfContentOps.DashLengths(spec.LineStyle).ToArray();
		float fillOpacity = spec.Type is "rect" or "ellipse" or "polygon" or "arc" && spec.HasFillContent &&
			spec.ExternalPattern == null && spec.FillStyle is FillStyles.None or FillStyles.Solid
				? (float)(Math.Clamp(spec.FillOpacity, 0.0, 1.0) * PdfContentOps.A(spec.FillColor) / 255.0) : -1.0f;
		if (PdfiumNative.FPDFAnnot_SetLypdfMarkupBorder(annotation, (float)spec.Thickness, dashes,
			(nuint)dashes.Length, fillOpacity) == 0)
			throw new IOException("Cannot write the shared PDF annotation style.");
		if (fillOpacity >= 0 && spec.IsFillHighlight && PdfiumNative.FPDFAnnot_SetBlendMode(annotation, "Multiply") == 0)
			throw new IOException("Cannot write the shared PDF fill blend mode.");
	}

	private static void WriteIsoCommonKeys(nint an, AnnotSpec a)
	{
		int num = ((a.Type == "reply") ? 32 : 4);
		if (a.Locked)
		{
			num |= 0x280;
		}
		PdfiumNative.FPDFAnnot_SetFlags(an, num);
		string value = PdfDate(a.Created);
		PdfiumNative.FPDFAnnot_SetStringValue(an, "CreationDate", value);
		PdfiumNative.FPDFAnnot_SetStringValue(an, "M", value);
		if (!string.IsNullOrEmpty(a.ParentId))
		{
			PdfiumNative.FPDFAnnot_SetStringValue(an, "PV_ParentId", a.ParentId);
		}
	}

	// Resolve stable IDs only after every replacement, deletion and page reorder.
	// Extra document annotations (popups, replies, clouds) also occupy page slots.
	public static void LinkDraftGroups(nint page, IReadOnlyList<AnnotSpec> items)
	{
		if (!items.Any(a => a.Draft != null && !string.IsNullOrWhiteSpace(a.GroupId))) return;
		var groups = items.Where(a => !string.IsNullOrWhiteSpace(a.GroupId))
			.GroupBy(a => a.GroupId, StringComparer.Ordinal)
			.Where(g => g.All(a => a.Draft != null && a.ParentId == null) && g.Count() is >= 2 and <= 32)
			.Select(g => g.OrderBy(a => a.Draft!.Index).ToArray())
			.Where(g => DraftingSymbols.Read(g) != null).ToArray();
		if (groups.Length == 0) return;
		var slots = groups.SelectMany(g => g).ToDictionary(a => a.Id, _ => -1, StringComparer.Ordinal);
		int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
		for (int i = 0; i < count; i++)
		{
			nint mark = PdfiumNative.FPDFPage_GetAnnot(page, i);
			if (mark == 0) continue;
			try
			{
				string id = AnnotPdfReader.StringValue(mark, "NM", 512);
				if (!slots.TryGetValue(id, out int index)) continue;
				if (index != -1 || !AnnotPdfReader.HasOwnedMetadata(mark))
					throw new IOException("Ambiguous drafting symbol member.");
				slots[id] = i;
			}
			finally { PdfiumNative.FPDFPage_CloseAnnot(mark); }
		}
		foreach (var group in groups)
		{
			var indices = group.Select(a => slots[a.Id]).ToArray();
			if (indices.Contains(-1) || PdfiumNative.FPDFPage_SetLypdfDraftGroup(page, indices, (nuint)indices.Length) == 0)
				throw new IOException("Cannot link all members of a drafting symbol.");
		}
	}

	public static void LinkReplies(nint page)
	{
		if (PdfiumNative.FPDFAnnot_LinkReplies(page) == 0)
		{
			throw new IOException("Invalid annotation reply relationships; the document was not saved.");
		}
	}

	public static void SyncCloudParts(nint page)
	{
		if (PdfiumNative.FPDFPage_SyncLypdfCloudParts(page) == 0)
			throw new IOException("Cannot preserve a linked cloud callout.");
	}

	public static string PdfDate(DateTime dt)
	{
		string text = dt.ToString("'D:'yyyyMMddHHmmss", CultureInfo.InvariantCulture);
		int num = (int)Math.Round((dt - dt.ToUniversalTime()).TotalMinutes);
		if (num == 0)
		{
			return text;
		}
		string text2 = ((num < 0) ? "-" : "+");
		int num2 = Math.Abs(num);
		CultureInfo invariantCulture2 = CultureInfo.InvariantCulture;
		return string.Format((IFormatProvider?)invariantCulture2, "{0}{1}{2:D2}'{3:D2}'", (ReadOnlySpan<object?>)[text, text2, num2 / 60, num2 % 60]);
	}

	private static void WriteShape(nint an, AnnotSpec a, double pw, double ph, int rotation, nint doc)
	{
		if (a.Pts.Count < 2)
		{
			return;
		}
		PdfiumNative.FS_RECTF rect = PdfContentOps.PtsToPdfRect(a.Pts[0], a.Pts[1], pw, ph, rotation);
		PdfiumNative.FPDFAnnot_SetRect(an, ref rect);
		float left = rect.left;
		float right = rect.right;
		float bottom = rect.bottom;
		float top = rect.top;
		PdfiumNative.FS_RECTF rect2 = StrokeBounds(a, pw, ph, rotation);
		PdfiumNative.FPDFAnnot_SetRect(an, ref rect2);
		if (PdfiumNative.FPDFAnnot_SetLypdfShapeInset(an, Math.Max(0, rect.left - rect2.left),
			Math.Max(0, rect2.top - rect.top), Math.Max(0, rect2.right - rect.right),
			Math.Max(0, rect.bottom - rect2.bottom)) == 0)
			throw new IOException("Cannot write the PDF shape bounds.");
		SetColor(an, a.Color, 0);
		PdfiumNative.FPDFAnnot_SetBorder(an, 0f, 0f, (float)a.Thickness);
		bool flag = PdfContentOps.A(a.FillColor) > 0;
		bool flag2 = a.FillStyle != FillStyles.None;
		bool flag3 = (flag | flag2) || a.ExternalPattern != null;
		if (flag)
		{
			SetColor(an, a.FillColor, 1);
		}
		bool flag4 = a.Type == "ellipse";
		if (flag3 && WriteVectorPatternAppearance(an, doc, a, pw, ph, rotation))
		{
			return;
		}
		if (a.IsFillHighlight & flag3)
		{
			if (a.ExternalPattern == null && (a.FillStyle == FillStyles.Solid || a.FillStyle == FillStyles.None))
			{
				WriteShapeHighlightSolid(an, a, left, bottom, right, top, flag4);
			}
			else
			{
				WriteShapeHighlightPattern(an, doc, a, pw, ph, rotation, left, bottom, right, top, flag4);
			}
			return;
		}
		string text = (flag4 ? PdfContentOps.EllipsePath(left, bottom, right, top) : $"{PdfContentOps.F(left)} {PdfContentOps.F(bottom)} {PdfContentOps.F(right - left)} {PdfContentOps.F(top - bottom)} re");
		StringBuilder stringBuilder = new StringBuilder();
		if (flag3)
		{
			stringBuilder.Append("q ");
			bool flag5 = a.ExternalPattern == null;
			if (flag5)
			{
				FillStyles fillStyle = a.FillStyle;
				bool flag6 = (uint)fillStyle <= 1u;
				flag5 = flag6;
			}
			if (flag5)
			{
				float num = (float)Math.Max(0.0, Math.Min(1.0, a.FillOpacity * ((double)(int)PdfContentOps.A(a.FillColor) / 255.0)));
				stringBuilder.Append(FormattableString.Invariant($"{num:F2} ca {PdfContentOps.Rgb(a.FillColor)} rg {text} f "));
			}
			else
			{
				stringBuilder.Append(FormattableString.Invariant($"{text} W n "));
				stringBuilder.Append(PatternOps(a, left, bottom, right, top, rotation));
			}
			stringBuilder.Append("Q ");
		}
		stringBuilder.Append("q ");
		stringBuilder.Append(FormattableString.Invariant($"{PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w 0 J 0 j "));
		string text2 = PdfContentOps.DashOp(a.LineStyle);
		if (text2 != "")
		{
			stringBuilder.Append(text2 + " ");
		}
		if (a.LineStyle == LineStyles.Wavy)
		{
			double x0 = a.Pts.Min((PdfPoint p) => p.X);
			double y0 = a.Pts.Min((PdfPoint p) => p.Y);
			double width = a.Pts.Max((PdfPoint p) => p.X) - x0;
			double height = a.Pts.Max((PdfPoint p) => p.Y) - y0;
			List<PdfPoint> points = (flag4 ? (from i in Enumerable.Range(0, 96)
				select new PdfPoint(x0 + width / 2.0 + width / 2.0 * Math.Cos((double)i * Math.PI / 48.0), y0 + height / 2.0 + height / 2.0 * Math.Sin((double)i * Math.PI / 48.0))).ToList() : new List<PdfPoint>
			{
				new PdfPoint(x0, y0),
				new PdfPoint(x0 + width, y0),
				new PdfPoint(x0 + width, y0 + height),
				new PdfPoint(x0, y0 + height)
			});
			stringBuilder.Append(WavePdfPath(a, points, closed: true, pw, ph, rotation) + "S Q");
		}
		else
		{
			stringBuilder.Append(FormattableString.Invariant($"{text} S Q"));
		}
		SetAppearance(an, a, stringBuilder.ToString());
	}

	private static void WriteShapeHighlightSolid(nint an, AnnotSpec a, float l, float bl, float r, float bt, bool isEllipse)
	{
		PdfiumNative.FPDFAnnot_SetBlendMode(an, "Multiply");
		nint num = (isEllipse ? EllipseObj(l, bl, r, bt) : PdfiumNative.FPDFPageObj_CreateNewRect(l, bl, r - l, bt - bl));
		PdfiumNative.FPDFPageObj_SetFillColor(num, PdfContentOps.R(a.FillColor), PdfContentOps.G(a.FillColor), PdfContentOps.B(a.FillColor), (uint)(a.FillOpacity * (double)(int)PdfContentOps.A(a.FillColor)));
		PdfiumNative.FPDFPath_SetDrawMode(num, 1, stroke: false);
		PdfiumNative.FPDFPageObj_SetBlendMode(num, "Multiply");
		int num2 = PdfiumNative.FPDFAnnot_AppendObject(an, num);
		nint num3 = ShapeStrokeObject(a, l, bl, r, bt, isEllipse);
		PdfiumNative.FPDFPath_SetDrawMode(num3, 0, stroke: true);
		PdfiumNative.FPDFPageObj_SetStrokeColor(num3, PdfContentOps.R(a.Color), PdfContentOps.G(a.Color), PdfContentOps.B(a.Color), 255u);
		PdfiumNative.FPDFPageObj_SetStrokeWidth(num3, (float)Math.Max(0.5, a.Thickness));
		SetObjDash(num3, a.LineStyle);
		int num4 = PdfiumNative.FPDFAnnot_AppendObject(an, num3);
		if (num2 == 0 || num4 == 0)
		{
			if (num2 == 0)
			{
				PdfiumNative.FPDFPageObj_Destroy(num);
			}
			if (num4 == 0)
			{
				PdfiumNative.FPDFPageObj_Destroy(num3);
			}
			string text = (isEllipse ? PdfContentOps.EllipsePath(l, bl, r, bt) : $"{PdfContentOps.F(l)} {PdfContentOps.F(bl)} {PdfContentOps.F(r - l)} {PdfContentOps.F(bt - bl)} re");
			float num5 = (float)Math.Max(0.0, Math.Min(1.0, a.FillOpacity * ((double)(int)PdfContentOps.A(a.FillColor) / 255.0)));
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append(FormattableString.Invariant($"q {num5:F2} ca {PdfContentOps.Rgb(a.FillColor)} rg {text} f Q "));
			stringBuilder.Append(FormattableString.Invariant($"q {PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w 0 J 0 j "));
			string text2 = PdfContentOps.DashOp(a.LineStyle);
			if (text2 != "")
			{
				stringBuilder.Append(text2 + " ");
			}
			stringBuilder.Append(ShapeStrokePdfPath(a, l, bl, r, bt, isEllipse) + " S Q");
			PdfiumNative.FPDFAnnot_SetAP(an, 0, stringBuilder.ToString());
		}
	}

	private static void WriteShapeHighlightPattern(nint an, nint doc, AnnotSpec a, double pw, double ph, int rotation, float l, float bl, float r, float bt, bool isEllipse)
	{
		PdfiumNative.FPDFAnnot_SetBlendMode(an, "Multiply");
		if (a.ExternalPattern == null && HatchLibrary.IsSimplePattern(a.FillStyle.ToString()))
		{
			HatchPattern hatchPattern = a.EffectiveHatchPattern;
			if (hatchPattern != null)
			{
				string cell_ops = HatchPatternOps.RenderCellOps(hatchPattern, a.HatchColor, a.FillColor, a.EffectiveFillScale, a.FillLineWidth, a.FillDotSize);
				string text = (isEllipse ? PdfContentOps.EllipsePath(l, bl, r, bt) : $"{PdfContentOps.F(l)} {PdfContentOps.F(bl)} {PdfContentOps.F(r - l)} {PdfContentOps.F(bt - bl)} re");
				float fill_alpha = (float)Math.Max(0.0, Math.Min(1.0, a.FillOpacity));
				StringBuilder stringBuilder = new StringBuilder();
				stringBuilder.Append(FormattableString.Invariant($"q /GS1 gs /Pattern cs /P1 scn {text} f Q "));
				stringBuilder.Append(FormattableString.Invariant($"q {PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w 0 J 0 j "));
				string text2 = PdfContentOps.DashOp(a.LineStyle);
				if (text2 != "")
				{
					stringBuilder.Append(text2 + " ");
				}
				stringBuilder.Append(ShapeStrokePdfPath(a, l, bl, r, bt, isEllipse) + " S Q");
				float tile_w = (float)((double)hatchPattern.TileW * a.EffectiveFillScale);
				float tile_h = (float)((double)hatchPattern.TileH * a.EffectiveFillScale);
				if (PdfiumNative.FPDFAnnot_SetAPPattern(an, 0, stringBuilder.ToString(), cell_ops, tile_w, tile_h, "Multiply", fill_alpha, HatchLibrary.BluebeamPatternName(a.FillStyle.ToString()) ?? "", (float)(int)PdfContentOps.R(a.HatchColor) / 255f, (float)(int)PdfContentOps.G(a.HatchColor) / 255f, (float)(int)PdfContentOps.B(a.HatchColor) / 255f, (float)(int)PdfContentOps.R(a.Color) / 255f, (float)(int)PdfContentOps.G(a.Color) / 255f, (float)(int)PdfContentOps.B(a.Color) / 255f) != 0)
				{
					WriteIsoCommonKeys(an, a);
					return;
				}
			}
		}
		if (doc != IntPtr.Zero && (a.FillStyle != FillStyles.None || a.ExternalPattern != null))
		{
			PdfiumNative.FS_POINTF[] array = a.Pts.Select((PdfPoint p) => PdfContentOps.PtsToPdfPt(p, pw, ph, rotation)).Select(((float x, float y) p) =>
			{
				PdfiumNative.FS_POINTF result = default;
				(result.x, result.y) = p;
				return result;
			}).ToArray();
			double minX = array.Min((PdfiumNative.FS_POINTF p) => p.x);
			double minY = array.Min((PdfiumNative.FS_POINTF p) => p.y);
			double maxX = array.Max((PdfiumNative.FS_POINTF p) => p.x);
			double maxY = array.Max((PdfiumNative.FS_POINTF p) => p.y);
			int num = (rotation % 4 + 4) % 4;
			bool flag = ((num == 1 || num == 3));
			bool rot = flag;
			HatchPattern hatchPattern2 = a.EffectiveHatchPattern;
			string text3 = ((hatchPattern2 == null) ? "" : HatchPatternOps.RenderPatternOps(hatchPattern2, PdfContentOps.WithAlpha(a.HatchColor, Math.Min(1.0, a.FillOpacity + 0.15)), a.FillColor, a.EffectiveFillScale, a.FillLineWidth, a.FillDotSize, minX, minY, maxX, maxY, 0.0, 0.0, rot));
			nint num2 = ((text3.Length == 0) ? IntPtr.Zero : PdfiumNative.FPDFPageObj_NewPatternFill(doc, isEllipse ? 1 : 0, array, array.Length, text3, (float)Math.Max(0.0, Math.Min(1.0, a.FillOpacity))));
			int num3 = 0;
			if (num2 != IntPtr.Zero)
			{
				PdfiumNative.FPDFPageObj_SetBlendMode(num2, "Multiply");
				num3 = PdfiumNative.FPDFAnnot_AppendObject(an, num2);
			}
			nint num4 = ShapeStrokeObject(a, l, bl, r, bt, isEllipse);
			PdfiumNative.FPDFPath_SetDrawMode(num4, 0, stroke: true);
			PdfiumNative.FPDFPageObj_SetStrokeColor(num4, PdfContentOps.R(a.Color), PdfContentOps.G(a.Color), PdfContentOps.B(a.Color), 255u);
			PdfiumNative.FPDFPageObj_SetStrokeWidth(num4, (float)Math.Max(0.5, a.Thickness));
			SetObjDash(num4, a.LineStyle);
			int num5 = PdfiumNative.FPDFAnnot_AppendObject(an, num4);
			if (num3 != 0 && num5 != 0)
			{
				return;
			}
			if (num3 == 0 && num2 != IntPtr.Zero)
			{
				PdfiumNative.FPDFPageObj_Destroy(num2);
			}
			if (num5 == 0)
			{
				PdfiumNative.FPDFPageObj_Destroy(num4);
			}
		}
		string text4 = (isEllipse ? PdfContentOps.EllipsePath(l, bl, r, bt) : $"{PdfContentOps.F(l)} {PdfContentOps.F(bl)} {PdfContentOps.F(r - l)} {PdfContentOps.F(bt - bl)} re");
		StringBuilder stringBuilder2 = new StringBuilder();
		stringBuilder2.Append("q ").Append(FormattableString.Invariant($"{text4} W n ")).Append(PatternOps(a, l, bl, r, bt, rotation))
			.Append("Q ");
		stringBuilder2.Append("q ").Append(FormattableString.Invariant($"{PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w 0 J 0 j "));
		string text5 = PdfContentOps.DashOp(a.LineStyle);
		if (text5 != "")
		{
			stringBuilder2.Append(text5 + " ");
		}
		stringBuilder2.Append(FormattableString.Invariant($"{text4} S Q"));
		SetAppearance(an, a, stringBuilder2.ToString());
	}

	private static nint EllipseObj(float l, float b, float rr, float t)
	{
		float num = (l + rr) / 2f;
		float num2 = (b + t) / 2f;
		float num3 = (rr - l) / 2f;
		float num4 = (t - b) / 2f;
		nint num5 = PdfiumNative.FPDFPageObj_CreateNewPath(num + num3, num2);
		PdfiumNative.FPDFPath_BezierTo(num5, num + num3, num2 + 0.5522848f * num4, num + 0.5522848f * num3, num2 + num4, num, num2 + num4);
		PdfiumNative.FPDFPath_BezierTo(num5, num - 0.5522848f * num3, num2 + num4, num - num3, num2 + 0.5522848f * num4, num - num3, num2);
		PdfiumNative.FPDFPath_BezierTo(num5, num - num3, num2 - 0.5522848f * num4, num - 0.5522848f * num3, num2 - num4, num, num2 - num4);
		PdfiumNative.FPDFPath_BezierTo(num5, num + 0.5522848f * num3, num2 - num4, num + num3, num2 - 0.5522848f * num4, num + num3, num2);
		PdfiumNative.FPDFPath_Close(num5);
		return num5;
	}

	private static void SetObjDash(nint obj, LineStyles ls)
	{
		float[] array = PdfContentOps.DashLengths(ls).ToArray();
		if (array.Length != 0)
			PdfiumNative.FPDFPageObj_SetDashArray(obj, array, (nuint)array.Length, 0f);
	}

	private static string PatternOps(AnnotSpec a, float l, float b, float r, float t, int rotation)
	{
		HatchPattern hatchPattern = a.EffectiveHatchPattern;
		if (hatchPattern == null)
		{
			return "";
		}
		uint fc = PdfContentOps.WithAlpha(a.HatchColor, Math.Min(1.0, a.FillOpacity + 0.15));
		int num = (rotation % 4 + 4) % 4;
		bool flag = ((num == 1 || num == 3));
		bool rot = flag;
		return HatchPatternOps.RenderPatternOps(hatchPattern, fc, a.FillColor, a.EffectiveFillScale, a.FillLineWidth, a.FillDotSize, l, b, r, t, 0.0, 0.0, rot);
	}

	private static void WriteLine(nint an, AnnotSpec a, double pw, double ph, int rotation)
	{
		if (a.Pts.Count < 2)
			return;

		var start = ToPdfPoint(a.Pts[0]);
		var end = ToPdfPoint(a.Pts[1]);
		var rect = StrokeBounds(a, pw, ph, rotation);
		if (PdfiumNative.FPDFAnnot_SetRect(an, ref rect) == 0)
			throw new IOException("Cannot write the PDF line annotation bounds.");
		SetColor(an, a.Color, 0);
		WriteLineEndings(an, a, in start, in end);
		if (a.LineStyle == LineStyles.TextLine)
		{
			WriteTextLineAppearance(an, a, pw, ph, rotation);
			return;
		}

		string path;
		if (a.LineStyle == LineStyles.Wavy)
		{
			// Peers can move the wave using the same vector path as its appearance.
			var wave = AnnotationStrokeGeometry.WaveWithEndings(a, [a.Pts[0], a.Pts[1]], closed: false);
			var vertices = wave.Count >= 2 ? wave.Select(ToPdfPoint).ToArray() : [start, end];
			if (PdfiumNative.FPDFAnnot_SetVertices(an, vertices, (ulong)vertices.Length) == 0)
				throw new IOException("Cannot write the PDF wave annotation vertices.");
			path = AnnotationStrokeGeometry.PdfPath(vertices.Select(p => new PdfPoint(p.x, p.y)).ToArray(), closed: false);
		}
		else
		{
			path = $"{PdfContentOps.F(start.x)} {PdfContentOps.F(start.y)} m {PdfContentOps.F(end.x)} {PdfContentOps.F(end.y)} l ";
		}
		int cap = a.UseFlatLineCaps ? 0 : 1;
		var appearance = FormattableString.Invariant($"q {PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w {cap} J 1 j {PdfContentOps.DashOp(a)} {path}S Q");
		if (a.Arrow != ArrowStyles.None || a.ArrowTail != ArrowStyles.None)
			appearance += ArrowPdfPath(a, pw, ph, rotation);
		SetAppearance(an, a, appearance);

		PdfiumNative.FS_POINTF ToPdfPoint(PdfPoint point)
		{
			var (x, y) = PdfContentOps.PtsToPdfPt(point, pw, ph, rotation);
			return new() { x = x, y = y };
		}
	}

	private static void WriteLineEndings(nint annotation, AnnotSpec spec, in PdfiumNative.FS_POINTF start,
		in PdfiumNative.FS_POINTF end)
	{
		var shared = spec.ImportedPolylineStroke;
		var startEnding = shared?.ActiveEnding(spec.ArrowTail, start: true);
		var endEnding = shared?.ActiveEnding(spec.Arrow, start: false);
		uint startFill = startEnding == null ? (IsFilledEnding(spec.ArrowTail) ? spec.Color : 0) :
			shared!.ResolveFill(startEnding, spec.Color);
		uint endFill = endEnding == null ? (IsFilledEnding(spec.Arrow) ? spec.Color : 0) :
			shared!.ResolveFill(endEnding, spec.Color);
		uint fill = endFill != 0 ? endFill : startFill;
		if (fill != 0)
			SetColor(annotation, fill, 1, shared == null ? (byte)255 : PdfContentOps.A(spec.Color));
		if (PdfiumNative.FPDFAnnot_SetLypdfLineEnds(annotation, in start, in end,
			startEnding?.Name ?? LineEndingName(spec.ArrowTail, fill != 0),
			endEnding?.Name ?? LineEndingName(spec.Arrow, fill != 0),
			startEnding == null ? RevuArrowScale(spec.ArrowTail, spec.Thickness) : (float)startEnding.Scale,
			endEnding == null ? RevuArrowScale(spec.Arrow, spec.Thickness) : (float)endEnding.Scale) == 0)
			throw new IOException("Cannot write the PDF line annotation endpoints.");
	}

	private static bool IsFilledEnding(ArrowStyles style) => style is ArrowStyles.Full or ArrowStyles.Filled45 or
		ArrowStyles.Filled30 or ArrowStyles.FilledCircle;

	private static string LineEndingName(ArrowStyles style, bool filled) => style switch
	{
		ArrowStyles.Full or ArrowStyles.Filled45 or ArrowStyles.Filled30 => "ClosedArrow",
		ArrowStyles.Half => "OpenArrow",
		ArrowStyles.Hollow => filled ? "OpenArrow" : "ClosedArrow",
		ArrowStyles.FilledCircle or ArrowStyles.HollowCircle => "Circle",
		_ => "None"
	};

	private static float RevuArrowScale(ArrowStyles style, double thickness)
	{
		if (style is ArrowStyles.None or ArrowStyles.FilledCircle or ArrowStyles.HollowCircle ||
			thickness <= 0 || !double.IsFinite(thickness))
			return 0;
		// Revu 20 uses a 7.8 pt reference for the explicit ending scale.
		return (float)(AnnotationStrokeGeometry.ArrowLength(thickness) / 7.8);
	}

	private static void WriteInk(nint an, AnnotSpec a, double pw, double ph, int rotation)
	{
		if (a.Pts.Count >= 2)
		{
			float val = float.MaxValue;
			float val2 = float.MaxValue;
			float val3 = float.MinValue;
			float val4 = float.MinValue;
			float[] array = new float[a.Pts.Count * 2];
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append(FormattableString.Invariant($"q {PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F2} w 1 J 1 j "));
			for (int i = 0; i < a.Pts.Count; i++)
			{
				var (num, num2) = PdfContentOps.PtsToPdfPt(a.Pts[i], pw, ph, rotation);
				array[2 * i] = num;
				array[2 * i + 1] = num2;
				val = Math.Min(val, num);
				val3 = Math.Max(val3, num);
				val2 = Math.Min(val2, num2);
				val4 = Math.Max(val4, num2);
				stringBuilder.Append((i == 0) ? (PdfContentOps.F(num) + " " + PdfContentOps.F(num2) + " m ") : (PdfContentOps.F(num) + " " + PdfContentOps.F(num2) + " l "));
			}
			if (a.LineStyle == LineStyles.Wavy)
			{
				stringBuilder.Clear();
				stringBuilder.Append(FormattableString.Invariant($"q {PdfContentOps.Rgb(a.Color)} RG {a.Thickness:F4} w 1 J 1 j "));
				stringBuilder.Append(WavePdfPath(a, a.Pts, closed: false, pw, ph, rotation));
			}
			stringBuilder.Append("S Q");
			PdfiumNative.FS_RECTF rect = StrokeBounds(a, pw, ph, rotation);
			PdfiumNative.FPDFAnnot_SetRect(an, ref rect);
			SetColor(an, a.Color, 0);
			PdfiumNative.FPDFAnnot_SetBorder(an, 0f, 0f, (float)a.Thickness);
			PdfiumNative.FPDFAnnot_AddInkStroke(an, array, (nuint)a.Pts.Count);
			SetAppearance(an, a, stringBuilder.ToString());
		}
	}

	private static void WritePolyline(nint annotation, AnnotSpec spec, double width, double height, int rotation,
		bool closed, nint document, IReadOnlyList<PdfPoint[]>? labelContours = null)
	{
		if (spec.Pts.Count < 2)
			return;

		bool curved = spec.CurveSegments is { Count: > 0 };
		bool openWave = !curved && !closed && spec.LineStyle == LineStyles.Wavy;
		var pathPoints = openWave ? AnnotationStrokeGeometry.WaveWithEndings(spec, spec.Pts, false) : spec.Pts;
		var vertices = (pathPoints.Count >= 2 ? pathPoints : spec.Pts).Select(point =>
		{
			var (x, y) = PdfContentOps.PtsToPdfPt(point, width, height, rotation);
			return new PdfiumNative.FS_POINTF { x = x, y = y };
		}).ToArray();
		var bounds = StrokeBounds(spec, width, height, rotation, labelContours?.SelectMany(contour => contour));
		PdfiumNative.FPDFAnnot_SetRect(annotation, ref bounds);
		PdfiumNative.FPDFAnnot_SetBorder(annotation, 0f, 0f, (float)spec.Thickness);

		bool hasFill = closed && spec.HasFillContent;
		SetColor(annotation, spec.Color, 0, spec.ImportedPolylineStroke == null ? (byte)255 : PdfContentOps.A(spec.Color));
		if (hasFill && PdfContentOps.A(spec.FillColor) > 0)
			SetColor(annotation, PdfContentOps.Pack(PdfContentOps.R(spec.FillColor), PdfContentOps.G(spec.FillColor), PdfContentOps.B(spec.FillColor)), 1);
		if (PdfiumNative.FPDFAnnot_SetVertices(annotation, vertices, (ulong)vertices.Length) == 0)
			throw new IOException("Cannot write the PDF annotation vertices.");
		if (curved)
			BluebeamCurveInterop.Write(annotation, spec, vertices.Select(point => new PdfPoint(point.x, point.y)).ToArray(),
				point => ToPdfPoint(point, width, height, rotation));
		if (!closed)
			WriteLineEndings(annotation, spec, in vertices[0], in vertices[^1]);
		if (!closed && spec.LineStyle == LineStyles.TextLine)
		{
			WriteTextLineAppearance(annotation, spec, width, height, rotation);
			return;
		}

		if (hasFill && !curved && WriteVectorPatternAppearance(annotation, document, spec, width, height, rotation, labelContours: labelContours))
			return;

		var points = vertices.Select(point => new PdfPoint(point.x, point.y)).ToArray();
		string shape = curved ? CurvedVertexPdfPath(spec, point => ToPdfPoint(point, width, height, rotation))
			: AnnotationStrokeGeometry.PdfPath(points, closed);
		string outline = !curved && closed && spec.LineStyle == LineStyles.Wavy
			? WavePdfPath(spec, spec.Pts, true, width, height, rotation) : shape;
		string rgb = PdfContentOps.Rgb(spec.Color);
		string dash = PdfContentOps.DashOp(spec);
		string stroke = FormattableString.Invariant($"q {rgb} RG {spec.Thickness:F2} w 1 J 1 j {dash} {outline}S Q ");
		string label = labelContours is { Count: > 0 }
			? $"q {rgb} rg {string.Concat(labelContours.Select(contour => AnnotationStrokeGeometry.PdfPath(contour, closed: true)))}f Q "
			: "";

		bool patterned = hasFill && (spec.ExternalPattern != null || spec.FillStyle is not (FillStyles.None or FillStyles.Solid));
		if (patterned && spec.EffectiveHatchPattern is { } pattern)
		{
			string cell = HatchPatternOps.RenderCellOps(pattern, spec.HatchColor, spec.FillColor, spec.EffectiveFillScale,
				spec.FillLineWidth, spec.FillDotSize);
			string appearance = $"q /GS1 gs /Pattern cs /P1 scn {shape}f Q {stroke}{label}";
			if (PdfiumNative.FPDFAnnot_SetAPPattern(annotation, 0, appearance, cell,
				(float)(pattern.TileW * spec.EffectiveFillScale), (float)(pattern.TileH * spec.EffectiveFillScale),
				spec.IsFillHighlight ? "Multiply" : "Normal", (float)Math.Clamp(spec.FillOpacity, 0.0, 1.0), "",
				PdfContentOps.R(spec.HatchColor) / 255f, PdfContentOps.G(spec.HatchColor) / 255f, PdfContentOps.B(spec.HatchColor) / 255f,
				PdfContentOps.R(spec.Color) / 255f, PdfContentOps.G(spec.Color) / 255f, PdfContentOps.B(spec.Color) / 255f) != 0)
				return;
		}

		var ops = new StringBuilder();
		if (hasFill)
		{
			if (patterned)
			{
				ops.Append($"q {shape}W n ")
					.Append(PatternOps(spec, bounds.left, bounds.bottom, bounds.right, bounds.top, rotation))
					.Append("Q ");
			}
			else
			{
				double alpha = Math.Clamp(spec.FillOpacity, 0.0, 1.0) * PdfContentOps.A(spec.FillColor) / 255.0;
				ops.Append(FormattableString.Invariant($"q {alpha:F4} ca {PdfContentOps.Rgb(spec.FillColor)} rg {shape}f Q "));
			}
		}
		ops.Append(stroke);
		if (!closed)
			ops.Append(ArrowPdfPath(spec, width, height, rotation));
		ops.Append(label);
		if (spec.ImportedPolylineStroke != null)
			SetSharedStrokeAppearance(annotation, spec, ops.ToString());
		else
			SetAppearance(annotation, spec, ops.ToString());
	}

	private static void SetSharedStrokeAppearance(nint annotation, AnnotSpec spec, string operators)
	{
		byte alpha = PdfContentOps.A(spec.Color);
		if (alpha == 255)
		{
			SetAppearance(annotation, spec, operators);
			return;
		}
		if (PdfiumNative.FPDFAnnot_SetAPPattern(annotation, 0, "q /GS1 gs " + operators + " Q", "", 1, 1, "Normal",
			alpha / 255f, "", 0, 0, 0, PdfContentOps.R(spec.Color) / 255f,
			PdfContentOps.G(spec.Color) / 255f, PdfContentOps.B(spec.Color) / 255f) == 0)
			throw new IOException("Cannot write the shared annotation opacity.");
	}

	private static void SetAppearance(nint annot, AnnotSpec spec, string ops)
	{
		List<double> list = (from m in Regex.Matches(ops, "(?<![A-Za-z0-9])([0-9]+(?:\\.[0-9]+)?)\\s+ca\\b")
			select double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();
		if (list.Count == 1)
		{
			string ap_stream = Regex.Replace(ops, "(?<![A-Za-z0-9])([0-9]+(?:\\.[0-9]+)?)\\s+ca\\b", "/GS1 gs");
			bool multiply = spec.IsFillHighlight && spec.Type == "polygon";
			if (PdfiumNative.FPDFAnnot_SetAPPattern(annot, 0, ap_stream, "", 1f, 1f, multiply ? "Multiply" : "Normal", (float)list[0], "", (float)(int)PdfContentOps.R(spec.HatchColor) / 255f, (float)(int)PdfContentOps.G(spec.HatchColor) / 255f, (float)(int)PdfContentOps.B(spec.HatchColor) / 255f, (float)(int)PdfContentOps.R(spec.Color) / 255f, (float)(int)PdfContentOps.G(spec.Color) / 255f, (float)(int)PdfContentOps.B(spec.Color) / 255f) != 0)
			{
				return;
			}
		}
		if (PdfiumNative.FPDFAnnot_SetAP(annot, 0, ops) == 0)
		{
			throw new IOException("批注外观写入失败。");
		}
	}

	private static List<PdfPoint> ShapeWavePoints(AnnotSpec a, float l, float bl, float r, float bt, bool ellipse)
	{
		return (from p in AnnotationStrokeGeometry.Wave(ellipse ? (from i in Enumerable.Range(0, 96)
				select new PdfPoint((double)((l + r) / 2f) + (double)((r - l) / 2f) * Math.Cos((double)i * Math.PI / 48.0), (double)((0f - (bl + bt)) / 2f) + (double)((bt - bl) / 2f) * Math.Sin((double)i * Math.PI / 48.0))).ToList() : new List<PdfPoint>
			{
				new PdfPoint(l, 0f - bt),
				new PdfPoint(r, 0f - bt),
				new PdfPoint(r, 0f - bl),
				new PdfPoint(l, 0f - bl)
			}, closed: true, a.Thickness)
			select new PdfPoint(p.X, 0.0 - p.Y)).ToList();
	}

	private static string ShapeStrokePdfPath(AnnotSpec a, float l, float bl, float r, float bt, bool ellipse)
	{
		if (a.LineStyle != LineStyles.Wavy)
		{
			if (!ellipse)
			{
				return FormattableString.Invariant($"{l:F4} {bl:F4} {r - l:F4} {bt - bl:F4} re");
			}
			return PdfContentOps.EllipsePath(l, bl, r, bt);
		}
		return AnnotationStrokeGeometry.PdfPath(ShapeWavePoints(a, l, bl, r, bt, ellipse), closed: true);
	}

	private static nint ShapeStrokeObject(AnnotSpec a, float l, float bl, float r, float bt, bool ellipse)
	{
		if (a.LineStyle != LineStyles.Wavy)
		{
			if (!ellipse)
			{
				return PdfiumNative.FPDFPageObj_CreateNewRect(l, bl, r - l, bt - bl);
			}
			return EllipseObj(l, bl, r, bt);
		}
		List<PdfPoint> list = ShapeWavePoints(a, l, bl, r, bt, ellipse);
		nint num = PdfiumNative.FPDFPageObj_CreateNewPath((float)list[0].X, (float)list[0].Y);
		foreach (PdfPoint item in list.Skip(1))
		{
			PdfiumNative.FPDFPath_LineTo(num, (float)item.X, (float)item.Y);
		}
		PdfiumNative.FPDFPath_Close(num);
		return num;
	}

	private static string WavePdfPath(AnnotSpec spec, IReadOnlyList<PdfPoint> points, bool closed, double pw, double ph, int rotation)
	{
		return AnnotationStrokeGeometry.PdfPath(AnnotationStrokeGeometry.WaveWithEndings(spec, points, closed).Select((PdfPoint p) =>
		{
			(float, float) tuple = PdfContentOps.PtsToPdfPt(p, pw, ph, rotation);
			return new PdfPoint(tuple.Item1, tuple.Item2);
		}).ToList(), closed);
	}

	private static string ArrowPdfPath(AnnotSpec spec, double pw, double ph, int rotation)
	{
		var points = AnnotationCurveGeometry.Sample(spec);
		return Ending(points, spec.Arrow, false) + Ending(points.Reverse().ToList(), spec.ArrowTail, true);
		string Ending(IReadOnlyList<PdfPoint> line, ArrowStyles style, bool start)
		{
			var shared = spec.ImportedPolylineStroke;
			var ending = shared?.ActiveEnding(style, start);
			var points = ending?.Shape(line, spec.Thickness) ?? AnnotationStrokeGeometry.Arrow(line, style, spec.Thickness);
			List<PdfPoint> list = points.Select((PdfPoint p) =>
			{
				(float, float) tuple = PdfContentOps.PtsToPdfPt(p, pw, ph, rotation);
				return new PdfPoint(tuple.Item1, tuple.Item2);
			}).ToList();
			if (list.Count == 0)
			{
				return "";
			}
			bool open = ending?.Open == true;
			uint fill = ending == null ? spec.Color : shared!.ResolveFill(ending, spec.Color);
			string text = FormattableString.Invariant($" q {PdfContentOps.Rgb(spec.Color)} RG {PdfContentOps.Rgb(fill)} rg {Math.Max(0.5, spec.Thickness):F4} w ");
			string text2 = AnnotationStrokeGeometry.PdfPath(list, closed: !open);
			bool outline = open || style is ArrowStyles.Hollow or ArrowStyles.HollowCircle;
			return text + text2 + (outline ? "S Q " : "f Q ");
		}
	}

	private static PdfiumNative.FS_RECTF StrokeBounds(AnnotSpec spec, double pw, double ph, int rotation,
		IEnumerable<PdfPoint>? additionalPdfPoints = null)
	{
		var shared = spec.ImportedPolylineStroke;
		var points = AnnotationCurveGeometry.Sample(spec);
		var reversed = points.Reverse().ToList();
		var end = shared?.ActiveEnding(spec.Arrow, start: false)?.Shape(points, spec.Thickness)
			?? AnnotationStrokeGeometry.Arrow(points, spec.Arrow, spec.Thickness);
		var start = shared?.ActiveEnding(spec.ArrowTail, start: true)?.Shape(reversed, spec.Thickness)
			?? AnnotationStrokeGeometry.Arrow(reversed, spec.ArrowTail, spec.Thickness);
		List<(float, float)> source = (from p in spec.Pts.Concat(AnnotationCurveGeometry.BoundsPoints(spec)).Concat(end).Concat(start)
			select PdfContentOps.PtsToPdfPt(p, pw, ph, rotation)).ToList();
		if (additionalPdfPoints != null)
			source.AddRange(additionalPdfPoints.Select(p => ((float)p.X, (float)p.Y)));
		float num = (float)(spec.Thickness / 2.0 + ((spec.LineStyle == LineStyles.Wavy) ? Math.Max(2.0, spec.Thickness * 1.5) : 0.0));
		return PdfContentOps.BBox(source.Min(((float x, float y) p) => p.x) - num, source.Min(((float x, float y) p) => p.y) - num, source.Max(((float x, float y) p) => p.x) + num, source.Max(((float x, float y) p) => p.y) + num);
	}

	private static void WriteVectorStamp(nint an, AnnotSpec a, double pw, double ph, int rotation)
	{
		PdfRect stampBox = a.StampBox;
		if (stampBox.Width <= 0.0 || stampBox.Height <= 0.0)
		{
			return;
		}
		PdfiumNative.FS_RECTF rect = PdfContentOps.PtsToPdfRect(new PdfPoint(stampBox.X, stampBox.Y), new PdfPoint(stampBox.X + stampBox.Width, stampBox.Y + stampBox.Height), pw, ph, rotation);
		PdfiumNative.FPDFAnnot_SetRect(an, ref rect);
		if (a.StampFrameEllipse.HasValue)
		{
			if (PdfContentOps.A(a.StampFrameFill) > 0)
			{
				Append(Frame(), a.StampFrameFill, stroke: false);
			}
			if (PdfContentOps.A(a.StampFrameStroke) > 0)
			{
				Append(Frame(), a.StampFrameStroke, stroke: true, a.StampFrameWidth);
			}
		}
		List<List<PdfPoint>> list = a.StampOutline?.Where((List<PdfPoint> poly) => poly.Count >= 3).ToList();
		if (list == null || list.Count <= 0)
		{
			return;
		}
		(float, float) tuple = PdfContentOps.PtsToPdfPt(list[0][0], pw, ph, rotation);
		nint num = PdfiumNative.FPDFPageObj_CreateNewPath(tuple.Item1, tuple.Item2);
		if (num == IntPtr.Zero)
		{
			throw new IOException("图章文字路径创建失败。");
		}
		foreach (List<PdfPoint> item in list)
		{
			(float, float) tuple2 = PdfContentOps.PtsToPdfPt(item[0], pw, ph, rotation);
			PdfiumNative.FPDFPath_MoveTo(num, tuple2.Item1, tuple2.Item2);
			foreach (PdfPoint item2 in item.Skip(1))
			{
				(float, float) tuple3 = PdfContentOps.PtsToPdfPt(item2, pw, ph, rotation);
				PdfiumNative.FPDFPath_LineTo(num, tuple3.Item1, tuple3.Item2);
			}
			PdfiumNative.FPDFPath_Close(num);
		}
		Append(num, a.StampOutlineFill, stroke: false);
		void Append(nint obj, uint color, bool stroke, double width = 0.0)
		{
			color = (color & 0xFFFFFF) | ((uint)Math.Round((double)(int)PdfContentOps.A(color) * Math.Clamp(a.FillOpacity, 0.0, 1.0)) << 24);
			if (obj == IntPtr.Zero)
			{
				throw new IOException("图章路径创建失败。");
			}
			bool flag = false;
			try
			{
				if (stroke)
				{
					PdfiumNative.FPDFPageObj_SetStrokeColor(obj, PdfContentOps.R(color), PdfContentOps.G(color), PdfContentOps.B(color), PdfContentOps.A(color));
					PdfiumNative.FPDFPageObj_SetStrokeWidth(obj, (float)width);
				}
				else
				{
					PdfiumNative.FPDFPageObj_SetFillColor(obj, PdfContentOps.R(color), PdfContentOps.G(color), PdfContentOps.B(color), PdfContentOps.A(color));
				}
				PdfiumNative.FPDFPath_SetDrawMode(obj, (!stroke) ? 2 : 0, stroke);
				flag = PdfiumNative.FPDFAnnot_AppendObject(an, obj) != 0;
				if (!flag)
				{
					throw new IOException("图章外观写入失败。");
				}
			}
			finally
			{
				if (!flag)
				{
					PdfiumNative.FPDFPageObj_Destroy(obj);
				}
			}
		}
		nint Frame()
		{
			if (a.StampFrameEllipse != true)
			{
				return PdfiumNative.FPDFPageObj_CreateNewRect(rect.left, rect.bottom, rect.right - rect.left, rect.top - rect.bottom);
			}
			return EllipseObj(rect.left, rect.bottom, rect.right, rect.top);
		}
	}

	private static void WriteRasterStamp(nint annotation, AnnotSpec spec, double pw, double ph, int rotation, nint doc,
		AnnotationAssetStorage.WriteSession? assets, string? digest)
	{
		if (spec.RasterBgra != null && spec.RasterW > 0 && spec.RasterH > 0 && spec.Pts.Count >= 2)
		{
			PdfiumNative.FS_RECTF rect = PdfContentOps.PtsToPdfRect(spec.Pts[0], spec.Pts[1], pw, ph, rotation);
			PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect);
			AnnotationAssetStorage.WriteSession.FormKey? key = digest == null ? null :
				new(AnnotationAssetStorage.RasterSlot, digest, spec.RasterW, spec.RasterH, spec.FillOpacity < 1.0);
			WritePdfStamp(annotation, spec, pw, ph, rotation, doc, assets, key,
				() => VectorSnapshot.FromImage(spec.RasterBgra, spec.RasterW, spec.RasterH, spec.RasterW, spec.RasterH));
		}
	}

	private static void WriteVectorMediaStamp(nint annotation, AnnotSpec spec, double pw, double ph, int rotation, nint doc,
		AnnotationAssetStorage.WriteSession? assets, string? digest)
	{
		AnnotationAssetStorage.WriteSession.FormKey? key = digest == null ? null :
			new(AnnotationAssetStorage.VectorSlot, digest, 0, 0, spec.FillOpacity < 1.0);
		WritePdfStamp(annotation, spec, pw, ph, rotation, doc, assets, key);
	}

	private static void WritePdfStamp(nint annotation, AnnotSpec spec, double pw, double ph, int rotation, nint doc,
		AnnotationAssetStorage.WriteSession? assets, AnnotationAssetStorage.WriteSession.FormKey? key,
		Func<byte[]>? vectorSource = null)
	{
		if (doc == IntPtr.Zero)
		{
			throw new IOException("矢量快照保存需要目标 PDF 文档。");
		}
		PdfiumNative.FS_RECTF fS_RECTF = PdfContentOps.PtsToPdfRect(spec.Pts[0], spec.Pts[1], pw, ph, rotation);
		bool flag = spec.ImageOutline && spec.Thickness > 0.0 && PdfContentOps.A(spec.Color) > 0;
		double num = (flag ? (spec.Thickness / 2.0 + 0.25) : 0.0);
		PdfiumNative.FS_RECTF rect = PdfContentOps.BBox((float)((double)fS_RECTF.left - num), (float)((double)fS_RECTF.bottom - num), (float)((double)fS_RECTF.right + num), (float)((double)fS_RECTF.top + num));
		PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect);
		SetColor(annotation, flag ? spec.Color : PdfContentOps.Pack(0, 0, 0), 0);
		nint num2 = VectorSnapshot.CreateObject(doc, spec, pw, ph, rotation, assets, key, vectorSource);
		if (PdfiumNative.FPDFAnnot_AppendObject(annotation, num2) == 0)
		{
			PdfiumNative.FPDFPageObj_Destroy(num2);
			throw new IOException("矢量快照外观写入失败。");
		}
		if (!flag)
		{
			return;
		}
		nint num3 = PdfiumNative.FPDFPageObj_CreateNewRect(fS_RECTF.left, fS_RECTF.bottom, fS_RECTF.right - fS_RECTF.left, fS_RECTF.top - fS_RECTF.bottom);
		if (num3 == IntPtr.Zero)
		{
			throw new IOException("Image outline creation failed.");
		}
		bool flag2 = false;
		try
		{
			uint a = (uint)Math.Round((double)(int)PdfContentOps.A(spec.Color) * spec.FillOpacity);
			if (PdfiumNative.FPDFPageObj_SetStrokeColor(num3, PdfContentOps.R(spec.Color), PdfContentOps.G(spec.Color), PdfContentOps.B(spec.Color), a) == 0 || PdfiumNative.FPDFPageObj_SetStrokeWidth(num3, (float)spec.Thickness) == 0 || PdfiumNative.FPDFPath_SetDrawMode(num3, 0, stroke: true) == 0)
			{
				throw new IOException("Image outline style failed.");
			}
			flag2 = PdfiumNative.FPDFAnnot_AppendObject(annotation, num3) != 0;
			if (!flag2)
			{
				throw new IOException("Image outline appearance failed.");
			}
		}
		finally
		{
			if (!flag2)
			{
				PdfiumNative.FPDFPageObj_Destroy(num3);
			}
		}
	}

	private static void SetColor(nint an, uint argb, int type, byte alpha = 255)
	{
		PdfiumNative.FPDFAnnot_SetColor(an, type, PdfContentOps.R(argb), PdfContentOps.G(argb), PdfContentOps.B(argb), alpha);
	}

	private static string InlineImage(byte[] bgra, int pxW, int pxH, float dx, float dy, float dw, float dh, int rotation)
	{
		(double a, double b, double c, double d, double e, double f) tuple = PdfContentOps.ImageCtm(dw, dh, dx, dy, rotation);
		double item = tuple.a;
		double item2 = tuple.b;
		double item3 = tuple.c;
		double item4 = tuple.d;
		double item5 = tuple.e;
		double item6 = tuple.f;
		StringBuilder stringBuilder = new StringBuilder();
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(11, 6, stringBuilder2);
		handler.AppendLiteral("q ");
		handler.AppendFormatted(PdfContentOps.F(item));
		handler.AppendLiteral(" ");
		handler.AppendFormatted(PdfContentOps.F(item2));
		handler.AppendLiteral(" ");
		handler.AppendFormatted(PdfContentOps.F(item3));
		handler.AppendLiteral(" ");
		handler.AppendFormatted(PdfContentOps.F(item4));
		handler.AppendLiteral(" ");
		handler.AppendFormatted(PdfContentOps.F(item5));
		handler.AppendLiteral(" ");
		handler.AppendFormatted(PdfContentOps.F(item6));
		handler.AppendLiteral(" cm ");
		stringBuilder2.Append(ref handler);
		stringBuilder.Append(FormattableString.Invariant($"BI /W {pxW} /H {pxH} /CS /RGB /BPC 8 /F /AHx ID "));
		for (int i = 0; i + 3 < bgra.Length; i += 4)
		{
			byte b = bgra[i];
			byte b2 = bgra[i + 1];
			byte b3 = bgra[i + 2];
			if (bgra[i + 3] == 0)
			{
				b3 = (b2 = (b = byte.MaxValue));
			}
			stringBuilder.Append(b3.ToString("X2")).Append(b2.ToString("X2")).Append(b.ToString("X2"));
		}
		stringBuilder.Append("> EI Q");
		return stringBuilder.ToString();
	}

	private static string FreeTextFramePath(AnnotSpec spec, double pageWidth, double pageHeight, int rotation)
	{
		if (spec.Pts.Count < 2)
		{
			return "";
		}
		return AnnotationStrokeGeometry.PdfPath((from point in TextAnnotationGeometry.Frame(spec)
			select PdfContentOps.PtsToPdfPt(point, pageWidth, pageHeight, rotation) into point
			select new PdfPoint(point.x, point.y)).ToList(), closed: true);
	}

	private static double FreeTextBackgroundAlpha(AnnotSpec spec)
	{
		return Math.Clamp(spec.FillOpacity, 0.0, 1.0) * (double)(int)PdfContentOps.A(spec.FillColor) / 255.0;
	}

	private static void AppendFreeTextBackground(StringBuilder output, AnnotSpec spec, double pageWidth, double pageHeight, int rotation)
	{
		if (PdfContentOps.A(spec.FillColor) == 0 || FreeTextBackgroundAlpha(spec) <= 0.0)
		{
			return;
		}
		string text = FreeTextFramePath(spec, pageWidth, pageHeight, rotation);
		if (text.Length != 0)
		{
			output.Append("q ");
			if (FreeTextBackgroundAlpha(spec) < 1.0)
			{
				output.Append("/GS1 gs ");
			}
			output.Append(PdfContentOps.Rgb(spec.FillColor)).Append(" rg ").Append(text)
				.Append("f Q ");
		}
	}

	private static void AppendFreeTextFrame(StringBuilder output, AnnotSpec spec, double pageWidth, double pageHeight, int rotation)
	{
		if (spec.TextFrame)
		{
			string text = FreeTextFramePath(spec, pageWidth, pageHeight, rotation);
			if (text.Length != 0)
			{
				output.Append(FormattableString.Invariant($"q {PdfContentOps.Rgb(spec.EffectiveTextFrameColor)} RG {Math.Max(0.5, spec.Thickness):F4} w ")).Append(text).Append("S Q ");
			}
		}
	}

	private static void SetFreeTextAppearance(nint annotation, AnnotSpec spec, string operators)
	{
		double num = FreeTextBackgroundAlpha(spec);
		if (PdfContentOps.A(spec.FillColor) > 0 && num > 0.0 && num < 1.0 && spec.Pts.Count >= 2)
		{
			uint fillColor = spec.FillColor;
			if (PdfiumNative.FPDFAnnot_SetAPPattern(annotation, 0, operators, "", 1f, 1f, "Normal", (float)num, "", 0f, 0f, 0f, (float)(int)PdfContentOps.R(fillColor) / 255f, (float)(int)PdfContentOps.G(fillColor) / 255f, (float)(int)PdfContentOps.B(fillColor) / 255f) == 0)
			{
				throw new IOException("文字批注背景外观写入失败。");
			}
		}
		else if (PdfiumNative.FPDFAnnot_SetAP(annotation, 0, operators) == 0)
		{
			throw new IOException("文字批注外观写入失败。");
		}
	}

	private static void WriteOrientedTextMarkup(nint annotation, AnnotSpec spec, double width, double height, int rotation)
	{
		var bands = TextMarkupOrientation.Bands(spec).Where(band => band.Rect.Width > 0 && band.Rect.Height > 0).ToArray();
		if (bands.Length == 0)
			return;

		bool highlight = spec.Type == "highlight";
		bool squiggly = spec.Type == "squiggly";
		double stroke = squiggly ? Math.Max(0.6, spec.Thickness) : spec.Thickness;
		double padding = highlight ? 0 : squiggly ? SquigglyMarkupGeometry.Padding(stroke) : stroke / 2 + 0.25;
		var quads = bands.Select(band => band.Quad.Transform(ToPdf)).ToArray();
		var points = quads.SelectMany(quad => quad.Corners()).ToArray();
		var rect = PdfContentOps.BBox((float)(points.Min(point => point.X) - padding),
			(float)(points.Min(point => point.Y) - padding), (float)(points.Max(point => point.X) + padding),
			(float)(points.Max(point => point.Y) + padding));
		if (PdfiumNative.FPDFAnnot_SetRect(annotation, ref rect) == 0)
			throw new IOException("Cannot set the text-markup bounds.");

		uint color = highlight ? spec.FillColor : spec.Color;
		SetColor(annotation, color, 0);
		string rgb = PdfContentOps.Rgb(color);
		double opacity = AnnotationPlacement.HighlightOpacity(spec.FillOpacity) * PdfContentOps.A(color) / 255.0;
		var appearance = new StringBuilder();
		for (int i = 0; i < quads.Length; i++)
		{
			var quad = quads[i];
			var bottomEnd = quad.Point(1, 1);
			var attachment = new PdfiumNative.FS_QUADPOINTSF
			{
				x1 = (float)quad.TopStart.X, y1 = (float)quad.TopStart.Y,
				x2 = (float)quad.TopEnd.X, y2 = (float)quad.TopEnd.Y,
				x3 = (float)quad.BottomStart.X, y3 = (float)quad.BottomStart.Y,
				x4 = (float)bottomEnd.X, y4 = (float)bottomEnd.Y
			};
			if (PdfiumNative.FPDFAnnot_AppendAttachmentPoints(annotation, ref attachment) == 0)
				throw new IOException("Cannot write the text-markup attachment points.");

			if (highlight)
			{
				appearance.Append($"q {PdfContentOps.F(opacity)} ca {rgb} rg {Coordinates(quad.TopStart)} m ");
				appearance.Append($"{Coordinates(quad.TopEnd)} l {Coordinates(bottomEnd)} l {Coordinates(quad.BottomStart)} l h f Q\n");
				continue;
			}
			var band = bands[i];
			var (start, end) = TextMarkupOrientation.Line(spec, band);
			appearance.Append($"q {rgb} RG {PdfContentOps.F(stroke)} w 1 J 1 j {Coordinates(ToPdf(start))} m ");
			if (squiggly)
			{
				foreach (var wave in TextMarkupOrientation.Wave(spec, band))
					appearance.Append($"{Coordinates(ToPdf(wave.Control1))} {Coordinates(ToPdf(wave.Control2))} {Coordinates(ToPdf(wave.End))} c ");
			}
			else
			{
				appearance.Append($"{Coordinates(ToPdf(end))} l ");
			}
			appearance.Append("S Q\n");
		}
		SetAppearance(annotation, spec, appearance.ToString());

		PdfPoint ToPdf(PdfPoint point)
		{
			var (x, y) = PdfContentOps.PtsToPdfPt(point, width, height, rotation);
			return new PdfPoint(x, y);
		}
		static string Coordinates(PdfPoint point) => $"{PdfContentOps.F(point.X)} {PdfContentOps.F(point.Y)}";
	}

	private static void WriteMeasurement(nint page, nint annot, AnnotSpec spec, double width, double height, int rotation, nint document)
	{
		MeasurementSpec measurement = spec.Measurement;
		string text = MeasurementGeometry.Label(spec.Pts, measurement);
		List<List<PdfPoint>> labelOutline = measurement.LabelOutline;
		if (labelOutline == null || labelOutline.Count <= 0 || measurement.LabelCacheKey != MeasurementGeometry.LabelCacheKey(spec))
		{
			throw new IOException("测量文字轮廓缺失或未更新，已停止保存。");
		}
		double labelRotation = MeasurementGeometry.LabelRotation(spec, PdfiumNative.FPDFPage_GetRotation(page) * 90);
		PdfPoint labelOrigin = MeasurementGeometry.LabelOrigin(spec, labelRotation);
		PdfiumNative.FPDFAnnot_SetStringValue(annot, "Contents", MeasurementGeometry.Name(measurement.Kind) + ": " + text);
		if (measurement.Kind is MeasurementKind.Area or MeasurementKind.Polylength)
		{
			var labelContours = labelOutline.Where(contour => contour.Count >= 3).Select(contour => contour.Select(point =>
			{
				var placed = MeasurementGeometry.LabelPoint(spec, point, labelRotation, labelOrigin);
				var (x, y) = PdfContentOps.PtsToPdfPt(placed, width, height, rotation);
				return new PdfPoint(x, y);
			}).ToArray()).ToArray();
			WritePolyline(annot, spec, width, height, rotation, MeasurementGeometry.Closed(measurement.Kind), document, labelContours);
			return;
		}
		var segments = MeasurementGeometry.DimensionSegments(spec).ToArray();
		PdfPoint[] source = spec.Pts.Concat(segments.SelectMany(s => new[] { s.Start, s.End })).Concat(MeasurementGeometry.LabelFrame(spec, labelRotation)).ToArray();
		PdfiumNative.FS_RECTF rect = PdfContentOps.PtsToPdfRect(new PdfPoint(source.Min((PdfPoint p) => p.X) - spec.Thickness, source.Min((PdfPoint p) => p.Y) - spec.Thickness), new PdfPoint(source.Max((PdfPoint p) => p.X) + spec.Thickness, source.Max((PdfPoint p) => p.Y) + spec.Thickness), width, height, rotation);
		PdfiumNative.FPDFAnnot_SetRect(annot, ref rect);
		PdfiumNative.FS_POINTF[] array2 = spec.Pts.Select((PdfPoint p) =>
		{
			(float, float) tuple2 = PdfContentOps.PtsToPdfPt(p, width, height, rotation);
			PdfiumNative.FS_POINTF result = default;
			(result.x, result.y) = tuple2;
			return result;
		}).ToArray();
		if (PdfiumNative.FPDFAnnot_SetVertices(annot, array2, (ulong)array2.Length) == 0)
		{
			throw new IOException("测量节点写入失败。");
		}
		StringBuilder ops = new StringBuilder("q ");
		StringBuilder stringBuilder = ops;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(11, 3, stringBuilder);
		handler.AppendFormatted(PdfContentOps.Rgb(spec.Color));
		handler.AppendLiteral(" RG ");
		handler.AppendFormatted(PdfContentOps.Rgb(spec.Color));
		handler.AppendLiteral(" rg ");
		handler.AppendFormatted(PdfContentOps.F(spec.Thickness));
		handler.AppendLiteral(" w ");
		stringBuilder.Append(ref handler);
		if (!MeasurementGeometry.IsLinearDimension(measurement.Kind))
		{
			Path(spec.Pts, MeasurementGeometry.Closed(measurement.Kind));
			ops.Append("S ");
		}
		foreach (var (start, end) in segments)
		{
			Path(new[] { start, end }, close: false);
			ops.Append("S ");
		}
		foreach (List<PdfPoint> item in measurement.LabelOutline)
		{
			Path(item.Select(p => MeasurementGeometry.LabelPoint(spec, p, labelRotation, labelOrigin)), close: true);
		}
		ops.Append("f Q");
		SetAppearance(annot, spec, ops.ToString());
		void Path(IEnumerable<PdfPoint> points, bool close)
		{
			bool flag = true;
			foreach (PdfPoint point in points)
			{
				(float, float) tuple2 = PdfContentOps.PtsToPdfPt(point, width, height, rotation);
				StringBuilder stringBuilder2 = ops;
				StringBuilder.AppendInterpolatedStringHandler handler2 = new StringBuilder.AppendInterpolatedStringHandler(3, 3, stringBuilder2);
				handler2.AppendFormatted(PdfContentOps.F(tuple2.Item1));
				handler2.AppendLiteral(" ");
				handler2.AppendFormatted(PdfContentOps.F(tuple2.Item2));
				handler2.AppendLiteral(" ");
				handler2.AppendFormatted(flag ? "m" : "l");
				handler2.AppendLiteral(" ");
				stringBuilder2.Append(ref handler2);
				flag = false;
			}
			if (close)
			{
				ops.Append("h ");
			}
		}
	}

	private static bool WriteVectorPatternAppearance(nint an, nint doc, AnnotSpec a, double pw, double ph, int rotation,
		IReadOnlyList<PdfPoint[]>? labelContours = null)
	{
		HatchPattern hatchPattern = a.EffectiveHatchPattern;
		bool flag = doc == IntPtr.Zero || hatchPattern == null;
		if (!flag)
		{
			FillStyles fillStyle = a.FillStyle;
			bool flag2 = (uint)fillStyle <= 1u;
			flag = flag2 && a.ExternalPattern == null;
		}
		if (flag)
		{
			return false;
		}
		bool polygon = a.Type == "polygon";
		bool ellipse = a.Type == "ellipse";
		PdfiumNative.FS_POINTF[] points = a.Pts.Select((PdfPoint p) =>
		{
			(float, float) tuple = PdfContentOps.PtsToPdfPt(p, pw, ph, rotation);
			PdfiumNative.FS_POINTF result = default;
			(result.x, result.y) = tuple;
			return result;
		}).ToArray();
		float l = points.Min((PdfiumNative.FS_POINTF p) => p.x);
		float r = points.Max((PdfiumNative.FS_POINTF p) => p.x);
		float b = points.Min((PdfiumNative.FS_POINTF p) => p.y);
		float t = points.Max((PdfiumNative.FS_POINTF p) => p.y);
		bool groupFill = BluebeamHatchInterop.Supports(a) && BluebeamHatchInterop.HasOpaqueHatchBackground(a);
		if (!groupFill && PdfContentOps.A(a.FillColor) > 0)
		{
			nint num = Shape();
			PdfiumNative.FPDFPath_SetDrawMode(num, 1, stroke: false);
			PdfiumNative.FPDFPageObj_SetFillColor(num, PdfContentOps.R(a.FillColor), PdfContentOps.G(a.FillColor), PdfContentOps.B(a.FillColor), (uint)Math.Round(Math.Clamp(a.FillOpacity, 0.0, 1.0) * (double)(int)PdfContentOps.A(a.FillColor)));
			if (a.IsFillHighlight)
			{
				PdfiumNative.FPDFPageObj_SetBlendMode(num, "Multiply");
			}
			Append(num);
		}
		double num2 = (double)hatchPattern.TileW * a.EffectiveFillScale;
		double num3 = (double)hatchPattern.TileH * a.EffectiveFillScale;
		if (!double.IsFinite(num2) || !double.IsFinite(num3) || num2 <= 0.0 || num3 <= 0.0)
		{
			throw new IOException("Invalid pattern tile size.");
		}
		double num4 = (Math.Ceiling((double)(r - l) / num2) + 3.0) * (Math.Ceiling((double)(t - b) / num3) + 3.0) * (double)hatchPattern.Elements.Count;
		uint num5 = (uint)Math.Round(Math.Clamp(a.FillOpacity, 0.0, 1.0) * (double)(int)PdfContentOps.A(a.HatchColor));
		nint num6;
		if (hatchPattern.PdfCell is { } externalCell &&
			PdfHatchCell.Parse(externalCell, hatchPattern.TileW, hatchPattern.TileH) is { } validatedCell)
		{
			string cellOps = PdfHatchCell.Paint(validatedCell.Operators, a.HatchColor, a.EffectiveFillScale);
			if (groupFill)
				cellOps = PdfHatchCell.WithBackground(cellOps, a.FillColor, num2, num3);
			num6 = PdfiumNative.FPDFPageObj_NewTilingPatternFill(doc, polygon ? 2 : (ellipse ? 1 : 0),
				points, points.Length, cellOps, (float)num2, (float)num3, (float)num5 / 255f,
				a.IsFillHighlight ? "Multiply" : "Normal");
		}
		else if (!groupFill && num4 <= 25000.0)
		{
			string draw_ops = HatchPatternOps.RenderAlignedExpandedOps(hatchPattern, a.HatchColor, a.EffectiveFillScale, a.FillLineWidth, a.FillDotSize, r - l, t - b);
			num6 = PdfiumNative.FPDFPageObj_NewPatternFill(doc, polygon ? 2 : (ellipse ? 1 : 0), points, points.Length, draw_ops, 1f);
			if (num6 == IntPtr.Zero)
			{
				throw new IOException("Cannot create expanded vector pattern.");
			}
			PdfiumNative.FPDFPageObj_SetFillColor(num6, 0u, 0u, 0u, num5);
			PdfiumNative.FPDFPageObj_SetStrokeColor(num6, 0u, 0u, 0u, num5);
			if (a.IsFillHighlight)
			{
				PdfiumNative.FPDFPageObj_SetBlendMode(num6, "Multiply");
			}
		}
		else
		{
			string cell_ops = HatchPatternOps.RenderAlignedCellOps(hatchPattern, a.HatchColor, a.EffectiveFillScale, a.FillLineWidth, a.FillDotSize, t - b);
			if (groupFill)
				cell_ops = PdfHatchCell.WithBackground(cell_ops, a.FillColor, num2, num3);
			num6 = PdfiumNative.FPDFPageObj_NewTilingPatternFill(doc, polygon ? 2 : (ellipse ? 1 : 0), points, points.Length, cell_ops, (float)num2, (float)num3, (float)num5 / 255f, a.IsFillHighlight ? "Multiply" : "Normal");
		}
		Append(num6);
		nint num7;
		if (polygon)
		{
			(float, float)[] array = ((a.LineStyle == LineStyles.Wavy) ? AnnotationStrokeGeometry.Wave(a.Pts, closed: true, a.Thickness) : a.Pts).Select((PdfPoint p) => PdfContentOps.PtsToPdfPt(p, pw, ph, rotation)).ToArray();
			num7 = PdfiumNative.FPDFPageObj_CreateNewPath(array[0].Item1, array[0].Item2);
			foreach (var item in array.Skip(1))
			{
				PdfiumNative.FPDFPath_LineTo(num7, item.Item1, item.Item2);
			}
			PdfiumNative.FPDFPath_Close(num7);
		}
		else
		{
			num7 = ShapeStrokeObject(a, l, b, r, t, ellipse);
		}
		PdfiumNative.FPDFPath_SetDrawMode(num7, 0, stroke: true);
		PdfiumNative.FPDFPageObj_SetStrokeColor(num7, PdfContentOps.R(a.Color), PdfContentOps.G(a.Color), PdfContentOps.B(a.Color), PdfContentOps.A(a.Color));
		PdfiumNative.FPDFPageObj_SetStrokeWidth(num7, (float)Math.Max(0.5, a.Thickness));
		SetObjDash(num7, a.LineStyle);
		Append(num7);
		if (labelContours is { Count: > 0 })
		{
			// Add the glyphs last, outside the hatch clip and its transparency state.
			PdfPoint start = labelContours[0][0];
			nint label = PdfiumNative.FPDFPageObj_CreateNewPath((float)start.X, (float)start.Y);
			if (label == IntPtr.Zero)
				throw new IOException("测量文字路径创建失败。");
			foreach (var contour in labelContours)
			{
				PdfiumNative.FPDFPath_MoveTo(label, (float)contour[0].X, (float)contour[0].Y);
				foreach (PdfPoint point in contour.Skip(1))
					PdfiumNative.FPDFPath_LineTo(label, (float)point.X, (float)point.Y);
				PdfiumNative.FPDFPath_Close(label);
			}
			PdfiumNative.FPDFPath_SetDrawMode(label, 2, stroke: false);
			PdfiumNative.FPDFPageObj_SetFillColor(label, PdfContentOps.R(a.Color), PdfContentOps.G(a.Color), PdfContentOps.B(a.Color), 255);
			Append(label);
		}
		return true;
		void Append(nint obj)
		{
			if (obj == IntPtr.Zero)
			{
				throw new IOException("Cannot create vector pattern appearance.");
			}
			if (PdfiumNative.FPDFAnnot_AppendObject(an, obj) != 0)
			{
				return;
			}
			PdfiumNative.FPDFPageObj_Destroy(obj);
			throw new IOException("Cannot append vector pattern appearance.");
		}
		nint Shape()
		{
			if (ellipse)
			{
				return EllipseObj(l, b, r, t);
			}
			if (!polygon)
			{
				return PdfiumNative.FPDFPageObj_CreateNewRect(l, b, r - l, t - b);
			}
			nint num8 = PdfiumNative.FPDFPageObj_CreateNewPath(points[0].x, points[0].y);
			foreach (PdfiumNative.FS_POINTF item2 in points.Skip(1))
			{
				PdfiumNative.FPDFPath_LineTo(num8, item2.x, item2.y);
			}
			PdfiumNative.FPDFPath_Close(num8);
			return num8;
		}
	}
}
