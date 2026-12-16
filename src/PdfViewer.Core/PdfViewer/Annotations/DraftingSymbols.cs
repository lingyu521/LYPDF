using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PdfViewer.Annotations;

// Persisted numeric IDs. The individual PDF markups remain independently editable.
public enum DraftKind
{
	Level = 1, Outdoor = 2, Slab = 3, Offset = 4, CenterLevel = 5, Spot = 6,
	Detail = 7, SheetTitle = 8, Elevations = 9, North = 10, Title = 11,
	Section = 12, Break = 13, Symmetry = 14, SectionIndex = 15, DetailIndex = 16,
	CornerIndex = 17, ArrowNote = 18, DotNote = 19,
	HalfArrow = 20, FullArrow = 21, SolidCenterLevel = 22, MultilineLevel = 23,
	SiteEntrance = 24, BuildingEntrance = 25, GridAxis = 26, Accessibility = 27,
	SingleFireDoor = 28, DoubleFireDoor = 29
}

public sealed record DraftPart(DraftKind Kind, int Index, int Field = -1, double Scale = 1,
	int Turn = 0, PdfPoint AnchorOffset = default, PdfPoint Span = default, int Count = 0, double NorthAngle = 0)
{
	// Absent in older PDFs. Editing an existing group must preserve its original 100% size.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool EnlargedLevel { get; init; }
}

public sealed record DraftField(string Name, string English, string Value);
public sealed record DraftTool(DraftKind Kind, string Name, string English, double X, double Y, params DraftField[] Fields)
{
	public bool Variable => X != 0 || Y != 0;
	public bool TriangleLevel => Kind is DraftKind.CenterLevel or DraftKind.SolidCenterLevel;
	public bool SupportsLevelRows => Kind is DraftKind.Level or DraftKind.Outdoor or DraftKind.Slab or DraftKind.MultilineLevel;
	public bool IsLevel => TriangleLevel || SupportsLevelRows || Kind is DraftKind.Offset or DraftKind.Spot;
	public bool Entrance => Kind is DraftKind.SiteEntrance or DraftKind.BuildingEntrance;
	public bool FireDoor => Kind is DraftKind.SingleFireDoor or DraftKind.DoubleFireDoor;
	public bool Rotatable => Entrance || FireDoor || Kind is DraftKind.Elevations or DraftKind.GridAxis;
	public bool StraightArrow => Kind is DraftKind.HalfArrow or DraftKind.FullArrow;
	public string Key => "draft." + Kind;
}

public sealed record DraftLayout(DraftTool Tool, PdfPoint Start, PdfPoint End, double Scale, int Turn, string[] Values)
{
	// The wire name NorthAngle is retained for existing compass groups.
	public double DirectionAngle { get; init; }
	public bool EnlargedLevel { get; init; }
	internal double BaseScale => EnlargedLevel ? 1.2 : 1;
	internal double DrawingScale => Scale * BaseScale;
	public double Length => Math.Sqrt(Math.Pow(End.X - Start.X, 2) + Math.Pow(End.Y - Start.Y, 2));
	public double Millimetres => Math.Round(Length / DraftingSymbols.Mm, MidpointRounding.AwayFromZero);
	// Two-point symbols use their saved span as the sole source of direction.
	// Door width starts along local right, the grid axis points up at zero.
	public double FacingDegrees => Tool.Rotatable && Tool.Variable && Length > 0
		? Math.IEEERemainder(Math.Atan2(End.Y - Start.Y, End.X - Start.X) * 180 / Math.PI - Turn + (Tool.FireDoor ? 0 : 90), 360)
		: DirectionAngle;

	public DraftLayout WithFacing(double degrees)
	{
		if (!double.IsFinite(degrees) || Math.Abs(degrees) > 360) throw new ArgumentOutOfRangeException(nameof(degrees));
		if (Tool.Rotatable && Tool.Variable)
			return this with { End = AnnotationPlacement.Rotate(Start.Offset(Length, 0), Start, Turn + degrees - (Tool.FireDoor ? 0 : 90)) };
		return Tool.Rotatable || Tool.Kind == DraftKind.North ? this with { DirectionAngle = degrees } : this;
	}

	public DraftLayout WithScale(double scale)
	{
		if (!double.IsFinite(scale) || scale is < DraftingSymbols.MinScale or > DraftingSymbols.MaxScale) throw new ArgumentOutOfRangeException(nameof(scale));
		var scaled = this with { Scale = scale };
		if (!Tool.Variable || Math.Abs(scale-Scale) < 1e-10) return scaled;
		return DraftingSymbols.SnapLength(scaled.WithLength(Length * scale / Scale));
	}

	public DraftLayout WithLength(double points, bool moveStart = false)
	{
		double n = Length;
		if (n <= 0) return this;
		double dx = (End.X - Start.X) * points / n, dy = (End.Y - Start.Y) * points / n;
		return moveStart ? this with { Start = End.Offset(-dx, -dy) } : this with { End = Start.Offset(dx, dy) };
	}
}

public static class DraftingSymbols
{
	public const string LevelFont = "Microsoft YaHei";
	public const double LevelFontSize = 10;
	public const double Mm = 72 / 25.4;
	public const double MinScale = .01, MaxScale = 100;

