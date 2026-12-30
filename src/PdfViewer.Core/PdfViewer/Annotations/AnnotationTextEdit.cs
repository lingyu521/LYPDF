// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

// A missing field never takes its value from the primary selection.
public readonly record struct AnnotationTextEdit(string? Font = null, double? Size = null, bool? Frame = null,
	int? Horizontal = null, int? Vertical = null, double? MinHeight = null,
	uint? Color = null, uint? FrameColor = null, uint? Background = null, double? Thickness = null)
{
	public bool NeedsLayout => Font != null || Size.HasValue || Horizontal.HasValue || Vertical.HasValue || MinHeight.HasValue;

	public bool Changes(AnnotSpec text)
	{
		if (text.Type != "text" || text.Locked) return false;
		string? font = Font;
		double? size = Size;
		return (font != null && (text.FontFamily != font || text.TextRuns?.Any(r => r.FontFamily != font) == true)) ||
			(size.HasValue && (text.FontSize != size || text.TextRuns?.Any(r => r.FontSize != size) == true)) ||
			(Frame.HasValue && text.TextFrame != Frame) ||
			(Horizontal.HasValue && text.TextAlignment != Horizontal) ||
			(Vertical.HasValue && text.TextVerticalAlignment != Vertical) ||
			(MinHeight.HasValue && (text.TextBoxMinHeight != MinHeight || text.TextBoxMinHeightFollowsFont)) ||
			(Color.HasValue && text.Color != Color) || (FrameColor.HasValue && text.TextFrameColor != FrameColor) ||
			(Background.HasValue && text.FillColor != Background) || (Thickness.HasValue && text.Thickness != Thickness);
	}

	public void Apply(AnnotSpec text)
	{
		if (text.Type != "text" || text.Locked) return;
		if (Font != null || Size.HasValue)
		{
			string? font = Font;
			double? size = Size;
			text.FontFamily = font ?? text.FontFamily;
			text.FontSize = size ?? text.FontSize;
			text.TextRuns = text.TextRuns?.Select(run => run with
			{
				FontFamily = font ?? run.FontFamily,
				FontSize = size ?? run.FontSize
			}).ToList();
		}
		if (Horizontal.HasValue) text.TextAlignment = Horizontal.Value;
		if (Vertical.HasValue) text.TextVerticalAlignment = Vertical.Value;
		if (MinHeight.HasValue)
		{
			text.TextBoxMinHeight = MinHeight.Value;
			text.TextBoxMinHeightFollowsFont = false;
		}
		if (Color.HasValue && text.Color != Color)
		{
			// A legacy border inherited the ink. Changing ink must leave that visible border alone.
			if (text.TextFrame) text.TextFrameColor ??= text.Color;
			text.Color = Color.Value;
		}
		text.TextFrame = Frame ?? text.TextFrame;
		text.TextFrameColor = FrameColor ?? text.TextFrameColor;
		text.FillColor = Background ?? text.FillColor;
		text.Thickness = Thickness ?? text.Thickness;
	}
}

[Flags]
public enum MixedTextProperties
{
	None = 0, Font = 1, Size = 2, Frame = 4, Horizontal = 8, Vertical = 16, MinHeight = 32,
	Color = 64, FrameColor = 128, Background = 256, Thickness = 512
}

public static class AnnotationTextSelection
{
	// A shape-only selection must keep the reader's arrow-key behavior. The caller
	// supplies a screen vector transformed into page coordinates (including view rotation).
	public static bool TryNudge(IReadOnlyList<AnnotSpec> selected, double x, double y, out PdfPoint delta)
	{
		delta = default;
		double length = Math.Sqrt(x * x + y * y);
		if (!double.IsFinite(length) || length <= 0 || !selected.Any(a => a.Type == "text") || selected.Any(a => a.Locked))
			return false;
		delta = new PdfPoint(x / length, y / length);
		return true;
	}

	public static MixedTextProperties Mixed(AnnotSpec primary, IReadOnlyList<AnnotSpec> selected)
	{
		if (primary.Type != "text" || selected.Count < 2) return MixedTextProperties.None;
		var first = AnnotationTextRuns.Primary(primary);
		var mixed = MixedTextProperties.None;
		foreach (var text in selected)
		{
			if (text.Type != "text") continue;
			if (text.TextFrame != primary.TextFrame) mixed |= MixedTextProperties.Frame;
			if (text.TextAlignment != primary.TextAlignment) mixed |= MixedTextProperties.Horizontal;
			if (text.TextVerticalAlignment != primary.TextVerticalAlignment) mixed |= MixedTextProperties.Vertical;
			if (text.TextBoxMinHeight != primary.TextBoxMinHeight || text.TextBoxMinHeightFollowsFont != primary.TextBoxMinHeightFollowsFont)
				mixed |= MixedTextProperties.MinHeight;
			if (text.Color != primary.Color) mixed |= MixedTextProperties.Color;
			if (text.EffectiveTextFrameColor != primary.EffectiveTextFrameColor) mixed |= MixedTextProperties.FrameColor;
			if (text.FillColor != primary.FillColor) mixed |= MixedTextProperties.Background;
			if (text.Thickness != primary.Thickness) mixed |= MixedTextProperties.Thickness;

			// Include the uncovered spans of partially formatted text, not a hidden default under a full-length run.
			if (text.TextRuns is not { Count: > 0 }) Compare(text.FontFamily, text.FontSize);
			else foreach (var run in AnnotationTextRuns.Expand(text)) Compare(run.FontFamily, run.FontSize);
		}
		return mixed;

		void Compare(string font, double size)
		{
			if (font != first.FontFamily) mixed |= MixedTextProperties.Font;
			if (size != first.FontSize) mixed |= MixedTextProperties.Size;
		}
	}
}
