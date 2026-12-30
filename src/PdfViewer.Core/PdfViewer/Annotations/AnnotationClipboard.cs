using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

public static class AnnotationClipboard
{
	public sealed class Payload
	{
		public int Version { get; set; } = 1;

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public AnnotationPageFrame? SourcePage { get; set; }

		public List<AnnotSpec> Items { get; set; } = new List<AnnotSpec>();
	}

	public const string Format = "LYPDF.Annotations.v1";

	public const int MaxItems = 1000;

	public const int MaxJsonChars = 100663296;

	public const int MaxRasterBytes = 67108864;

	internal static bool SupportsCopy(AnnotSpec item) => Types.Contains(item.Type);

	private static readonly HashSet<string> Types = new HashSet<string>(StringComparer.Ordinal)
	{
		"rect", "ellipse", "line", "polyline", "polygon", "pen", "text", "reply", "highlight", "underline",
		"strikeout", "squiggly", "stamp", "snapshot", "arc"
	};

	public static string Encode(IEnumerable<AnnotSpec> source, AnnotationPageFrame? sourcePage = null)
	{
		Payload payload = new Payload
		{
			Items = source.ToList(),
			SourcePage = sourcePage
		};
		Validate(payload);
		string text = JsonSerializer.Serialize(payload, AnnotPdfReader.JsonOptions);
		if (text.Length > 100663296)
		{
			throw new InvalidDataException("批注剪贴板内容过大，请减少复制数量。");
		}
		return text;
	}

	public static Payload Decode(string json)
	{
		if (string.IsNullOrEmpty(json) || json.Length > 100663296)
		{
			throw new InvalidDataException("批注剪贴板内容为空或超出限制。");
		}
		Payload? payload = JsonSerializer.Deserialize<Payload>(json, AnnotPdfReader.JsonOptions) ?? throw new InvalidDataException("批注剪贴板内容无效。");
		Validate(payload);
		return payload;
	}