	public static uint Ink => AnnotSpec.DefaultStrokeColor;
	public const uint TextInk = 0xff172433u;
	private static readonly DraftField Level = new("标高", "Elevation", "30.374");
	private static readonly DraftField Number = new("编号", "Number", "1");
	private static readonly DraftField Sheet = new("所在图号", "Sheet", "—");
	private static readonly DraftField Title = new("图名", "Title", "图名标注");
	private static readonly DraftField Ratio = new("比例", "Scale", "1:20");
	private static readonly DraftField Above = new("上标文字", "Above", "上标文字");
	private static readonly DraftField Below = new("下标文字", "Below", "下标文字");

	public static readonly IReadOnlyList<DraftTool> Tools = new DraftTool[]
	{
		new(DraftKind.Level, "建筑标高", "Elevation", 0, 0, Level),
		new(DraftKind.Outdoor, "室外标高", "Exterior elevation", 0, 0, Level),
		new(DraftKind.Slab, "板面标高", "Slab level", 0, 0, Level),
		new(DraftKind.Offset, "引出标高", "Offset elevation", 20, -8, Level),
		new(DraftKind.CenterLevel, "空心三角标高", "Hollow triangle elevation", 0, 0, Level),
		new(DraftKind.SolidCenterLevel, "实心三角标高", "Solid triangle elevation", 0, 0, Level),
		new(DraftKind.Spot, "点标高", "Spot elevation", 0, 0, Level),
		new(DraftKind.MultilineLevel, "多行标高", "Multiline elevation", 0, 0,
			new DraftField("标高（每行一个）", "Elevations (one per line)", "16.250\n16.100（结）")),
		new(DraftKind.Detail, "编号图名", "Numbered title", 0, 0, Number, new("图名", "Title", "图名输入"), Ratio),
		new(DraftKind.SheetTitle, "索引图名", "Indexed title", 44, 0, Number, new("图号", "Sheet", "80-001"), Title, Ratio),
		new(DraftKind.Elevations, "内视索引", "Interior elevations", 0, 0, new("上", "Top", "A"), new("右", "Right", "B"), new("下", "Bottom", "C"), new("左", "Left", "D")),
		new(DraftKind.North, "指北针", "North arrow", 0, 0, new DraftField("方向", "Direction", "北")),
		new(DraftKind.Title, "图名及比例", "Drawing title", 39, 0, Title, new("比例", "Scale", "1:500")),
		new(DraftKind.SiteEntrance, "场地出入口", "Site entrance", 0, 0, new DraftField("底边文字", "Label below base", "场地出入口")),
		new(DraftKind.BuildingEntrance, "建筑出入口", "Building entrance", 0, 0, new DraftField("底边文字", "Label below base", "建筑出入口")),
		new(DraftKind.GridAxis, "轴网符号", "Grid bubble", 0, -18, new DraftField("轴号", "Grid label", "1")),
		new(DraftKind.Accessibility, "无障碍标识", "Accessibility", 0, 0),
		new(DraftKind.SingleFireDoor, "单扇防火门", "Single fire door", 11, 0, new DraftField("门编号", "Door mark", "FM甲1124")),
		new(DraftKind.DoubleFireDoor, "双扇防火门", "Double fire door", 15, 0, new DraftField("门编号", "Door mark", "FM甲1524")),
		new(DraftKind.Section, "剖面线", "Section cut", 0, 62, Number),
		new(DraftKind.Break, "折断线", "Break line", 0, 54),
		new(DraftKind.Symmetry, "对称轴", "Symmetry axis", 0, 64),
		new(DraftKind.SectionIndex, "剖面索引", "Section reference", 50, 0, Number, Sheet),
		new(DraftKind.DetailIndex, "斜引索引", "Detail reference", 46, -22, Number, Sheet),
		new(DraftKind.CornerIndex, "直角索引", "Elbow reference", 42, -25, Number, Sheet),
		new(DraftKind.ArrowNote, "箭头引注", "Arrow leader note", 54, -23, Above, Below),
		new(DraftKind.DotNote, "圆点引注", "Dot leader note", 54, -23, Above, Below),
		new(DraftKind.HalfArrow, "半箭头", "Half arrow", 64, 0, Above with { Value = "上" }, Below with { Value = "下" }),
		new(DraftKind.FullArrow, "箭头", "Full arrow", 64, 0, Above with { Value = "上" }, Below with { Value = "下" })
	};

	// Kind 23 remains readable and editable in files produced before the tools were merged.
	public static IEnumerable<DraftTool> ToolbarTools => Tools.Where(t => t.Kind != DraftKind.MultilineLevel);

	public static DraftTool? Find(string? command) => command?.StartsWith("draft.", StringComparison.Ordinal) == true
		? Tools.FirstOrDefault(t => t.Key == command) : null;

	public static DraftLayout At(DraftTool tool, PdfPoint start, PdfPoint? end = null, int turn = 0, double scale = 1)
	{
		var model = new DraftLayout(tool, start, end ?? start, scale, turn, tool.Fields.Select(field => field.Value).ToArray())
			{ EnlargedLevel = tool.IsLevel };
		// Scale the initial preview. Once picked, the second point is a paper coordinate.
		if (end == null && tool.Variable)
		{
			double unit = Mm * model.DrawingScale;
			model = model with { End = AnnotationPlacement.Rotate(start.Offset(tool.X * unit, tool.Y * unit), start, turn) };
		}
		return Constrain(model);
	}

