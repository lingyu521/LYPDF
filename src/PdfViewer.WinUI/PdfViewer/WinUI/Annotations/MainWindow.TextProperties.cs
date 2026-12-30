// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool _inlineJustifyRequested;

	private void AllowJustificationReapply()
	{
		// An R033 frame may be marked justified yet still have a left-aligned short
		// line. Selecting index 3 again must raise SelectionChanged. Opening and
		// cancelling the list must never commit an annotation change.
		AnnotSpec? pending = null;
		PropTextAlignment.DropDownOpened += (_, _) =>
		{
			if (PropTextAlignment.SelectedIndex != 3 || _selSpec is not { Type: "text" } text) return;
			pending = text;
			PropTextAlignment.SelectedIndex = -1;
		};
		PropTextAlignment.DropDownClosed += (_, _) =>
		{
			bool cancelled = pending != null && pending == _selSpec && PropTextAlignment.SelectedIndex < 0;
			pending = null;
			if (cancelled) RefreshPropPanel();
		};
	}

	private static bool SameTextLayout(AnnotSpec text, TextEditState before) =>
		text.TextBoxWidth == before.Width && text.TextBoxHeight == before.Height &&
		text.TextContentWidth == before.ContentWidth && text.TextContentHeight == before.ContentHeight &&
		text.Pts.SequenceEqual(before.Points) &&
		(text.TextOutline?.Count ?? 0) == (before.Outline?.Count ?? 0) &&
		(text.TextOutline == null || text.TextOutline.Zip(before.Outline ?? []).All(p => p.First.SequenceEqual(p.Second)));

	private void RefreshMixedTextProperties(AnnotSpec primary, List<AnnotSpec> selected, bool locked)
	{
		bool text = primary.Type == "text";
		var mixed = primary == _inlineTextSpec ? MixedTextProperties.None : AnnotationTextSelection.Mixed(primary, selected);
		string prompt = UiText.L("多个值");
		PropLineColor.IsEnabled = PropThickness.IsEnabled = PropThicknessBox.IsEnabled = !locked;
		MixedCombo(PropLineColor, MixedTextProperties.Color);
		PropThicknessBox.PlaceholderText = mixed.HasFlag(MixedTextProperties.Thickness) ? prompt : "";
		if (mixed.HasFlag(MixedTextProperties.Thickness))
		{
			PropThicknessBox.Text = "";
			AutomationProperties.SetHelpText(PropThickness, prompt);
		}
		if (!text) return;

		PropTextFont.IsEnabled = PropTextSize.IsEnabled = PropTextAlignment.IsEnabled =
			PropTextFrame.IsEnabled = PropTextBackgroundColor.IsEnabled = !locked;
		if (_propTextVerticalAlignment != null) _propTextVerticalAlignment.IsEnabled = !locked;
		if (_propTextMinHeight != null) _propTextMinHeight.IsEnabled = !locked;
		bool mixedFrame = mixed.HasFlag(MixedTextProperties.Frame);
		PropTextFrame.IsThreeState = mixedFrame;
		if (mixedFrame) PropTextFrame.IsChecked = null;
		PropTextFrameColor.IsEnabled = !locked && (mixedFrame || PropTextFrame.IsChecked == true);
		MixedCombo(PropTextFont, MixedTextProperties.Font);
		MixedCombo(PropTextAlignment, MixedTextProperties.Horizontal);
		MixedCombo(_propTextVerticalAlignment, MixedTextProperties.Vertical);
		MixedCombo(PropTextFrameColor, MixedTextProperties.FrameColor);
		MixedCombo(PropTextBackgroundColor, MixedTextProperties.Background);
		MixedNumber(PropTextSize, MixedTextProperties.Size);
		MixedNumber(_propTextMinHeight, MixedTextProperties.MinHeight);

		void MixedCombo(ComboBox? box, MixedTextProperties property)
		{
			if (box == null) return;
			bool differs = mixed.HasFlag(property);
			box.PlaceholderText = differs ? prompt : "";
			if (differs) box.SelectedIndex = -1;
		}

		void MixedNumber(NumberBox? box, MixedTextProperties property)
		{
			if (box == null) return;
			bool differs = mixed.HasFlag(property);
			box.PlaceholderText = differs ? prompt : "";
			if (differs) box.Value = double.NaN;
		}
	}

	private sealed record TextPropertyState(TextEditState? Layout, bool Frame, uint Ink, uint? Border, uint Fill, double Width)
	{
		internal static TextPropertyState Capture(AnnotSpec item, bool layout) =>
			new(layout ? CaptureText(item) : null, item.TextFrame, item.Color, item.TextFrameColor, item.FillColor, item.Thickness);

		internal void Restore(AnnotSpec item)
		{
			if (Layout != null) RestoreText(item, Layout);
			item.TextFrame = Frame;
			item.Color = Ink;
			item.TextFrameColor = Border;
			item.FillColor = Fill;
			item.Thickness = Width;
		}
	}

	private void ApplyTextSelectionEdit(AnnotationTextEdit edit, string command)
	{
		if (_propUpdating || _selSpec is not { Type: "text" } primary || _annotationListCrossPageSelection) return;
		if (SignedDocumentEditingBlocked() || primary.Locked || _historyRunning || _saveRunning)
		{
			RefreshPropPanel();
			return;
		}
		if (primary == _inlineTextSpec && !_inlineTextExisting)
		{
			edit.Apply(primary);
			ResizeInlineText();
			RefreshPropPanel();
			return;
		}

		var session = _s;
		int page = _page;
		var selected = GetSelectedAnnotationSet();
		if (!selected.Contains(primary) || !AnnotationSetCanEdit(selected) ||
			selected.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != selected.Count)
		{
			RefreshPropPanel();
			return;
		}

		var changes = new Dictionary<string, (TextPropertyState Before, TextPropertyState After)>(StringComparer.Ordinal);
		try
		{
			foreach (var text in selected)
			{
				bool reapply = edit.Horizontal == 3 && text.Type == "text" && text.TextJustified;
				if ((!reapply && !edit.Changes(text)) || (primary == _inlineTextSpec && text != primary)) continue;
				bool captureLayout = edit.NeedsLayout || text.TextOutline is not { Count: > 0 };
				var before = TextPropertyState.Capture(text, captureLayout);
				try
				{
					edit.Apply(text);
					bool prepared = edit.NeedsLayout
						? RegenerateText(text, keepFrameSize: TextMetricsUnchanged(text, before.Layout!))
						: (AllowsEmptyCloud(text) && string.IsNullOrWhiteSpace(text.Text)) || EnsureTextBoxColorOutline(text);
					if (prepared && reapply && SameTextLayout(text, before.Layout!)) continue;
					if (!prepared || !changes.TryAdd(text.Id, (before, TextPropertyState.Capture(text, captureLayout))))
						throw new InvalidOperationException(UiText.L("字体无法生成文字外观。"));
				}
				catch
				{
					before.Restore(text);
					throw;
				}
			}
		}
		catch (Exception ex)
		{
			foreach (var text in selected)
				if (changes.TryGetValue(text.Id, out var change)) change.Before.Restore(text);
			TxtStatus.Text = ex.Message;
			RefreshPropPanel();
			return;
		}
		if (changes.Count == 0) return;
		session.Undo.Push(new LambdaCommand(command, _ => Replay(true), _ => Replay(false)));
		Present();

		void Replay(bool after)
		{
			// Document history may have rebuilt the page with different object references.
			if (!session.AnnotsByPage.TryGetValue(page, out var marks))
				throw new IOException("Missing page for text property history.");
			var targets = marks.Where(a => changes.ContainsKey(a.Id)).ToDictionary(a => a.Id, StringComparer.Ordinal);
			if (targets.Count != changes.Count || targets.Values.Any(a => a.Type != "text"))
				throw new IOException("Missing annotation for text property history.");
			foreach (var (id, change) in changes)
				(after ? change.After : change.Before).Restore(targets[id]);
			Present();
		}

		void Present()
		{
			if (session == _s && page == _page)
			{
				if (_inlineTextEditor != null) ResizeInlineText();
				RebuildAnnotLayer();
				RefreshPropPanel();
			}
			else RefreshMovedAnnotationThumbnail(session, page);
		}
	}
}