	internal static void Validate(Payload p)
	{
		if (p.Version != 1)
		{
			throw new InvalidDataException("不支持此批注剪贴板版本。");
		}
		if (p.SourcePage is { } page &&
			(page.Frame == null || !page.IsValid || !double.IsFinite(page.Frame.CropWidth) ||
			 !double.IsFinite(page.Frame.CropHeight) || page.Frame.Rotation < 0 || page.Frame.Rotation > 3))
		{
			throw new InvalidDataException("Invalid clipboard source page geometry.");
		}
		if (p.Items == null || p.Items.Count == 0 || p.Items.Count > 1000)
		{
			throw new InvalidDataException($"每次请复制 1–{1000} 个批注。");
		}
		HashSet<string> hashSet = new HashSet<string>();
		long num = 0L;
		long num2 = 0L;
		foreach (AnnotSpec item in p.Items)
		{
			if (item == null || string.IsNullOrEmpty(item.Id) || !hashSet.Add(item.Id) || !Types.Contains(item.Type))
			{
				throw new InvalidDataException("批注类型或标识无效。");
			}
			if (item.TrackingIssue is { } issue && (!issue.IsValid || item.Type == "reply" || item.ParentId != null))
				throw new InvalidDataException("批注的问题记录无效。");
			string? groupId = item.GroupId;
			if (groupId != null && groupId.Length > 256)
			{
				throw new InvalidDataException("批注组标识过长。");
			}
			if (!double.IsFinite(item.OriginalWidthPt) || !double.IsFinite(item.OriginalHeightPt) || item.OriginalWidthPt < 0.0 || item.OriginalHeightPt < 0.0 || item.OriginalWidthPt == 0.0 != (item.OriginalHeightPt == 0.0))
			{
				throw new InvalidDataException("图章原始尺寸无效。");
			}
			if (item.Pts == null || item.Pts.Count == 0 || !double.IsFinite(item.Rotation) || !double.IsFinite(item.VectorRotation) || !double.IsFinite(item.Thickness) || item.Thickness < 0.0 || !double.IsFinite(item.FontSize) || item.FontSize <= 0.0 || !double.IsFinite(item.FillOpacity) || item.FillOpacity < 0.0 || item.FillOpacity > 1.0)
			{
				throw new InvalidDataException("批注几何或样式无效。");
			}
			if (Enum.IsDefined(item.FillStyle) && Enum.IsDefined(item.Arrow) && Enum.IsDefined(item.ArrowTail) && Enum.IsDefined(item.LineStyle) && double.IsFinite(item.FillLineWidth) && !(item.FillLineWidth < 0.0) && double.IsFinite(item.FillDotSize) && !(item.FillDotSize <= 0.0))
			{
				if (item.FillScaleAt100Percent is double baseScale && (!double.IsFinite(baseScale) || baseScale <= 0))
					throw new InvalidDataException("批注图案或线型无效。");
				double? fillScaleOverride = item.FillScaleOverride;
				if (fillScaleOverride.HasValue)
				{
					double valueOrDefault = fillScaleOverride.GetValueOrDefault();
					if (!double.IsFinite(valueOrDefault) || valueOrDefault <= 0.0)
					{
						throw new InvalidDataException("批注图案或线型无效。");
					}
				}
				foreach (PdfPoint pt in item.Pts)
				{
					CheckPoint(pt);
				}
				if ((item.Type == "arc") != (item.Arc != null) ||
					item.Arc != null && (!AnnotationArcGeometry.IsValid(item.Arc) || item.Pts.Count != 3) ||
					!AnnotationCurveGeometry.IsValid(item))
					throw new InvalidDataException("批注圆弧或曲线控制点无效。");
				num2 += 2L * (item.CurveSegments?.Count ?? 0);
				bool flag2 = item.PdfTextAlignment is < 0 or > 2 || item.TextVerticalAlignment is < 0 or > 2 ||
					(item.TextJustified && (item.Type != "text" || item.PdfTextAlignment != 0));
				if (!flag2 && ValidDimension(item.TextBoxMinHeight) && ValidDimension(item.TextBoxMinWidth) &&
					ValidDimension(item.TextBoxHeight) && ValidDimension(item.TextBoxWidth) &&
					ValidDimension(item.TextContentHeight) && ValidDimension(item.TextContentWidth))
				{
					List<TextFormatRun>? textRuns = item.TextRuns;
					if (textRuns == null || textRuns.Count <= 10000)
					{
						foreach (TextFormatRun item2 in item.TextRuns ?? new List<TextFormatRun>())
						{
							flag2 = item2.Start < 0 || item2.Length <= 0 || (long)item2.Start + (long)item2.Length > (item.Text?.Length ?? 0) || string.IsNullOrWhiteSpace(item2.FontFamily) || !double.IsFinite(item2.FontSize);
							if (!flag2)
							{
								flag2 = item2.FontSize is < 4.0 or > 288.0;
							}
							if (flag2)
							{
								throw new InvalidDataException("文字选段格式无效。");
							}
						}
						num2 += item.Pts.Count;
						foreach (PdfRect item3 in item.QuadRects ?? new List<PdfRect>())
						{
							CheckRect(item3);
							num2 += 4;
						}
						List<double> quadRotations = item.QuadRotations;
						if (quadRotations != null && (quadRotations.Count != (item.QuadRects?.Count ?? 0) || quadRotations.Any((double angle) => !double.IsFinite(angle))))
						{
							throw new InvalidDataException("Invalid text-markup directions.");
						}
						if (item.QuadShapes is { } shapes &&
							(shapes.Count != (item.QuadRects?.Count ?? 0) || shapes.Any(shape => shape is { } quad && !quad.IsNormalized())))
							throw new InvalidDataException("Invalid text-markup quadrilateral.");
						CheckRect(item.StampBox);
						HatchPattern externalPattern = item.ExternalPattern;
						if (externalPattern != null)
						{
							if (!float.IsFinite(externalPattern.TileW) || !float.IsFinite(externalPattern.TileH) || externalPattern.TileW <= 0f || externalPattern.TileH <= 0f || !float.IsFinite(externalPattern.DefaultScale) || externalPattern.DefaultScale <= 0f || externalPattern.Elements == null || externalPattern.Elements.Count > 10000)
							{
								throw new InvalidDataException("批注自定义图案无效或过于复杂。");
							}
							foreach (HatchElement element in externalPattern.Elements)
							{
								float[] array;
								if (!(element is HatchLine hatchLine))
								{
									if (!(element is HatchCircle hatchCircle))
									{
										if (!(element is HatchEllipse hatchEllipse))
										{
											if (!(element is HatchPolygon { Pts: var pts }))
											{
												if (!(element is HatchBezier hatchBezier))
												{
													throw new InvalidDataException("不支持的图案图元。");
												}
												array = new float[8] { hatchBezier.X0, hatchBezier.Y0, hatchBezier.C1x, hatchBezier.C1y, hatchBezier.C2x, hatchBezier.C2y, hatchBezier.X3, hatchBezier.Y3 };
											}
											else
											{
												if (pts == null)
												{
													throw new InvalidDataException("图案顶点无效。");
												}
												array = pts;
											}
										}
										else
										{
											array = new float[4] { hatchEllipse.Cx, hatchEllipse.Cy, hatchEllipse.Rx, hatchEllipse.Ry };
										}
									}
									else
									{
										array = new float[3] { hatchCircle.Cx, hatchCircle.Cy, hatchCircle.R };
									}
								}
								else
								{
									array = new float[4] { hatchLine.X1, hatchLine.Y1, hatchLine.X2, hatchLine.Y2 };
								}
								float[] array2 = array;
								if (array2.Any((float v) => !float.IsFinite(v) || (double)Math.Abs(v) > 10000000.0))
								{
									throw new InvalidDataException("图案坐标无效。");
								}
								num2 += array2.Length;
							}
						}
						foreach (List<PdfPoint> item4 in (item.StampOutline ?? new List<List<PdfPoint>>()).Concat(item.TextOutline ?? new List<List<PdfPoint>>()))
						{
							if (item4 == null)
							{
								throw new InvalidDataException("图章轮廓无效。");
							}
							foreach (PdfPoint item5 in item4)
							{
								CheckPoint(item5);
							}
							num2 += item4.Count;
						}
						if (item.VectorPdf != null)
						{
							if (item.VectorPdf.Length > 50331648)
							{
								throw new InvalidDataException("矢量快照资源过大。");
							}
							num += item.VectorPdf.Length;
						}
						if (item.RasterBgra != null)
						{
							long num3 = (long)item.RasterW * (long)item.RasterH;
							if (item.RasterW <= 0 || item.RasterH <= 0 || num3 > 4194304 || num3 * 4 != item.RasterBgra.Length)
							{
								throw new InvalidDataException("快照图像尺寸或数据无效。");
							}
							num += item.RasterBgra.Length;
						}
						continue;
					}
				}
				throw new InvalidDataException("文字布局无效。");
			}
			throw new InvalidDataException("批注图案或线型无效。");
		}
		if (num > 67108864 || num2 > 200000)
		{
			throw new InvalidDataException("批注资源超出剪贴板限制，请分批复制。");
		}
		Dictionary<string, string> dictionary = p.Items.ToDictionary((AnnotSpec a) => a.Id, (AnnotSpec a) => a.ParentId);
		foreach (AnnotSpec item6 in p.Items)
		{
			HashSet<string> hashSet2 = new HashSet<string> { item6.Id };
			string text = item6.ParentId;
			string value;
			while (text != null && dictionary.TryGetValue(text, out value))
			{
				if (!hashSet2.Add(text))
				{
					throw new InvalidDataException("批注分组关系存在循环。");
				}
				text = value;
			}
		}
	}