	// Constrain in drawing coordinates so the fixed grip never drifts on rotated pages.
	public static DraftLayout Constrain(DraftLayout model, bool moveStart = false)
	{
		var (tool, start, end, scale, turn, _) = model;
		if (!tool.Variable) return model with { End = start };
		if (tool.StraightArrow || tool.FireDoor || tool.Kind is DraftKind.GridAxis or DraftKind.Break or DraftKind.Section or DraftKind.Symmetry) return model;
		var local = AnnotationPlacement.Rotate(end, start, -turn);
		double unit = Mm * scale;
		double x = (local.X - start.X) / unit, y = (local.Y - start.Y) / unit;
		switch (tool.Kind)
		{
			case DraftKind.SheetTitle:
			case DraftKind.Title:
			case DraftKind.SectionIndex:
				y = 0;
				break;
			case DraftKind.Offset:
				y = Math.Min(y, -4);
				break;
			default:
				x = Math.CopySign(Math.Max(Math.Abs(x), 14), x);
				if (tool.Kind == DraftKind.CornerIndex && Math.Abs(y) < 5) y = y > 0 ? 5 : -5;
				break;
		}
		return moveStart
			? model with { Start = AnnotationPlacement.Rotate(end.Offset(-x*unit, -y*unit), end, turn) }
			: model with { End = AnnotationPlacement.Rotate(start.Offset(x*unit, y*unit), start, turn) };
	}

	// Quantize only an interactive pick or grip move. Reading and text-only edits keep the saved endpoints.
	public static DraftLayout SnapLength(DraftLayout model, bool moveStart = false)
	{
		if (!model.Tool.Variable || model.Length <= 0) return model;
		double mm = Math.Max(1, model.Millimetres);
		var rounded = model.WithLength(mm * Mm, moveStart);
		if (rounded.Length >= model.Length) return rounded;
		// Shortening a constrained leader can violate its minimum horizontal run or rise.
		var check = Constrain(rounded, moveStart);
		return Math.Abs(check.Length - rounded.Length) > .001 ||
			mm < Minimum(model.Tool.Kind) * model.Scale && model.Length >= Minimum(model.Tool.Kind) * model.Scale * Mm
			? model.WithLength((mm + 1) * Mm, moveStart) : rounded;
	}

	// The anchor is relative to the first primitive. Moving or copying the group
	// therefore needs no separate absolute coordinate update.
	public static IReadOnlyList<DraftLayout> ReadGroups(IReadOnlyList<AnnotSpec> selected)
	{
		if (selected.Count < 2 || selected.Any(a => a.Draft == null || a.GroupId?.StartsWith(RevuMarkupInterop.GroupPrefix, StringComparison.Ordinal) == true)) return [];
		var layouts = new List<DraftLayout>();
		foreach (var group in selected.GroupBy(a => a.GroupId))
		{
			if (Read(group.OrderBy(a => a.Draft!.Index).ToArray()) is not { } layout) return [];
			layouts.Add(layout);
		}
		return layouts;
	}

	public static DraftLayout? Read(IReadOnlyList<AnnotSpec> members)
	{
		if (members.Count is < 2 or > 32 || members[0].Draft is not { Index: 0 } head ||
			string.IsNullOrWhiteSpace(members[0].GroupId) || !double.IsFinite(head.Scale) || head.Scale is < MinScale or > MaxScale ||
			head.Count != members.Count || !double.IsFinite(head.NorthAngle) || Math.Abs(head.NorthAngle) > 360 ||
			head.Turn % 90 != 0 || Math.Abs((long)head.Turn) > 720) return null;
		var tool = Tools.FirstOrDefault(t => t.Kind == head.Kind);
		if (tool == null || (head.EnlargedLevel && !tool.IsLevel)) return null;
		var values = new string[tool.Fields.Length];
		for (int i = 0; i < members.Count; ++i)
		{
			var item = members[i];
			if (item.Draft is not { } part || part.Index != i || part.Kind != head.Kind ||
				item.GroupId != members[0].GroupId || item.Pts.Count < 2 || part.Field < -1 || part.Field >= values.Length ||
				(part.Field >= 0) != (item.Type == "text")) return null;
			if (part.Field >= 0) values[part.Field] ??= item.Text ?? "";
		}
		if (values.Any(value => value == null)) return null;
		var start = members[0].Pts[0].Offset(head.AnchorOffset.X, head.AnchorOffset.Y);
		var end = start.Offset(head.Span.X, head.Span.Y);
		return double.IsFinite(start.X + start.Y + end.X + end.Y) && Math.Abs(head.Span.X) + Math.Abs(head.Span.Y) < 1e7
			? new(tool, start, end, head.Scale, head.Turn, values) { DirectionAngle = head.NorthAngle, EnlargedLevel = head.EnlargedLevel } : null;
	}

	public static double Minimum(DraftKind kind) => kind switch
	{
		DraftKind.SingleFireDoor => 2, DraftKind.DoubleFireDoor => 4,
		DraftKind.GridAxis => 7, DraftKind.Section => 24, DraftKind.Break => 10, DraftKind.Symmetry => 14,
		DraftKind.Title => 16, DraftKind.SheetTitle => 26, DraftKind.Offset => 9, _ => 18
	};

