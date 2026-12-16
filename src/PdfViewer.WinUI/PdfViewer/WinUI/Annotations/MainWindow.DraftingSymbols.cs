using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.Services.Annotations;
using PdfViewer.WinUI.Dialogs;
using Point = Windows.Foundation.Point;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private readonly List<ToggleButton> _draftButtons = new();
	private PdfPoint? _draftStart;
	private int _draftPage = -1;
	private Button? _draftProperties;
	private DraftStretch? _draftStretch;
	private readonly Dictionary<(string? Text, string Font, double Size, double Turn, int Index), (double Width, double Height, List<List<PdfPoint>> Glyphs)> _draftMetrics = new();
	private sealed record DraftStretch(DraftLayout Layout, AnnotSpec[] Members, bool FromStart, PdfPoint? RotateFrom = null);
	private static string DraftText(string zh, string en) => UiText.CurrentLanguage == "en-US" ? en : zh;
	private static string DraftName(DraftTool tool) => tool.Kind == DraftKind.MultilineLevel
		? DraftText("建筑标高", "Elevation") : DraftText(tool.Name, tool.English);

	private static (string Zh,string En) DraftCategory(DraftTool tool) => tool.Kind switch
	{
		_ when tool.IsLevel => ("标高","Levels"),
		DraftKind.Detail or DraftKind.Title or DraftKind.SheetTitle => ("图名","Titles"),
		DraftKind.Elevations or DraftKind.SectionIndex or DraftKind.DetailIndex or DraftKind.CornerIndex => ("索引","Refs"),
		DraftKind.SiteEntrance or DraftKind.BuildingEntrance or DraftKind.North or DraftKind.Accessibility => ("总图","Site"),
		DraftKind.SingleFireDoor or DraftKind.DoubleFireDoor => ("门窗","Doors"),
		DraftKind.GridAxis or DraftKind.Section or DraftKind.Break or DraftKind.Symmetry => ("图线","Lines"),
		DraftKind.ArrowNote or DraftKind.DotNote or DraftKind.HalfArrow or DraftKind.FullArrow => ("引注","Notes"),
		_ => throw new ArgumentOutOfRangeException(nameof(tool))
	};

	private ScrollViewer CreateDraftToolbar()
	{
		static void OrientDivider(Border divider, Orientation orientation)
		{
			bool vertical = orientation == Orientation.Vertical;
			divider.Width = vertical ? 24 : 1;
			divider.Height = vertical ? 1 : 22;
			divider.Margin = vertical ? new Thickness(0,0,0,3) : new Thickness(0,0,3,0);
		}

		// Wrap complete categories first. A strip can itself wrap on very small docks.
		var panel = new ToolbarFlowPanel { Orientation = Orientation.Vertical, Spacing = 4, Padding = new Thickness(2), BalancePair = true };
		foreach (var group in DraftingSymbols.ToolbarTools.GroupBy(DraftCategory))
		{
			var caption = DraftText(group.Key.Zh,group.Key.En);
			var strip = new ToolbarFlowPanel { Orientation = panel.Orientation, Spacing = 1 };
			AutomationProperties.SetName(strip, caption);
			if (panel.Children.Count > 0)
			{
				var divider = ToolbarElement<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
					"Background='{ThemeResource DividerColor}' HorizontalAlignment='Center' VerticalAlignment='Center' IsHitTestVisible='False'/>");
				OrientDivider(divider, panel.Orientation);
				strip.Children.Add(divider);
			}
			foreach (var tool in group)
			{
				var button = new ToggleButton { Tag = tool.Key, Content = DraftIcon(tool.Kind) };
				SizeToolbarIconButton(button);
				AutomationProperties.SetName(button, DraftName(tool));
				ToolTipService.SetToolTip(button, caption + "  ·  " + DraftName(tool) + "\n" + (tool.SupportsLevelRows
					? DraftText("单击放置，双击编辑，回车增加标高行", "Click to place. Double-click to edit and press Enter to add rows.")
					: tool.FireDoor
					? DraftText("依次点门洞两端，双击修改门编号和宽度", "Pick both jambs. Double-click to edit the mark and width.")
					: tool.Kind == DraftKind.GridAxis
					? DraftText("先点圆心再点轴线末端，拖动旋转手柄可保持长度", "Pick center, then endpoint. Drag the rotation handle to preserve the span.")
					: tool.Rotatable
					? DraftText("单击放置，拖动手柄旋转，双击输入角度", "Click to place, drag to rotate, double-click to set the angle.")
					: tool.StraightArrow
					? DraftText("先点箭尖，再点线尾，双击改上下文字", "Pick tip, then tail. Double-click to edit both labels")
					: tool.Variable
					? DraftText("两点定位，选中后拖动端点", "Pick two points, then drag either end")
					: DraftText("单击放置，双击编辑", "Click to place, double-click to edit")));
				button.Click += AnnotTool_Click;
				strip.Children.Add(button);
				_draftButtons.Add(button);
			}
			panel.Children.Add(strip);
		}
		panel.RegisterPropertyChangedCallback(ToolbarFlowPanel.OrientationProperty,(_,_) =>
		{
			foreach (var strip in panel.Children.OfType<ToolbarFlowPanel>())
			{
				strip.Orientation = panel.Orientation;
				if (strip.Children.FirstOrDefault() is Border divider)
					OrientDivider(divider, panel.Orientation);
			}
		});
		var bar = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, ZoomMode = ZoomMode.Disabled };
		AutomationProperties.SetName(bar, DraftText("标注工具箱", "Architectural symbols"));
		TopToolbarDock.Children.Add(bar);
		_draftProperties = new Button { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch };
		_draftProperties.Click += (_, _) =>
		{
			if (_selSpec is { } selected) RunWindowCommand(() => EditDraftAsync(selected));
		};
		AnnoPropsBlock.Children.Insert(0, _draftProperties);
		return bar;
	}

	// Original 24-unit construction drawings. The second stroke follows the shell theme.
	private static Canvas DraftIcon(DraftKind kind)
	{
		string inkColor = $"#{DraftingSymbols.Ink & 0xffffff:X6}";
		if (kind == DraftKind.Accessibility)
			return ToolbarElement<Canvas>($"<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'>" +
				$"<Path Fill='Transparent' Stroke='{inkColor}' StrokeThickness='1.6' Data='M1.4,12 A10.6,10.6 0 1 0 22.6,12 A10.6,10.6 0 1 0 1.4,12 Z'/>" +
				$"<Path Stroke='{inkColor}' StrokeThickness='1.3' Data='M8.6,10 A4.45,4.45 0 1 0 14.9,14.6'/>" +
				$"<Path Fill='{inkColor}' Data='M9,5.35 A1.45,1.45 0 1 0 11.9,5.35 A1.45,1.45 0 1 0 9,5.35'/>" +
				$"<Path Stroke='{inkColor}' StrokeThickness='2' StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Data='M10,8.05 L10.95,12.85 H15.7 L17.4,17 M10.4,9.75 H14.3'/></Canvas>");
		if (kind is DraftKind.SiteEntrance or DraftKind.BuildingEntrance)
		{
			string triangle = kind == DraftKind.SiteEntrance ? "M12,1 L21.24,17 2.76,17 Z" : "M12,11.67 L21.24,17 2.76,17 Z";
			return ToolbarElement<Canvas>($"<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'>" +
				$"<Path Stroke='{inkColor}' StrokeThickness='.4' Fill='{inkColor}' Data='{triangle}'/>" +
				"<Path Stroke='{ThemeResource PanelFg}' StrokeThickness='1.8' Data='M4,21 H8 M10,21 H14 M16,21 H20'/></Canvas>");
		}
		if (kind is DraftKind.CenterLevel or DraftKind.SolidCenterLevel)
		{
			string fill = kind == DraftKind.SolidCenterLevel ? inkColor : "Transparent";
			return ToolbarElement<Canvas>($"<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'>" +
				$"<Path Fill='{fill}' Stroke='{inkColor}' StrokeThickness='1.6' StrokeLineJoin='Round' Data='M3,10 H21 L12,19 Z'/>" +
				"<Path Stroke='{ThemeResource PanelFg}' StrokeThickness='1.4' Data='M6,6 H18'/></Canvas>");
		}
		if (kind is DraftKind.HalfArrow or DraftKind.FullArrow)
		{
			string head = kind == DraftKind.HalfArrow ? "M1,12 L9,8 V12 Z" : "M1,12 L9,8 V16 Z";
			return ToolbarElement<Canvas>($"<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'>" +
				$"<Path Fill='{inkColor}' Data='{head}'/><Path Stroke='{inkColor}' StrokeThickness='1.4' Data='M3,12 H23'/>" +
				"<Path Stroke='{ThemeResource PanelFg}' StrokeThickness='1.25' Data='M11,8 H18 M14,3 V8 M14,5 H17 M11,16 H18 M14,16 V21 M15,18 L17,20'/></Canvas>");
		}
		if (kind == DraftKind.Elevations)
			return ToolbarElement<Canvas>("<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'>" +
				$"<Path Fill='{inkColor}' Stroke='{inkColor}' StrokeThickness='.8' Data='F0 M12,.7 L23.3,12 12,23.3 .7,12 Z M4,12 A8,8 0 1 0 20,12 A8,8 0 1 0 4,12 Z'/>" +
				$"<Path Stroke='{inkColor}' StrokeThickness='1.1' Data='M6.35,6.35 L17.65,17.65 M6.35,17.65 L17.65,6.35'/>" +
				"<Path Stroke='{ThemeResource PanelFg}' StrokeThickness='1.4' Data='M11,7.5 H13 M11,16.5 H13 M7.5,11 V13 M16.5,11 V13'/></Canvas>");
		const string bubble = "M13,8 A5,5 0 1 0 23,8 A5,5 0 1 0 13,8 M13,8 H23";
		const string digit = "M17,5 L18,4 V7 M17,10 H19";
		var (line, ink) = kind switch
		{
			DraftKind.Level => ("M2,12 H22 M2,12 L7,17 12,12 Z", "M12,8 H21 M2,18 H7"),
			DraftKind.Outdoor => ("M2,12 H22 M2,12 L7,17 12,12 Z M4,13 H10 M5,14 H9 M6,15 H8", "M12,8 H21"),
			DraftKind.Slab => ("M2,11 H22 M2,11 L7,16 12,11 Z", "M12,7 H21 M1,16 H15 M1,19 H15"),
			DraftKind.Offset => ("M1,12 H11 L6,17 Z M6,17 V8 H22", "M11,5 H21"),
			DraftKind.Spot => ("M5,16 H19 M12,10 V22", "M6,6 H18"),
			DraftKind.Detail => ("M1,12 A5.5,5.5 0 1 0 12,12 A5.5,5.5 0 1 0 1,12", "M5,11 L6.5,9 V15 M5,15 H8 M14,17 L16.5,10 19,17 M15,14 H18 M20,17 H23"),
			DraftKind.SheetTitle => ("M1,12 A5,5 0 1 0 11,12 A5,5 0 1 0 1,12 M1,12 H23", "M5,9 H7 M5,15 H7 M13,8 H22 M14,16 H20"),
			DraftKind.SingleFireDoor => ("M4,16 V3 H6 V16 Z M6,3 A13,13 0 0 1 19,16", "M3,20 H8 M10,20 H14 M16,20 H21"),
			DraftKind.DoubleFireDoor => ("M1.5,16 V7 H3 V16 Z M21,16 V7 H22.5 V16 Z M3,7 A9,9 0 0 1 12,16 A9,9 0 0 1 21,7", "M3,20 H8 M10,20 H14 M16,20 H21"),
			DraftKind.GridAxis => ("M12,1 V9 M5.5,15.5 A6.5,6.5 0 1 0 18.5,15.5 A6.5,6.5 0 1 0 5.5,15.5", "M9.5,14 L12,12 V19 M9.5,19 H14.5"),
			DraftKind.North => ("M3,13 A9,9 0 1 0 21,13 A9,9 0 1 0 3,13", "M12,2 L8,19 12,16 16,19 Z M12,5 V16"),
			DraftKind.Title => ("M2,16 H16 M2,18 H16", "M4,13 L8,5 12,13 M6,10 H10 M16,10 H22 M17,13 H21"),
			DraftKind.Section => ("M8,2 H17 V8 M17,16 V22 H8", "M2,4 L4,2 V7 M2,19 L4,17 V22"),
			DraftKind.Break => ("M2,12 H9 L11,6 13,18 15,12 H22", "M2,9 V15 M22,9 V15"),
			DraftKind.Symmetry => ("M12,1 V8 M12,11 V13 M12,16 V23", "M5,4 H19 M5,7 H19 M5,17 H19 M5,20 H19"),
			DraftKind.SectionIndex => (bubble + " M1,8 H13 M1,5 H6", digit),
			DraftKind.DetailIndex => (bubble + " M2,21 L9,8 H13", digit),
			DraftKind.CornerIndex => (bubble + " M5,21 V8 H13 M2,16 V21", digit),
			DraftKind.ArrowNote => ("M2,21 L10,11 H23 M3,16 L2,21 7,19", "M13,7 H22 M13,15 H22"),
			_ => ("M3,20 L10,11 H23 M1,20 A2,2 0 1 0 5,20 A2,2 0 1 0 1,20", "M13,7 H22 M13,15 H22")
		};
		return ToolbarElement<Canvas>($"<Canvas xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='24' Height='24' IsHitTestVisible='False'><Path Data='{line}' Stroke='{inkColor}' StrokeThickness='1.65' StrokeLineJoin='Round'/><Path Data='{ink}' Stroke='{{ThemeResource PanelFg}}' StrokeThickness='1.35' StrokeLineJoin='Round'/></Canvas>");
	}

	private void SyncDraftTool(string? tool)
	{
		_draftStart = null;
		_draftMetrics.Clear();
		foreach (var button in _draftButtons) button.IsChecked = (string)button.Tag == tool;
		if (DraftingSymbols.Find(tool) is not { } draft) return;
		_draftPage = _page;
		SelectAnnot(null);
		Scroller.Focus(FocusState.Programmatic);
		TxtStatus.Text = DraftName(draft) + "  ·  100%  ·  " + (draft.StraightArrow
			? DraftText("先点箭尖，再点线尾，Shift 正交，Esc 取消", "Pick tip then tail, Shift constrains, Esc cancels")
			: draft.FireDoor
			? DraftText("依次点门洞两端，门扇向行进方向的左侧开启，Shift 正交", "Pick both jambs. The swing opens to the left of the picking direction. Shift constrains.")
			: draft.Kind == DraftKind.GridAxis
			? DraftText("先点轴号圆心，再点轴线末端，Shift 正交", "Pick bubble center, then grid endpoint. Shift constrains.")
			: draft.Entrance
			? DraftText("单击放置尖端，双击修改文字、朝向和大小", "Place the tip, double-click to edit label, direction and size")
			: draft.Variable
			? DraftText("单击起点和终点，Shift 正交，Esc 取消", "Pick both ends, Shift constrains, Esc cancels")
			: DraftText("单击放置，双击改字和大小", "Click to place, double-click to edit text and size"));
	}

	private DraftLayout DraftAt(DraftTool tool, PdfPoint point)
	{
		int turn = -(90 * (_doc?.GetPageRotation(_page) ?? 0) + NormRot());
		if (_draftPage != _page || _draftStart is not { } start) return DraftingSymbols.At(tool, point, turn: turn);
		if (DrawingShiftDown)
			point = Math.Abs(point.X-start.X) > Math.Abs(point.Y-start.Y) ? new(point.X,start.Y) : new(start.X,point.Y);
		return DraftingSymbols.SnapLength(DraftingSymbols.At(tool, start, point, turn));
	}

	private static bool MeasureDraftText(AnnotSpec item) => RegenerateText(item);

	private void PickDraft(DraftTool tool, PdfPoint point)
	{
		if (SignedDocumentEditingBlocked() || _pageEditInFlight) return;
		if (_draftPage != _page) SyncDraftTool(tool.Key);
		if (tool.Variable && _draftStart == null)
		{
			_draftStart = point;
			StampGhostLayer.Children.Clear();
			TxtStatus.Text = DraftName(tool) + (tool.StraightArrow
				? DraftText(" · 单击线尾，Esc 取消", " · Pick the tail, Esc cancels")
				: DraftText(" · 单击终点，Esc 取消", " · Pick the end point, Esc cancels"));
			return;
		}
		List<AnnotSpec> parts;
		try { parts = DraftingSymbols.Build(DraftAt(tool, point), MeasureDraftText); }
		catch (ArgumentException)
		{
			TxtStatus.Text = DraftText("请增大两点间距或检查所用字体。", "Increase the span or check the selected font.");
			return;
		}
		var session = _s;
		int page = _page, pos = AnnotsHere.Count;
		foreach (var part in parts) part.Author = _viewerPreferences.EffectiveAnnotationAuthor;
		var payload = AnnotationClipboard.Encode(parts);
		var ids = parts.Select(a => a.Id).ToHashSet();
		SetAnnotTool(null);
		SetCursorMode(CursorMode.Select);
		void Apply(bool add)
		{
			if (!session.AnnotsByPage.TryGetValue(page, out var list)) session.AnnotsByPage[page] = list = new();
			if (add) list.InsertRange(Math.Min(pos, list.Count), AnnotationClipboard.Decode(payload).Items);
			else list.RemoveAll(a => ids.Contains(a.Id));
			if (session == _s && _page == page)
			{
				SelectAnnotationSet(list.Where(a => ids.Contains(a.Id)));
				AfterAnnotChange();
			}
			RefreshMovedAnnotationThumbnail(session, page);
		}
		session.Undo.Push(new LambdaCommand(DraftName(tool), _ => Apply(true), _ => Apply(false)));
		Apply(true);
		ShowPointerAnnotationProperties();
		TxtStatus.Text = DraftName(tool) + DraftText(" · 已成组，双击编辑标注，Enter 重复", " · Grouped. Double-click to edit, Enter to repeat");
	}

	private void PreviewDraft(DraftLayout model, AnnotSpec[]? source = null)
	{
		StampGhostLayer.Children.Clear();
		StampGhostLayer.RenderTransform = AnnotLayer.RenderTransform;
		StampGhostLayer.Opacity = .78;
		List<AnnotSpec> parts;
		try
		{
			parts = DraftingSymbols.Build(model, item =>
			{
				if (item.TextRuns is { Count: > 0 }) return MeasureDraftText(item);
				var key = (item.Text, item.FontFamily, item.FontSize, item.Rotation, item.Draft!.Index);
				if (!_draftMetrics.TryGetValue(key, out var bounds))
				{
					var outline = FormattedTextOutlineProvider.Get(item);
					if (outline == null) return false;
					if (_draftMetrics.Count >= 64) _draftMetrics.Clear();
					_draftMetrics[key] = bounds = (outline.MaxX, outline.MaxY, TextContours(item,outline));
				}
				SetTextFrameDimensions(item,bounds.Width,bounds.Height);
				item.TextOutline = bounds.Glyphs;
				return true;
			}, source);
		}
		catch (ArgumentException) { return; }
		foreach (var item in parts)
		{
			if (item.Type is "text" or "ellipse")
			{
				FrameworkElement element;
				PdfPoint point;
				if (item.Type == "text")
				{
					if (item.TextOutline is not { Count: > 0 }) continue;
					element = CreateTextOutlineVisual(item, item.TextOutline, 96d/72);
					element.RenderTransform = new RotateTransform { Angle = item.Rotation };
					point = item.Pts[0];
				}
				else
				{
					var p = item.Pts[0]; var q = item.Pts[1];
					point = new(Math.Min(p.X,q.X),Math.Min(p.Y,q.Y));
					element = new Ellipse { Width = ViewportZoomMath.PtToDip(Math.Abs(p.X-q.X)), Height = ViewportZoomMath.PtToDip(Math.Abs(p.Y-q.Y)),
						Stroke = new SolidColorBrush(ToColor(item.Color)), StrokeThickness = ViewportZoomMath.PtToDip(item.Thickness),
						Fill = new SolidColorBrush(ToColor(item.FillColor)) };
				}
				Canvas.SetLeft(element, ViewportZoomMath.PtToDip(point.X));
				Canvas.SetTop(element, ViewportZoomMath.PtToDip(point.Y));
				StampGhostLayer.Children.Add(element);
			}
			else
			{
				AddCalloutPath(StampGhostLayer,item,AnnotationCurveGeometry.Sample(item),item.Type=="polygon",true,1,
					item.Type == "polygon" && item.HasFillContent);
				if (item.Arrow != ArrowStyles.None || item.ArrowTail != ArrowStyles.None)
					DrawArrow(item,1,StampGhostLayer);
			}
		}
		if (_draftStretch?.RotateFrom != null)
			TxtStatus.Text = $"{DraftName(model.Tool)}  ·  {model.FacingDegrees:0.##}°  ·  " + DraftText("Shift 每 15° 捕捉", "Shift snaps to 15°");
		else if (model.Tool.Variable && (_draftStart != null || _draftStretch != null))
			TxtStatus.Text = $"{DraftName(model.Tool)}  ·  {model.Millimetres:0} mm";
	}

	private static DraftLayout? DraftSelection(IEnumerable<AnnotSpec> items, out AnnotSpec[] ordered)
	{
		ordered = items.OrderBy(a => a.Draft?.Index ?? -1).ToArray();
		return DraftingSymbols.Read(ordered);
	}

	private void RefreshDraftProperties(List<AnnotSpec> selected)
	{
		if (_draftProperties == null) return;
		if (!AnnotationGroupEditActive && selected.Count is >= 2 and <= 32 && selected[0].Draft != null &&
			DraftSelection(selected, out _) is { } layout)
		{
			PropMarkupType.Text = DraftName(layout.Tool);
			_draftProperties.Visibility = Visibility.Visible;
			_draftProperties.IsEnabled = !selected.Any(a => a.Locked);
			_draftProperties.Content = DraftText("编辑标注", "Edit symbol") + "  ·  " + DraftName(layout.Tool) +
				(layout.Tool.Rotatable ? $"   {layout.FacingDegrees:0.##}°" : "");
		}
		else _draftProperties.Visibility = Visibility.Collapsed;
	}

	// Screen-sized stem beyond the tip, the top diamond corner or the far endpoint.
	private (PdfPoint Edge, PdfPoint Knob) DraftRotationGrip(DraftLayout model)
	{
		double radius = model.Tool.Kind == DraftKind.Elevations ? Math.Sqrt(2)*6*DraftingSymbols.Mm*model.Scale : model.Length;
		double angle = model.Turn + model.FacingDegrees + (model.Tool.FireDoor ? 90 : 0);
		PdfPoint At(double distance) => AnnotationPlacement.Rotate(model.Start.Offset(0,-distance),model.Start,angle);
		return (At(radius),At(radius + 21 / Math.Max(.01,_zoom)));
	}

	private void DrawDraftRotationGrip(DraftLayout model)
	{
		var (edge, knob) = DraftRotationGrip(model);
		double scale = 1 / Math.Max(.01,_zoom);
		const double dip = 96.0/72;
		var blue = new SolidColorBrush(Colors.DodgerBlue);
		AnnotLayer.Children.Add(new Line { X1 = edge.X*dip, Y1 = edge.Y*dip, X2 = knob.X*dip, Y2 = knob.Y*dip,
			Stroke = blue, StrokeThickness = scale, IsHitTestVisible = false, Tag = "hl-band:seladorn" });
		var icon = new Canvas { Width = 18, Height = 18, IsHitTestVisible = false, Tag = "hl-band:seladorn",
			RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale } };
		var white = new SolidColorBrush(Colors.White);
		icon.Children.Add(new Ellipse { Width = 18, Height = 18, Fill = blue, Stroke = white, StrokeThickness = 1 });
		var arc = new Polyline { Stroke = white, StrokeThickness = 1.6 };
		for (int i=0; i<=18; ++i)
		{
			double radians = (28+i*15) * Math.PI/180;
			arc.Points.Add(new Point(9+4.5*Math.Cos(radians),9+4.5*Math.Sin(radians)));
		}
		icon.Children.Add(arc);
		icon.Children.Add(new Polygon { Fill = white, Points = new PointCollection { new(9,7), new(14,7), new(13.5,2.5) } });
		Canvas.SetLeft(icon,knob.X*dip-9*scale);
		Canvas.SetTop(icon,knob.Y*dip-9*scale);
		AnnotLayer.Children.Add(icon);
	}

	private void DrawDraftGrips(List<AnnotSpec> selected)
	{
		if (AnnotationGroupEditActive || selected.Count is < 2 or > 32 || selected[0].Draft == null ||
			selected.Any(a => a.Locked) || DraftSelection(selected, out _) is not { } model) return;
		if (model.Tool.Rotatable) DrawDraftRotationGrip(model);
		if (!model.Tool.Variable) return;
		double r = 4.2 / Math.Max(.01, _zoom);
		foreach (var point in new[] { model.Start, model.End })
		{
			var grip = new Ellipse { Width = 2*r, Height = 2*r, StrokeThickness = r*.36, Stroke = new SolidColorBrush(Colors.DodgerBlue),
				Fill = new SolidColorBrush(Colors.White), IsHitTestVisible = false, Tag = "hl-band:seladorn" };
			Canvas.SetLeft(grip,ViewportZoomMath.PtToDip(point.X)-r);
			Canvas.SetTop(grip,ViewportZoomMath.PtToDip(point.Y)-r);
			AnnotLayer.Children.Add(grip);
		}
	}

	private bool BeginDraftStretch(Point position)
	{
		if (_selSpec?.Draft == null || AnnotationGroupEditActive || AnnotationControlDown() ||
			DraftSelection(GetSelectedAnnotationSet(), out var parts) is not { } model || parts.Any(a => a.Locked)) return false;
		var (x,y) = ToPagePt(position);
		var p = new PdfPoint(x,y);
		double tolerance = 8 / DrawingPixelsPerPoint;
		if (model.Tool.Rotatable && Distance(p,DraftRotationGrip(model).Knob) <= 7.5 / Math.Max(.01,_zoom))
		{
			_draftStretch = new(model,parts,false,p);
			_geomDrag = GeomDrag.Draft;
			return true;
		}
		if (!model.Tool.Variable || DrawingShiftDown) return false;
		bool first = Distance(model.Start,p) <= tolerance;
		if (!first && Distance(model.End,p) > tolerance) return false;
		_draftStretch = new(model, parts, first);
		_geomDrag = GeomDrag.Draft;
		return true;
	}

	private DraftLayout? StretchDraftAt(Point position, bool? snapAngle = null)
	{
		if (_draftStretch is not { } drag || !drag.Members.All(a => !a.Locked && AnnotsHere.Contains(a))) return null;
		var (x,y) = ToPagePt(position);
		if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
		if (drag.RotateFrom is { } initial)
		{
			var center = drag.Layout.Start;
			if (Distance(center,new(x,y))*DrawingPixelsPerPoint < 3) return drag.Layout;
			double delta = Math.Atan2(y-center.Y,x-center.X) - Math.Atan2(initial.Y-center.Y,initial.X-center.X);
			double angle = drag.Layout.FacingDegrees + delta*180/Math.PI;
			if (snapAngle ?? DrawingShiftDown) angle = Math.Round(angle/15,MidpointRounding.AwayFromZero)*15;
			return drag.Layout.WithFacing(Math.IEEERemainder(angle,360));
		}
		var other = drag.FromStart ? drag.Layout.End : drag.Layout.Start;
		if (DrawingShiftDown)
		{
			if (Math.Abs(x - other.X) > Math.Abs(y - other.Y)) y = other.Y;
			else x = other.X;
		}
		var moved = drag.FromStart ? drag.Layout with { Start = new(x,y) } : drag.Layout with { End = new(x,y) };
		if (Distance(drag.Layout.Start,moved.Start) + Distance(drag.Layout.End,moved.End) <= .01) return drag.Layout;
		return DraftingSymbols.SnapLength(DraftingSymbols.Constrain(moved, drag.FromStart), drag.FromStart);
	}

	private void EndDraftStretch(Point? point, bool? snapAngle = null)
	{
		var target = point is { } p ? StretchDraftAt(p,snapAngle) : null;
		var drag = _draftStretch;
		_draftStretch = null;
		_draftMetrics.Clear();
		_geomDrag = GeomDrag.None;
		_geometryControlPointer = null;
		StampGhostLayer.Children.Clear();
		if (drag != null && target != null &&
			(Distance(target.Start,drag.Layout.Start)+Distance(target.End,drag.Layout.End) > .01 ||
			Math.Abs(Math.IEEERemainder(target.FacingDegrees-drag.Layout.FacingDegrees,360)) > .0001))
			ChangeDraft(drag.Members,target);
	}

	private bool ChangeDraft(AnnotSpec[] members, DraftLayout model)
	{
		if (!AnnotationSetCanEdit(members) || members.Any(a => !AnnotsHere.Contains(a))) return false;
		List<AnnotSpec> next;
		try { next = DraftingSymbols.Build(model, MeasureDraftText, members); }
		catch (ArgumentException)
		{
			TxtStatus.Text = DraftText("请增大间距，或检查文字长度和组内图元。", "Increase the span or check the labels and group.");
			return false;
		}
		var session = _s;
		int page = _page;
		string before = AnnotationClipboard.Encode(members), after = AnnotationClipboard.Encode(next);
		void Apply(string payload)
		{
			if (!session.AnnotsByPage.TryGetValue(page, out var list)) return;
			var items = list.ToDictionary(a => a.Id);
			var changes = AnnotationClipboard.Decode(payload).Items;
			if (!changes.All(a => items.ContainsKey(a.Id))) return;
			foreach (var state in changes)
			{
				var current = items[state.Id];
				if (current.Draft?.Kind != state.Draft?.Kind ||
					(state.Draft?.Kind == DraftKind.Elevations && state.Type == "polygon"))
				{
					current.Subject = state.Subject;
					current.FillStyle = state.FillStyle;
					current.FillColor = state.FillColor;
					current.ExternalPattern = state.ExternalPattern;
				}
				if (state.ImportedPolylineStroke?.Start?.HalfWidthPoints != null)
				{
					current.ImportedPolylineStroke = state.ImportedPolylineStroke;
					current.ArrowTail = state.ArrowTail;
				}
				current.Draft = state.Draft;
				current.Thickness = state.Thickness;
				current.Pts = state.Pts;
				current.CurveSegments = state.CurveSegments;
				if (state.Type == "text")
				{
					RestoreText(current,CaptureText(state));
					current.Rotation = state.Rotation;
				}
			}
			if (_s == session && _page == page)
			{
				AfterAnnotChange();
				RefreshPropPanel();
			}
			RefreshMovedAnnotationThumbnail(session,page);
		}
		session.Undo.Push(new LambdaCommand(DraftText("编辑标注","Edit symbol"), _ => Apply(after), _ => Apply(before)));
		Apply(after);
		return true;
	}

	private async Task EditDraftAsync(AnnotSpec member)
	{
		if (string.IsNullOrEmpty(member.GroupId) || !AnnotsHere.Contains(member) || DialogHost.IsOpen ||
			DraftSelection(AnnotsHere.Where(a => a.GroupId == member.GroupId), out var parts) is not { } model ||
			!AnnotationSetCanEdit(parts)) return;
		var form = new StackPanel { Spacing = 10, MinWidth = 280 };
		bool levelRows = model.Tool.SupportsLevelRows;
		// WinUI discards line breaks when Text is assigned to a single-line box.
		var boxes = model.Tool.Fields.Select((f,i) => new TextBox { Header = DraftText(f.Name, f.English),
			AcceptsReturn = levelRows, MaxLength = levelRows ? Math.Max(2048, model.Values[i].Length) : 120,
			Text = levelRows ? model.Values[i].ReplaceLineEndings("\r\n") : model.Values[i], IsSpellCheckEnabled = false }).ToArray();
		if (model.Tool.IsLevel || model.Tool.Entrance)
		{
			boxes[0].FontFamily = new FontFamily(parts.First(a => a.Type == "text").FontFamily);
			boxes[0].FontSize = DraftingSymbols.LevelFontSize * 96 / 72;
		}
		if (levelRows)
		{
			var field = boxes[0];
			field.MinHeight = 92;
			field.MaxHeight = 240;
			field.TextWrapping = TextWrapping.NoWrap;
			ScrollViewer.SetVerticalScrollBarVisibility(field, ScrollBarVisibility.Auto);
			ScrollViewer.SetHorizontalScrollBarVisibility(field, ScrollBarVisibility.Auto);
		}
		foreach (var field in boxes) form.Children.Add(field);
		ComboBox? triangle = null;
		if (model.Tool.TriangleLevel && parts.Length == 2)
		{
			triangle = new ComboBox { Header = DraftText("三角形","Triangle"), HorizontalAlignment = HorizontalAlignment.Stretch };
			triangle.Items.Add(DraftText("空心三角","Hollow"));
			triangle.Items.Add(DraftText("实心三角","Solid"));
			triangle.SelectedIndex = model.Tool.Kind == DraftKind.SolidCenterLevel ? 1 : 0;
			form.Children.Add(triangle);
		}
		var length = new NumberBox { Header = model.Tool.FireDoor ? DraftText("门洞宽度（纸面 mm）","Door width on paper (mm)")
			: DraftText("两点距离（纸面 mm）","Span on paper (mm)"),
			Minimum = 1, Maximum = 100000, SmallChange = 1, LargeChange = 10, Value = model.Millimetres,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
		if (model.Tool.Variable) form.Children.Add(length);
		double initialAngle = Math.Round(model.FacingDegrees,6);
		var direction = new NumberBox { Header = model.Tool.Kind == DraftKind.North
			? DraftText("指北方向（顺时针 °）","North clockwise (°)")
			: model.Tool.FireDoor ? DraftText("旋转角度（向右为 0°，顺时针）","Rotation (° clockwise from right)")
			: DraftText("旋转角度（向上为 0°，顺时针）","Rotation (° clockwise from up)"),
			Minimum = -360, Maximum = 360, Value = initialAngle, SmallChange = model.Tool.Rotatable ? 15 : 5,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
		if (model.Tool.Kind == DraftKind.North || model.Tool.Rotatable) form.Children.Add(direction);
		var size = new NumberBox { Header = DraftText("符号大小（%）","Symbol size (%)"), Minimum = DraftingSymbols.MinScale*100, Maximum = DraftingSymbols.MaxScale*100,
			SmallChange = 10, Value = model.Scale * 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
		form.Children.Add(size);
		// A size step always uses the unrounded original span or the last manual distance.
		// Thus stepping 100 -> 110 -> 120 -> 100 cannot accumulate whole-mm rounding.
		var reference = model;
		bool syncing = false;
		length.ValueChanged += (_, args) =>
		{
			if (syncing || !double.IsFinite(args.NewValue)) return;
			double mm = Math.Round(args.NewValue, MidpointRounding.AwayFromZero);
			if (double.IsFinite(size.Value)) reference = model.WithLength(mm * DraftingSymbols.Mm) with { Scale = size.Value/100 };
			if (mm != args.NewValue) length.Value = mm;
		};
		size.ValueChanged += (_, args) =>
		{
			if (!model.Tool.Variable || !double.IsFinite(args.NewValue) || args.NewValue / 100 is < DraftingSymbols.MinScale or > DraftingSymbols.MaxScale) return;
			syncing = true;
			try { length.Value = reference.WithScale(args.NewValue / 100).Millimetres; }
			finally { syncing = false; }
		};
		var hint = new TextBlock { TextWrapping = TextWrapping.Wrap,
			Text = model.Tool.Kind == DraftKind.Elevations
				? DraftText("方向按旋转前的位置填写。留空保留三角轮廓，文字随位置移动并保持正读。", "Directions refer to 0°. Blank fields leave an outline. Labels stay upright.")
				: model.Tool.FireDoor
				? DraftText("门编号在门洞下方居中。反向点选两端可改变开启侧。","The mark is centered below the opening. Reverse the two picks to switch the swing side.")
				: model.Tool.Kind == DraftKind.Accessibility
				? DraftText("外圈直径 16 mm（100%）。调整大小时，图形和线宽同步缩放。","16 mm outside diameter at 100%. The symbol and strokes scale together.")
				: model.Tool.Kind == DraftKind.GridAxis
				? DraftText("两点距离从圆心量至轴线末端。拖动末端可改变轴线方向和长度。","Distance runs from the center to the endpoint. Drag the endpoint to change direction and length.")
				: model.Tool.Kind == DraftKind.SiteEntrance
				? DraftText("等边三角形。单行文字沿底边居中，尖端位置保持不变。","Equilateral triangle. The label stays centered below the base and the tip stays fixed.")
				: model.Tool.Kind == DraftKind.BuildingEntrance
				? DraftText("顶角 120°，两个底角各 30°。单行文字沿底边居中。","120° apex and two 30° base angles. The label stays centered below the base.")
				: levelRows
				? DraftText("回车换行，数值按小数点对齐。可在数值后输入（结）等说明。",
					"Press Enter for a new level. Decimals align automatically. Add notes after each value.")
				: model.Tool.Variable
				? DraftText("大小联动文字和距离。两点距离可单独调整，精确到 1 mm。",
					"Symbol size scales the text and span. The span rounds to 1 mm and can also be edited separately.")
				: DraftText("符号和文字同步缩放。右键可进入组内编辑。", "Size scales the symbol and text. Right-click to edit individual parts.") };
		form.Children.Add(hint);
		var dialog = new ContentDialog { Content = new ScrollViewer { Content = form, MaxHeight = 480 },
			PrimaryButtonText = DraftText("应用","Apply"), CloseButtonText = DraftText("取消","Cancel"), DefaultButton = levelRows ? ContentDialogButton.None : ContentDialogButton.Primary };
		MovableDialog.Enable(dialog,DraftName(model.Tool));
		var stopInput = AttachDraftInput(dialog,boxes);
		DraftLayout? proposed = null;
		dialog.PrimaryButtonClick += (_, args) =>
		{
			stopInput(true);
			double minimum = Math.Ceiling(DraftingSymbols.Minimum(model.Tool.Kind)*size.Value/100);
			double span = Math.Round(length.Value, MidpointRounding.AwayFromZero);
			if (!double.IsFinite(size.Value) || !double.IsFinite(direction.Value) ||
				(model.Tool.Kind != DraftKind.Elevations && boxes.Any(b => string.IsNullOrWhiteSpace(b.Text))) ||
				model.Tool.Variable && (!double.IsFinite(span) || span != model.Millimetres && span < minimum))
			{
				args.Cancel = true;
				hint.Text = DraftText("请补齐文字和有效尺寸。","Enter text and valid dimensions.") +
					(model.Tool.Variable ? DraftText("最短 "," Minimum ") + $"{minimum:0.##} mm" : "");
				return;
			}
			proposed = model with { Values = boxes.Select(b => b.Text.Trim().ReplaceLineEndings("\n")).ToArray(), Scale = size.Value/100 };
			if (Math.Abs(direction.Value - initialAngle) > .000001)
				proposed = proposed.WithFacing(direction.Value);
			if (triangle != null)
			{
				var kind = triangle.SelectedIndex == 1 ? DraftKind.SolidCenterLevel : DraftKind.CenterLevel;
				proposed = proposed with { Tool = DraftingSymbols.Tools.Single(tool => tool.Kind == kind) };
			}
			if (model.Tool.Variable && (span != model.Millimetres || Math.Abs(proposed.Scale-model.Scale) > 1e-10))
				proposed = proposed.WithLength(span*DraftingSymbols.Mm);
			try { DraftingSymbols.Build(proposed, MeasureDraftText, parts); }
			catch (ArgumentException)
			{
				args.Cancel = true;
				hint.Text = DraftText("文字或折角空间不足，请缩短文字、增加长度或调整符号大小。",
					"Allow room for the text and elbow. Shorten the text or adjust the span or size.");
			}
		};
		var session = _s;
		int page = _page;
		ContentDialogResult result;
		try { result = await DialogHost.ShowAsync(dialog,RootGrid); }
		finally { stopInput(false); }
		if (result == ContentDialogResult.Primary &&
			proposed != null && _s == session && page == _page && (proposed.Tool.Kind != model.Tool.Kind || Math.Abs(proposed.Length-model.Length) > .001 ||
			Math.Abs(Math.IEEERemainder(proposed.FacingDegrees-model.FacingDegrees,360)) > .0001 ||
			Math.Abs(proposed.Scale-model.Scale) > .0001 || !proposed.Values.SequenceEqual(model.Values)))
			ChangeDraft(parts,proposed);
	}
}