	private static bool ValidDimension(double? size) =>
		size is null || double.IsFinite(size.Value) && size.Value >= 0;

	private static void CheckPoint(PdfPoint p)
	{
		if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || Math.Abs(p.X) > 10000000.0 || Math.Abs(p.Y) > 10000000.0)
		{
			throw new InvalidDataException("批注坐标无效。");
		}
	}

	private static void CheckRect(PdfRect r)
	{
		CheckPoint(new PdfPoint(r.X, r.Y));
		CheckPoint(new PdfPoint(r.X + r.Width, r.Y + r.Height));
		if (r.Width < 0.0 || r.Height < 0.0)
		{
			throw new InvalidDataException("批注区域无效。");
		}
	}

	public static PdfRect Bounds(IEnumerable<AnnotSpec> items)
	{
		List<PdfPoint> list = items.SelectMany((AnnotSpec a) => a.Pts.Concat(AnnotationCurveGeometry.BoundsPoints(a))
			.Concat((a.QuadRects ?? new List<PdfRect>()).SelectMany((PdfRect r) => new PdfPoint[2]
		{
			new PdfPoint(r.X, r.Y),
			new PdfPoint(r.X + r.Width, r.Y + r.Height)
		}))).ToList();
		if (list.Count == 0)
		{
			throw new InvalidDataException("批注没有可粘贴的几何。");
		}
		double num = list.Min((PdfPoint p) => p.X);
		double num2 = list.Min((PdfPoint p) => p.Y);
		return new PdfRect(num, num2, list.Max((PdfPoint p) => p.X) - num, list.Max((PdfPoint p) => p.Y) - num2);
	}

	public static List<AnnotSpec> PlaceCopies(string json, AnnotationPageFrame target, bool originalPosition,
		PdfPoint? anchor, int offsetCount, DateTime created, out bool outsidePage)
	{
		Payload payload = Decode(json);
		List<AnnotSpec> copies = AssignCopyIdentifiers(payload.Items, created);
		if (payload.SourcePage is { } source && source != target)
		{
			foreach (AnnotSpec item in copies)
			{
				AnnotationPagePlacement.Apply(item, source, target);
			}
		}

		PdfRect bounds = Bounds(copies);
		PdfRect visible = target.Frame.VisibleRegion;
		if (!originalPosition)
		{
			double x = anchor?.X ?? bounds.X + 12.0 * offsetCount;
			double y = anchor?.Y ?? bounds.Y + 12.0 * offsetCount;
			x = Math.Clamp(x, visible.X, visible.X + Math.Max(0.0, visible.Width - bounds.Width));
			y = Math.Clamp(y, visible.Y, visible.Y + Math.Max(0.0, visible.Height - bounds.Height));
			Translate(copies, x - bounds.X, y - bounds.Y);
			outsidePage = bounds.Width > visible.Width || bounds.Height > visible.Height;
		}
		else
		{
			const double tolerance = 0.01;
			outsidePage = bounds.X < visible.X - tolerance || bounds.Y < visible.Y - tolerance ||
				bounds.X + bounds.Width > visible.X + visible.Width + tolerance ||
				bounds.Y + bounds.Height > visible.Y + visible.Height + tolerance;
		}
		Validate(new Payload { Items = copies });
		return copies;
	}

	public static List<AnnotSpec> CreateCopies(string json, double dx, double dy, DateTime created)
	{
		List<AnnotSpec> items = AssignCopyIdentifiers(Decode(json).Items, created);
		Translate(items, dx, dy);
		Validate(new Payload { Items = items });
		return items;
	}

	internal static List<AnnotSpec> AssignCopyIdentifiers(List<AnnotSpec> items, DateTime? created)
	{
		Dictionary<string, string> ids = items.ToDictionary(item => item.Id, _ => Guid.NewGuid().ToString());
		Dictionary<string, string> groups = items.Where(item => !string.IsNullOrWhiteSpace(item.GroupId))
			.Select(item => item.GroupId!).Distinct(StringComparer.Ordinal)
			.ToDictionary(id => id, id => !created.HasValue && id.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal) &&
				ids.TryGetValue(id[RevuMarkupInterop.GroupPrefix.Length..], out var root)
					? RevuMarkupInterop.GroupPrefix + root : Guid.NewGuid().ToString(), StringComparer.Ordinal);
		foreach (AnnotSpec item in items)
		{
			item.Id = ids[item.Id];
			item.ParentId = item.ParentId != null && ids.TryGetValue(item.ParentId, out string? parent) ? parent : null;
			item.GroupId = !string.IsNullOrWhiteSpace(item.GroupId) ? groups[item.GroupId] : null;
			if (created.HasValue)
			{
				// Paste/apply creates an independent issue. Migration passes null
				// and keeps the original logical identity and review history.
				item.TrackingIssue = item.TrackingIssue?.Copy();
				if (item.Type != "reply") item.Created = created.Value;
				item.Locked = false;
			}
		}
		return items;
	}

	internal static void Translate(List<AnnotSpec> items, double dx, double dy)
	{
		if (dx == 0.0 && dy == 0.0)
		{
			return;
		}
		foreach (AnnotSpec item in items)
		{
			item.Pts = item.Pts.Select(point => new PdfPoint(point.X + dx, point.Y + dy)).ToList();
			AnnotationCurveGeometry.Transform(item, point => point.Offset(dx, dy));
			if (item.QuadRects != null)
			{
				item.QuadRects = item.QuadRects.Select(rect => new PdfRect(rect.X + dx, rect.Y + dy, rect.Width, rect.Height)).ToList();
			}
			if (item.Type == "stamp" || (item.Type == "snapshot" && item.StampBox.Width > 0.0 && item.StampBox.Height > 0.0))
			{
				PdfRect box = item.StampBox;
				item.StampBox = new PdfRect(box.X + dx, box.Y + dy, box.Width, box.Height);
				if (item.StampOutline != null)
				{
					item.StampOutline = item.StampOutline
						.Select(polygon => polygon.Select(point => new PdfPoint(point.X + dx, point.Y + dy)).ToList()).ToList();
				}
			}
		}
	}
}