	// Keep one editable FreeText and stable group IDs regardless of the number of rows.
	// Measure prefixes with the actual font so that a sign or a longer integer moves
	// the decimal column without extending the rule under a trailing note.
	private static double MeasureLevelRows(AnnotSpec item, Func<AnnotSpec, bool> measure)
	{
		var rows = new List<(AnnotSpec Label, double Prefix, double Number, double Width, double Height)>();
		int offset = 0;
		foreach (string line in item.Text!.Split('\n'))
		{
			AnnotSpec Measure(string text)
			{
				var label = new AnnotSpec { Type = "text", Draft = item.Draft, Text = text, FontSize = item.FontSize,
					FontFamily = item.FontFamily, Rotation = item.Rotation, Pts = [default, default] };
				if (item.TextRuns != null)
				{
					foreach (var run in item.TextRuns)
					{
						int start = Math.Max(offset, run.Start), stop = Math.Min(offset + text.Length, run.Start + run.Length);
						if (stop > start) (label.TextRuns ??= []).Add(run with { Start = start - offset, Length = stop - start });
					}
				}
				if (!measure(label)) throw new ArgumentException("Missing elevation glyphs.");
				return label;
			}
			if (string.IsNullOrWhiteSpace(line))
			{
				rows.Add((new AnnotSpec(), 0, 0, 0, item.FontSize * 1.4));
			}
			else
			{
				var label = Measure(line);
				double width = TextAnnotationGeometry.FrameWidth(label);
				int start = 0;
				while (start < line.Length && !char.IsDigit(line[start])) start++;
				int point = start;
				while (point < line.Length && char.IsDigit(line[point])) point++;
				int end = point;
				if (end < line.Length && line[end] is '.' or '．' or ',')
				{
					end++;
					while (end < line.Length && char.IsDigit(line[end])) end++;
				}
				double WidthTo(int count) => count == line.Length ? width : TextAnnotationGeometry.FrameWidth(Measure(line[..count]));
				rows.Add((label, WidthTo(point), WidthTo(end), width, TextAnnotationGeometry.FrameHeight(label)));
			}
			offset += line.Length + 1;
		}
		double column = rows.Max(r => r.Prefix), bottom = 0, widthAll = 0, rule = 0;
		item.TextOutline = [];
		foreach (var row in rows)
		{
			double left = column - row.Prefix;
			if (row.Label.TextOutline is { } contours)
			{
				var delta = AnnotationPlacement.Rotate(new(left / item.FontSize, bottom / item.FontSize), default, item.Rotation);
				foreach (var path in contours)
					item.TextOutline.Add(path.Select(p => p.Offset(delta.X, delta.Y)).ToList());
			}
			// Only the last row contributes the outside bottom margin. Preserve legacy spacing on edits.
			if (row.Label == rows[^1].Label) bottom += row.Height;
			else if (item.TextWrapLineScale == 1) bottom += item.FontSize;
			else bottom += row.Height - Math.Min(3, Math.Max(0, row.Height - item.FontSize * 1.12));
			widthAll = Math.Max(widthAll, left + row.Width);
			rule = Math.Max(rule, left + row.Number);
		}
		item.TextBoxWidth = item.TextContentWidth = widthAll;
		item.TextContentHeight = item.TextBoxHeight = bottom;
		return rule / Mm;
	}

