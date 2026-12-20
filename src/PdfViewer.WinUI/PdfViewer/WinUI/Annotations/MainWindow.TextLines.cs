using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.Annotations;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// A flyout choice only affects the active drawing command and its Enter repeat.
	// Clicking either tool normally still uses the saved defaults for that geometry.
	private LineStyles? _drawingLineStyle;
	private LineStyles? _lastDrawingLineStyle;
	private bool _updatingTextLine;
	private object? _textLineFieldOwner;
	private readonly Dictionary<string, TextLineGlyph> _sourceTextGlyphs = new(StringComparer.Ordinal);

	private void InitTextLineProperties()
	{
		InitLineToolStyles(TglAnnotLine);
		InitLineToolStyles(TglAnnotPolyline);
		PropTextLineLabel.Header = UiText.L("线内文字");
		PropTextLineSpacing.Header = UiText.L("文字净间距（mm）");
		PropTextLineConnector.Header = UiText.L("文字间连接线");
		PropTextLineConnector.Items.Add(UiText.L("实线"));
		PropTextLineConnector.Items.Add(UiText.L("虚线"));
	}

	private void InitLineToolStyles(FrameworkElement button)
	{
		string tool = (string)button.Tag;
		var menu = new MenuFlyout();
		foreach (var style in Enum.GetValues<LineStyles>())
		{
			if (style == LineStyles.RevisionCloud) continue;
			var item = new MenuFlyoutItem { Text = LineName(style), Tag = (int)style };
			item.Click += (_, _) =>
			{
				if (tool == _annotTool && _polyPts.Count > 0 &&
					!_measurementDrawing.HasValue && !_calibratingMeasurement)
				{
					// Keep the line start or polyline vertices when changing the active style.
					_drawingLineStyle = style;
					RememberAnnotationDrawingCommand(tool);
					RefreshMultiPointPreview();
					Scroller.Focus(FocusState.Programmatic);
				}
				else
					SetAnnotTool(tool, lineStyle: style);
			};
			menu.Items.Add(item);
		}
		button.ContextFlyout = menu;
		string help = UiText.L("右键或长按选择线型") + " (Shift+F10)";
		if (tool == "line")
			help = UiText.L("直线 · 单击起点，再单击终点 · Esc 取消") + "\n" + help;
		AutomationProperties.SetHelpText(button, help);
		ToolTipService.SetToolTip(button, (ToolTipService.GetToolTip(button) as string ?? ToolName(tool)) + "\n" + help);
	}

	private void ApplyDrawingLineStyle(AnnotSpec spec)
	{
		if (_drawingLineStyle is not { } style || _annotTool != spec.Type || !TextLinePattern.Supports(spec)) return;
		spec.LineStyle = style;
		spec.TextLine = style == LineStyles.TextLine ? TextLineGlyphProvider.Default : null;
	}

	private void ShowNewTextLineProperties(AnnotSpec spec)
	{
		if (spec.LineStyle != LineStyles.TextLine || _selSpec != spec) return;
		ShowPointerAnnotationProperties();
		CheckTextLineLength(spec);
	}

	private (object Owner, TextLinePattern Pattern, bool Editable)? SelectedTextLine()
	{
		if (_selSpec is { LineStyle: LineStyles.TextLine, TextLine: { } local } spec)
			return (spec, local, !spec.Locked);
		if (CurrentStyledLinePropertyTarget() is not { } source || !(source.Markup.TextPatternScale > 0)) return null;
		string word = source.Markup.StyledLineName == "Gas" ? "GAS" : "HW";
		if (!_sourceTextGlyphs.TryGetValue(word, out var glyph))
			_sourceTextGlyphs[word] = glyph = TextLineGlyphProvider.Make(word, "Arial");
		double scale = source.Markup.TextPatternScale;
		return (source, new(word, 22 * scale, false, 6 * scale, glyph),
			source.Markup.CanEditStyledLineAppearance && source.Document.CanChangeExternalAnnotationLocks);
	}

	private void RefreshTextLineProperties(bool force = false)
	{
		var selection = SelectedTextLine();
		PropTextLineGroup.Visibility = selection.HasValue ? Visibility.Visible : Visibility.Collapsed;
		if (selection is not { } selected) { _textLineFieldOwner = null; return; }
		_updatingTextLine = true;
		try
		{
			var pattern = selected.Pattern;
			SetTextLineFieldsEnabled(selected.Editable);
			bool keepInput = !force && SameTextLineOwner(_textLineFieldOwner, selected.Owner);
			if (!keepInput || PropTextLineLabel.FocusState == FocusState.Unfocused) PropTextLineLabel.Text = pattern.Label;
			if (!keepInput || PropTextLineSpacing.FocusState == FocusState.Unfocused)
				PropTextLineSpacing.Text = (pattern.SpacingPt * 25.4 / 72).ToString("0.####", CultureInfo.CurrentCulture);
			PropTextLineConnector.SelectedIndex = pattern.Dashed ? 1 : 0;
		}
		finally { _updatingTextLine = false; }
	}

	private static bool SameTextLineOwner(object? a, object b) => a is StyledLinePropertyTarget first &&
		b is StyledLinePropertyTarget second ? first.MatchesSelection(second) : ReferenceEquals(a, b);

	private void SetTextLineFieldsEnabled(bool enabled)
	{
		PropTextLineLabel.IsReadOnly = PropTextLineSpacing.IsReadOnly = !enabled;
		PropTextLineConnector.IsEnabled = enabled;
	}

	private void TextLineField_GotFocus(object sender, RoutedEventArgs e) => _textLineFieldOwner = SelectedTextLine()?.Owner;

	private async void TextLineField_LostFocus(object sender, RoutedEventArgs e)
	{
		var owner = _textLineFieldOwner;
		_textLineFieldOwner = null;
		await CommitTextLineFieldAsync((TextBox)sender, owner);
	}

	private async void TextLineField_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
		e.Handled = true;
		if (e.Key == VirtualKey.Escape) RefreshTextLineProperties(force: true);
		else await CommitTextLineFieldAsync((TextBox)sender, _textLineFieldOwner);
	}

	private async Task CommitTextLineFieldAsync(TextBox field, object? owner)
	{
		if (_updatingTextLine || SelectedTextLine() is not { Editable: true } current ||
			!SameTextLineOwner(owner, current.Owner)) return;
		var pattern = current.Pattern;
		if (field == PropTextLineLabel)
		{
			string text = field.Text;
			if (text == pattern.Label) return;
			if (TextLinePattern.ValidLabel(text))
			{
				try
				{
					var glyph = TextLineGlyphProvider.Make(text, pattern.Glyph.Family);
					await EditTextLineAsync(current.Owner, pattern with { Label = text, Glyph = glyph });
					return;
				}
				catch (ArgumentException) { }
			}
		}
		else if ((double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double mm) ||
			double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out mm)) && mm is >= 0.5 and <= 1000)
		{
			double pt = mm * 72 / 25.4;
			if (Math.Abs(pt - pattern.SpacingPt) > 0.00015)
				await EditTextLineAsync(current.Owner, pattern with { SpacingPt = pt });
			return;
		}
		TxtStatus.Text = field == PropTextLineLabel ? UiText.L("请输入可显示的单行文字。") : UiText.L("文字净间距范围为 0.5–1000 mm。");
		RefreshTextLineProperties(force: true);
	}

	private async void TextLineConnector_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (_updatingTextLine || _propUpdating || PropTextLineConnector.SelectedIndex < 0 ||
			SelectedTextLine() is not { Editable: true } current) return;
		bool dashed = PropTextLineConnector.SelectedIndex == 1;
		if (dashed != current.Pattern.Dashed)
			await EditTextLineAsync(current.Owner, current.Pattern with { Dashed = dashed });
	}

	private async Task EditTextLineAsync(object owner, TextLinePattern recipe)
	{
		if (!recipe.IsValid()) { RefreshTextLineProperties(force: true); return; }
		if (owner is AnnotSpec spec && ReferenceEquals(spec, _selSpec))
		{
			var before = spec.TextLine!;
			ApplyStyleEdit(style => style.TextLine is not { } previous ? style : style with
			{
				TextLine = previous with { Label = before.Label == recipe.Label ? previous.Label : recipe.Label,
					Glyph = before.Label == recipe.Label ? previous.Glyph : previous.Glyph.Family == recipe.Glyph.Family
					? recipe.Glyph : TextLineGlyphProvider.Make(recipe.Label, previous.Glyph.Family),
					SpacingPt = before.SpacingPt == recipe.SpacingPt ? previous.SpacingPt : recipe.SpacingPt,
					Dashed = before.Dashed == recipe.Dashed ? previous.Dashed : recipe.Dashed }
			}, UiText.L("文字线型"), a => a.LineStyle == LineStyles.TextLine);
			CheckTextLineLength(spec);
			return;
		}
		if (owner is not StyledLinePropertyTarget selected) return;
		await _styledLinePropertyQueue;
		if (CurrentStyledLinePropertyTarget(false) is not { } live || !selected.MatchesSelection(live)) return;
		AnnotSpec? adopted = null;
		SetTextLineFieldsEnabled(false);
		var edit = ApplyExternalAnnotationChangeAsync(live.Document, [live.Markup], false, UiText.L("文字线型"),
			copy => adopted = copy.CustomizeExternalTextLine(live.Markup, recipe), true, () => adopted);
		_styledLinePropertyQueue = edit;
		await edit;
		_textLineFieldOwner = SelectedTextLine()?.Owner;
		RefreshTextLineProperties(force: true);
	}

	private void CheckTextLineLength(AnnotSpec spec)
	{
		if (spec.LineStyle == LineStyles.TextLine && spec.TextLine is { } pattern &&
			TextLineLayout.Create(AnnotationCurveGeometry.Sample(spec), pattern).Labels.Count == 0)
			TxtStatus.Text = UiText.L("直线段放不下完整文字，请加长直线段或缩短文字。");
	}

	private bool TryDrawLineDraft(Canvas layer, PdfPoint hover)
	{
		if (_annotTool is not ("line" or "polyline") || _measurementDrawing.HasValue || _calibratingMeasurement)
			return false;
		if (_annotTool == "polyline" && _drawingLineStyle != LineStyles.TextLine)
			return false;
		var path = new List<PdfPoint>(_polyPts);
		if (_polyHasHover && !hover.Equals(path[^1]))
			path.Add(hover);
		if (path.Count < 2) return false;
		var spec = BuildPointSpec(_annotTool, path);
		if (spec.Type == "line")
			DrawStraightLine(spec, 0.7, layer);
		else
			DrawTextLine(spec, 0.7, layer);
		return true;
	}

	private void DrawTextLine(AnnotSpec spec, double opacity, Canvas? target = null)
	{
		target ??= AnnotLayer;
		var pattern = spec.TextLine!;
		var layout = TextLineLayout.Create(AnnotationCurveGeometry.Sample(spec), pattern);
		const double dip = 96.0 / 72;
		var color = new SolidColorBrush(ToColor(spec.Color));
		var strokes = new PathGeometry();
		foreach (var line in layout.Strokes)
		{
			var figure = new PathFigure { StartPoint = new(line.Start.X * dip, line.Start.Y * dip), IsFilled = false };
			figure.Segments.Add(new LineSegment { Point = new(line.End.X * dip, line.End.Y * dip) });
			strokes.Figures.Add(figure);
		}
		AppendAnnotationElement(target, new Path { Data = strokes, Stroke = color, StrokeThickness = spec.Thickness * dip,
			Opacity = opacity, IsHitTestVisible = false });
		if (layout.Labels.Count == 0) return;
		var outlines = new PathGeometry { FillRule = FillRule.EvenOdd };
		foreach (var placement in layout.Labels)
		{
			foreach (var ring in pattern.Glyph.Contours)
			{
				var f = new PathFigure { StartPoint = Position(ring[0]), IsFilled = true, IsClosed = true };
				var poly = new PolyLineSegment();
				for (int i = 1; i < ring.Count; i++) poly.Points.Add(Position(ring[i]));
				f.Segments.Add(poly);
				outlines.Figures.Add(f);
			}
			Point Position(PdfPoint p)
			{
				var mapped = placement.Map(p.X * pattern.FontPt, p.Y * pattern.FontPt);
				return new(mapped.X * dip, mapped.Y * dip);
			}
		}
		AppendAnnotationElement(target, new Path { Data = outlines, Fill = color, IsHitTestVisible = false, Opacity = opacity });
	}
}