	// Coordinates are in paper millimetres. Stretch changes the baseline only.
	// Text is measured by the reader before alignment, never by character count.
	public static List<AnnotSpec> Build(DraftLayout model, Func<AnnotSpec, bool> measure, IReadOnlyList<AnnotSpec>? source = null)
	{
		var (tool, origin, end, size, turn, fields) = model;
		if (!double.IsFinite(size) || size is < MinScale or > MaxScale || !double.IsFinite(model.Length) ||
			(model.EnlargedLevel && !tool.IsLevel) ||
			!double.IsFinite(model.DirectionAngle) || Math.Abs(model.DirectionAngle) > 360 ||
			fields.Length != tool.Fields.Length || (tool.Kind != DraftKind.Elevations && fields.Any(string.IsNullOrWhiteSpace)) ||
			((tool.Entrance || tool.FireDoor || tool.Kind == DraftKind.GridAxis) && fields[0].IndexOfAny(['\r','\n']) >= 0) ||
			source != null && (Read(source) is not { } original || original.EnlargedLevel != model.EnlargedLevel ||
				original.Tool.Kind != tool.Kind &&
				!(tool.TriangleLevel && original.Tool.TriangleLevel && source.Count == 2)))
			throw new ArgumentException("Invalid symbol parameters.");
		double scale = model.DrawingScale;
		double unit = Mm * scale;
		var to = AnnotationPlacement.Rotate(end, origin, -turn);
		double dx = (to.X - origin.X) / unit, dy = (to.Y - origin.Y) / unit;
		double len = model.Length / unit;
		var constrained = Constrain(model);
		// The minimum user-picked span is independent of the elevation marker's nominal size.
		if (tool.Variable && (model.Length / (Mm * size) + .001 < Minimum(tool.Kind) ||
			Math.Abs(constrained.End.X-end.X) + Math.Abs(constrained.End.Y-end.Y) > .001))
			throw new ArgumentException("Span too short.");
		var list = new List<AnnotSpec>();
		string group = source?[0].GroupId ?? Guid.NewGuid().ToString("N");
		var zero = new PdfPoint(0, 0);
		PdfPoint Page(PdfPoint p) => AnnotationPlacement.Rotate(origin.Offset(p.X * unit, p.Y * unit), origin, turn);
		AnnotSpec Part(string type, double weight, int field = -1)
		{
			var prior = source != null && list.Count < source.Count ? source[list.Count] : null;
			if (source != null && (prior?.Type != type || prior.Draft?.Field != field))
				throw new ArgumentException("Group structure changed.");
			var item = new AnnotSpec
			{
				Id = prior?.Id ?? Guid.NewGuid().ToString(), GroupId = group, Type = type, Subject = tool.Name,
				Color = prior?.Color ?? (field >= 0 ? TextInk : Ink),
				Thickness = prior == null ? weight * unit : prior.Thickness * size / source![0].Draft!.Scale,
				Draft = new(tool.Kind, list.Count, field)
			};
			list.Add(item);
			return item;
		}
		void Stroke(double weight, params PdfPoint[] points)
		{
			var item = Part(points.Length == 2 ? "line" : "polyline", weight);
			item.Pts = points.Select(Page).ToList();
		}
		// Keep the marker on the first vertex of the same line, including after ungrouping.
		void StartMarker(ArrowStyles style, double length, double halfWidth)
		{
			var stroke = list[^1];
			stroke.ArrowTail = style;
			stroke.ImportedPolylineStroke = new(LineStyles.Solid, [],
				new(style, style == ArrowStyles.FilledCircle ? "Circle" : "ClosedArrow", length * unit / 7.8, stroke.Color)
					{ HalfWidthPoints = halfWidth * unit },
				new(ArrowStyles.None, "None", 0, 0), stroke.Color);
		}
		void Shape(string type, bool filled, double weight, params PdfPoint[] points)
		{
			var item = Part(type, weight);
			item.Pts = points.Select(Page).ToList();
			if (filled) { item.FillStyle = FillStyles.Solid; item.FillColor = item.Color; }
		}
		void Circle(double x, double y, double radius, bool fill = false, double weight = .22) =>
			Shape("ellipse", fill, weight, new(x - radius, y - radius), new(x + radius, y + radius));
		void Solid(params PdfPoint[] points) => Shape("polygon", true, .14, points);
		bool stacked = tool.SupportsLevelRows && (tool.Kind == DraftKind.MultilineLevel || fields[0].IndexOfAny(['\r','\n']) >= 0 ||
			(source == null || source.Any(p => p.Type == "text" && p.TextWrapLineScale == 1)));
		double Label(int field, double x, double y, double height = 3.5, int horizontal = 1, int vertical = 1, double maxWidth = 0, double angle = 0)
		{
			var prior = source != null && list.Count < source.Count ? source[list.Count] : null;
			var item = Part("text", .18, field);
			item.Text = stacked ? fields[field].ReplaceLineEndings("\n") : fields[field];
			item.TextWrapLineScale = prior?.TextWrapLineScale ?? (tool.IsLevel || tool.Entrance ? 1 : 0);
			item.FontFamily = prior?.FontFamily ?? (tool.IsLevel || tool.Entrance ? LevelFont : tool.FireDoor || tool.StraightArrow || tool.Kind is DraftKind.Detail or DraftKind.Elevations or DraftKind.GridAxis ? "FangSong" : "SimHei");
			// Measure at 100% so the text margins and ink scale together. The outline is in em units.
			double priorScale = source == null ? 1 : source[0].Draft!.Scale * model.BaseScale;
			// The requested 10 pt already includes the 100% marker baseline.
			double defaultFont = tool.IsLevel || tool.Entrance ? LevelFontSize / model.BaseScale : height * Mm;
			item.FontSize = Math.Clamp(prior == null ? defaultFont : prior.FontSize / priorScale, .1, 288);
			item.TextFrame = prior?.TextFrame ?? false;
			if (prior != null && prior.Text == item.Text)
				item.TextRuns = prior.TextRuns?.Select(r => r with { FontSize = Math.Clamp(r.FontSize / priorScale, .1, 288) }).ToList();
			item.TextAlignment = horizontal;
			item.TextVerticalAlignment = vertical;
			item.Rotation = turn + angle;
			item.Pts = [origin, origin];
			double? ruleWidth = stacked ? MeasureLevelRows(item, measure) : null;
			if (tool.Kind == DraftKind.Elevations && string.IsNullOrWhiteSpace(item.Text))
			{
				// A blank FreeText with an empty appearance preserves the four field IDs across undo and reopen.
				item.Text = "";
				item.TextFrame = false;
				item.TextRuns = null;
				item.TextOutline = [];
				// A larger custom font must not trigger glyph fitting for a blank field.
				double placeholder = Math.Min(item.FontSize, height * Mm);
				item.TextContentWidth = item.TextBoxWidth = placeholder;
				item.TextContentHeight = item.TextBoxHeight = placeholder;
			}
			else if (!stacked && !measure(item)) throw new ArgumentException("Missing label glyphs.");
			double width = TextAnnotationGeometry.FrameWidth(item) / Mm;
			if (maxWidth > 0 && width > maxWidth)
			{
				double oldSize = item.FontSize;
				item.FontSize = Math.Max(4, item.FontSize * (maxWidth * Mm - 4) / Math.Max(1, width * Mm - 4));
				item.TextRuns = item.TextRuns?.Select(r => r with { FontSize = Math.Max(4, r.FontSize * item.FontSize / oldSize) }).ToList();
				if (!measure(item)) throw new ArgumentException("Missing label glyphs.");
				width = TextAnnotationGeometry.FrameWidth(item) / Mm;
				if (width > maxWidth + .5) throw new ArgumentException("Text exceeds the available space.");
			}
			double h = TextAnnotationGeometry.FrameHeight(item) / Mm;
			item.FontSize *= scale;
			item.TextContentWidth *= scale;
			item.TextContentHeight *= scale;
			item.TextBoxWidth *= scale;
			item.TextBoxHeight *= scale;
			if (item.TextRuns != null)
				item.TextRuns = item.TextRuns.Select(r => r with { FontSize = Math.Clamp(r.FontSize * scale, 4, 288) }).ToList();
			double left = x - width * horizontal / 2, top = y - h * vertical / 2;
			// Align the visible strokes of the title and ratio, not their different font margins.
			if (tool.Kind == DraftKind.Detail && field > 0 && item.TextOutline is { Count: > 0 } contours)
			{
				double bottom = contours.SelectMany(c => c).Max(p => AnnotationPlacement.Rotate(p, zero, -turn).Y);
				top = y - bottom * item.FontSize / unit;
			}
			TextAnnotationGeometry.PlaceFrameAtOrigin(item, Page(AnnotationPlacement.Rotate(new(left, top), new(x,y), angle)));
			return ruleWidth ?? width;
		}
		void Index(double x, double y, bool title = false)
		{
			double r = title ? 6.5 : 5;
			Circle(x, y, r);
			Stroke(.18, new(x - r, y), new(x + r, y));
			Label(0, x, y - r * .43, 3.1, maxWidth: 1.63 * r);
			Label(1, x, y + r * .43, title ? 2.1 : 2.7, maxWidth: 1.63 * r);
		}
		int side = dx < 0 ? -1 : 1;
		switch (tool.Kind)
		{
			case DraftKind.CenterLevel:
			case DraftKind.SolidCenterLevel:
			{
				// Old groups use three objects. Keep their IDs and let the last line close the V.
				if (source?.Count == 3)
				{
					Stroke(.2, new(-3,-3), zero, new(3,-3));
					Label(0,0,-3,vertical:2);
					Stroke(.2, new(-3,-3), new(3,-3));
				}
				else
				{
					Shape("polygon", tool.Kind == DraftKind.SolidCenterLevel, .2, zero, new(3,-3), new(-3,-3));
					Label(0,0,-3,vertical:2);
				}
				break;
			}
			case DraftKind.MultilineLevel:
			case DraftKind.Level:
			case DraftKind.Outdoor:
			case DraftKind.Slab:
			case DraftKind.Offset:
			{
				double y = tool.Kind == DraftKind.Offset ? dy : -3;
				double x = tool.Kind == DraftKind.Offset ? dx : 5.5;
				if (tool.Kind == DraftKind.Outdoor) Solid(zero, new(3,-3), new(-3,-3));
				else Stroke(.2, new(-3,-3), zero, new(3,-3), new(-3,-3));
				if (tool.Kind == DraftKind.Slab) Stroke(.2, new(-6,0), new(6,0));
				if (tool.Kind == DraftKind.Offset) Stroke(.2, zero, new(0,y));
				if (stacked)
				{
					const double left = 2.7;
					double rule = Label(0, left, y, horizontal: 0, vertical: 2);
					Stroke(.2, new(-3,y), new(left + rule,y));
					break;
				}
				double width = Label(0, x, y, vertical: 2);
				Stroke(.2, new(Math.Min(tool.Kind == DraftKind.Offset ? 0 : -3, x - width/2),y),
					new(Math.Max(tool.Kind == DraftKind.Offset ? 0 : 3, x + width/2),y));
				break;
			}
			case DraftKind.Spot:
				Stroke(.52, new(-1.5,0), new(1.5,0));
				Stroke(.52, new(0,-1.5), new(0,1.5));
				Label(0,0,-1.6,vertical:2);
				break;
			case DraftKind.Detail:
			{
				Circle(0,0,7,false,.5);
				Label(0,0,0,10,maxWidth:11);
				double w = Label(1,9,7,8.5,0,2);
				Label(2,9+w,7,4.1,0,2);
				break;
			}
			case DraftKind.SheetTitle:
			{
				Index(0,0,true);
				double middle = side*(len+6.5)/2;
				Label(2,middle,0,4,vertical:2,maxWidth:len-6.5);
				Label(3,middle,0,3,vertical:0,maxWidth:len-6.5);
				Stroke(.2, new(side*6.5,0), new(side*len,0));
				break;
			}
			case DraftKind.Title:
			{
				double left = Math.Min(0,dx);
				Label(0,left,-.5,5.5,0,2,len);
				Stroke(.8,zero,new(dx,0));
				Label(1,left+len+2,-.5,3.5,0,2);
				break;
			}
			case DraftKind.SiteEntrance:
			case DraftKind.BuildingEntrance:
			{
				// Keep a common base width. Its perpendicular bisector halves the 60° or 120° apex.
				double halfBase = 8 / Math.Sqrt(3);
				double height = halfBase / Math.Tan(tool.Kind == DraftKind.SiteEntrance ? Math.PI/6 : Math.PI/3);
				double angle = Math.IEEERemainder(model.DirectionAngle, 360);
				PdfPoint Facing(double x, double y) => AnnotationPlacement.Rotate(new(x,y), zero, angle);
				Solid(zero, Facing(halfBase,height), Facing(-halfBase,height));
				var center = Facing(0, height + .15);
				// Keep the caption on the outside even when the entrance points down.
				bool flip = Math.Abs(angle) > 90;
				Label(0,center.X,center.Y,vertical:flip ? 2 : 0,angle:flip ? angle - Math.CopySign(180,angle) : angle);
				break;
			}
			case DraftKind.Accessibility:
			{
				// 16 mm transparent ring. The two closed contours keep the wheel opening,
				// elbow and round foot independent of a reader's line caps and joins.
				Circle(0,0,7.52,false,.96);
				Circle(-1.06,-4.72,.84,true,.08);
				AnnotationCurveSegment Arc(int edge,double x1,double y1,double x2,double y2) =>
					new(edge,Page(new(x1,y1)),Page(new(x2,y2)));
				Shape("polygon",true,.055, new(-2.34,-1.63),new(-4.48,1.46),new(-1.18,4.77),new(2.13,1.58),
					new(1.53,1.58),new(-1.18,4.16),new(-3.87,1.46),new(-2.22,-1.00));
				list[^1].CurveSegments = [
					Arc(0,-3.59,-1.15,-4.48,.05), Arc(1,-4.48,3.29,-3.01,4.77), Arc(2,.61,4.77,2.07,3.36),
					Arc(4,1.47,3.02,.30,4.16), Arc(5,-2.67,4.16,-3.87,2.95), Arc(6,-3.87,.36,-3.20,-.60)];
				Shape("polygon",true,.055, new(-2.23,-2.66),new(-.52,-2.98),new(-.30,-1.77),new(1.53,-1.77),
					new(1.53,-1.05),new(-.15,-1.05),new(.02,.07),new(2.74,.07),new(3.32,.46),new(4.48,3.75),
					new(3.39,4.15),new(2.44,1.47),new(2.21,1.30),new(-1.03,1.30),new(-1.60,.81));
				list[^1].CurveSegments = [
					Arc(0,-2.43,-3.83,-.73,-4.14), Arc(3,2.00,-1.77,2.00,-1.05), Arc(7,3.03,.07,3.23,.19),
					Arc(9,4.73,4.48,3.65,4.88), Arc(11,2.40,1.36,2.33,1.30), Arc(13,-1.34,1.30,-1.55,1.14)];
				break;
			}
			case DraftKind.SingleFireDoor:
			case DraftKind.DoubleFireDoor:
			{
				// Measure the opening jamb to jamb. The two 45° cubics are tangent
				// at their common midpoint, and opposite leaves meet exactly at midspan.
				double angle = model.FacingDegrees;
				int leaves = tool.Kind == DraftKind.SingleFireDoor ? 1 : 2;
				const double thickness = .5;
				const double lineWidth = .3;
				double radius = len/leaves - thickness;
				double control = radius * 4 / 3 * Math.Tan(Math.PI/16);
				double diagonal = radius / Math.Sqrt(2), offset = control / Math.Sqrt(2);
				for (int i = 0; i < leaves; i++)
				{
					PdfPoint Leaf(double x,double y) => AnnotationPlacement.Rotate(new(i == 0 ? x : len-x, y), zero, angle);
					Shape("polygon",false,lineWidth,Leaf(0,0),Leaf(0,-radius),Leaf(thickness,-radius),Leaf(thickness,0));
					double mid = thickness + diagonal;
					Stroke(lineWidth,Leaf(thickness,-radius),Leaf(mid,-diagonal),Leaf(thickness + radius,0));
					list[^1].CurveSegments = [
						new(0, Page(Leaf(thickness+control,-radius)), Page(Leaf(mid-offset,-diagonal-offset))),
						new(1, Page(Leaf(mid+offset,-diagonal+offset)), Page(Leaf(thickness+radius,-control)))];
				}
				var center = AnnotationPlacement.Rotate(new(len/2,1.3),zero,angle);
				bool flip = Math.Abs(angle) > 90;
				Label(0,center.X,center.Y,3.7,vertical:flip ? 2 : 0,angle:flip ? angle - Math.CopySign(180,angle) : angle);
				break;
			}
			case DraftKind.GridAxis:
			{
				const double radius = 5;
				Circle(0,0,radius,false,.18);
				Stroke(.18,new(radius*dx/len,radius*dy/len),new(dx,dy));
				Label(0,0,0,9.25,maxWidth:9);
				break;
			}
			case DraftKind.North:
			{
				PdfPoint North(double x, double y) => AnnotationPlacement.Rotate(new(x,y), zero, model.DirectionAngle);
				Circle(0,0,12);
				Solid(North(0,-12),North(-1.5,11.9),North(1.5,11.9));
				var label = North(0,-16.5);
				Label(0,label.X,label.Y,5,maxWidth:8);
				break;
			}
			case DraftKind.Elevations:
			{
				// The diamond is circumscribed about the circle. Each solid corner
				// shares both tangency points with the X and a quarter-circle arc.
				const double radius = 6;
				double a = radius / Math.Sqrt(2);
				double k = a * 4 / 3 * Math.Tan(Math.PI / 8);
				Circle(0,0,radius,false,.08);
				PdfPoint Facing(double x,double y) => AnnotationPlacement.Rotate(new(x,y),zero,model.DirectionAngle);
				Stroke(.09,Facing(-a,-a),Facing(a,a));
				Stroke(.09,Facing(-a,a),Facing(a,-a));
				for (int i = 0; i < 4; i++)
				{
					PdfPoint R(double x,double y) => AnnotationPlacement.Rotate(new(x,y),zero,model.DirectionAngle + 90*i);
					Shape("polygon",!string.IsNullOrWhiteSpace(fields[i]),.08,R(-a,-a),R(a,-a),R(0,-2*a));
					list[^1].CurveSegments = [new(0,Page(R(-a+k,-a-k)),Page(R(a-k,-a-k)))];
					var p = R(0,-3.1);
					Label(i,p.X,p.Y,3.15,maxWidth:4.5);
				}
				break;
			}
			case DraftKind.Section:
			case DraftKind.Break:
			case DraftKind.Symmetry:
			{
				var d = new PdfPoint(dx/len,dy/len);
				PdfPoint P(double t,double n=0) => new(d.X*t - d.Y*n, d.Y*t + d.X*n);
				if (tool.Kind == DraftKind.Break)
				{
					double c = len/2;
					Stroke(.2,zero,P(c-1.8),P(c-.6,-2.2),P(c+.6,2.2),P(c+1.8));
					Stroke(.2,P(c+1.8),P(len));
				}
				else if (tool.Kind == DraftKind.Symmetry)
				{
					Stroke(.2,zero,P(len));
					list[^1].LineStyle = LineStyles.LongDashDot;
					foreach (double t in new[] { 2, 4, len-4, len-2 }) Stroke(.22,P(t,-4),P(t,4));
				}
				else
				{
					foreach (double t in new[] { 0d, len })
					{
						Stroke(.6,P(t == 0 ? 9 : len-9),P(t),P(t,6));
						var p = P(t,10);
						Label(0,p.X,p.Y,4,maxWidth:7);
					}
				}
				break;
			}
			case DraftKind.SectionIndex:
				Stroke(.25,zero,new(side*(len-5),0));
				Stroke(.65,new(0,-1.4),new(5*side,-1.4));
				Index(side*len,0);
				break;
			case DraftKind.CornerIndex:
			case DraftKind.DetailIndex:
			{
				bool corner = tool.Kind == DraftKind.CornerIndex;
				double x = dx;
				double knee = corner ? 0 : x*.37;
				Stroke(.21,zero,new(knee,dy),new(x-side*5,dy));
				if (corner) Stroke(.65,new(-side*1.3,0),new(-side*1.3,Math.CopySign(5,dy)));
				Index(x,dy);
				break;
			}
			case DraftKind.HalfArrow:
			case DraftKind.FullArrow:
			{
				// The first pick is always the tip. Keep the lettering readable
				// when the user reverses the line, including near-vertical arrows.
				double ux = dx/len, uy = dy/len;
				bool reverse = Math.Abs(ux) < 1e-8 ? uy > 0 : ux < 0;
				double nx = reverse ? uy : -uy, ny = reverse ? -ux : ux;
				double angle = Math.Atan2(-nx,ny) * 180 / Math.PI;
				PdfPoint Along(double t, double normal) => new(t*ux+normal*nx,t*uy+normal*ny);
				Stroke(.14,zero,new(dx,dy));
				bool half = tool.Kind == DraftKind.HalfArrow;
				if (source?.Count == 4) // Previous sheets have a separate polygon with its own ID.
					Shape("polygon",true,.09,zero,Along(4,-.56),Along(4,half ? 0 : .56));
				else
					StartMarker(half ? ArrowStyles.Half : ArrowStyles.Full, 4, half && reverse ? -.56 : .56);
				for (int field = 0; field < 2; field++)
				{
					var center = Along(len/2,field == 0 ? -.45 : .45);
					Label(field,center.X,center.Y,4.3,1,field == 0 ? 2 : 0,len-9,angle);
				}
				break;
			}
			case DraftKind.ArrowNote:
			case DraftKind.DotNote:
			{
				int align = side == 1 ? 2 : 0;
				double x = dx;
				double shelf = Math.Abs(x)-4;
				// Keep the original text-first order for legacy four-member groups.
				bool legacy = source?.Count == 4;
				if (!legacy)
				{
					Stroke(.2,zero,new(0,dy),new(x,dy));
					if (tool.Kind == DraftKind.DotNote) StartMarker(ArrowStyles.FilledCircle, 1.1, .55);
					else StartMarker(ArrowStyles.Full, 3, .46);
				}
				double width = Math.Max(Label(0,x,dy,3.5,align,2,shelf),Label(1,x,dy,3.5,align,0,shelf));
				var elbow = new PdfPoint(side*Math.Max(3, Math.Min(Math.Abs(x)*.35, Math.Abs(x)-width-1)),dy);
				if (!legacy)
				{
					list[0].Pts[1] = Page(elbow);
					break;
				}
				Stroke(.2,zero,elbow,new(x,dy));
				if (tool.Kind == DraftKind.DotNote) Circle(0,0,.55,true);
				else
				{
					double n = Math.Sqrt(elbow.X*elbow.X + dy*dy);
					double u = elbow.X/n, v = dy/n;
					Solid(zero,new(u*3-v*.46,v*3+u*.46),new(u*3+v*.46,v*3-u*.46));
				}
				break;
			}
		}
		if (source != null && list.Count != source.Count) throw new ArgumentException("Group structure changed.");
		var first = list[0];
		first.Draft = first.Draft! with { Scale = size, EnlargedLevel = model.EnlargedLevel,
			Turn = turn, Count = list.Count, NorthAngle = model.DirectionAngle,
			AnchorOffset = new(origin.X - first.Pts[0].X,origin.Y - first.Pts[0].Y),
			Span = new(end.X-origin.X,end.Y-origin.Y) };
		return list;
	}
}
