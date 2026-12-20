using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record GroupProperties(string Name, string EditCaption, Func<Task>? Edit, AnnotationGroupAppearance Appearance);

	// Only explicitly supported, complete groups use the shared panel. Never infer a
	// symbol from its subject, an imported group name, or the shape that was clicked.
	private GroupProperties? GetGroupProperties(List<AnnotSpec> selected)
	{
		if (AnnotationGroupEditActive || _annotationListCrossPageSelection || _selSpec is not { } primary) return null;
		var layouts = DraftingSymbols.ReadGroups(selected);
		if (layouts.Count == 0) return null;
		var colors = AnnotationGroupAppearance.From(selected);
		string edit = DraftText("编辑标注", "Edit symbol");
		if (layouts.Count > 1)
			return new(DraftText($"标注符号（{layouts.Count} 组）", $"Symbols ({layouts.Count} groups)"), edit, null, colors);
		var layout = layouts[0];
		string angle = layout.Tool.Rotatable ? $"  ·  {layout.FacingDegrees:0.##}°" : "";
		return new(DraftName(layout.Tool), $"{edit}  ·  {layout.Scale * 100:0.##}%{angle}", () => EditDraftAsync(primary), colors);
	}

	private void InitGroupProperties()
	{
		Init(PropGroupInk, DraftText("符号颜色", "Symbol color"), DraftingSymbols.Ink);
		Init(PropGroupText, UiText.L("文字颜色"), DraftingSymbols.TextInk);

		void Init(ComboBox box, string header, uint standard)
		{
			box.Header = header;
			AutomationProperties.SetName(box, header);
			FillColorCombo(box);
			// Keep the full picker and the exact original RGB close at hand, above the ACI presets.
			var picker = box.Items[box.Items.Count - 1];
			box.Items.RemoveAt(box.Items.Count - 1);
			box.Items.Insert(0, picker);
			var preset = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag is uint color && color == standard);
			if (preset != null) box.Items.Remove(preset);
			box.Items.Insert(1, preset ?? ColorItem(null, standard & 0xffffffu));
		}
	}

	private bool RefreshGroupProperties(List<AnnotSpec> selected)
	{
		var group = GetGroupProperties(selected);
		PropGroupAppearance.Visibility = group == null ? Visibility.Collapsed : Visibility.Visible;
		PropMemberAppearance.Visibility = group == null ? Visibility.Visible : Visibility.Collapsed;
		PropSetDefault.IsEnabled = PropGeoX.IsEnabled = PropGeoY.IsEnabled =
			PropGeoW.IsEnabled = PropGeoH.IsEnabled = group == null;
		PropLock.IsEnabled = group == null || _doc?.HasSignatures != true;
		PropNote.IsEnabled = group == null || (!group.Appearance.Locked && PropLock.IsEnabled);
		if (group == null) return false;
		if (PropGroupInk.Items.Count == 0) InitGroupProperties();

		bool editable = !group.Appearance.Locked && PropLock.IsEnabled;
		PropDelete.IsEnabled = editable;
		PropMarkupType.Text = group.Name;
		PropGroupEdit.Content = group.EditCaption;
		PropGroupEdit.IsEnabled = editable && group.Edit != null;
		ShowColor(PropGroupInk, group.Appearance.Graphics);
		ShowColor(PropGroupText, group.Appearance.Text);

		// Read-only geometry is the entire selection frame, independent of its primary member.
		var bounds = selected.Select(AnnotBoundsPt).Where(b => b.X0 <= b.X1 && b.Y0 <= b.Y1).ToArray();
		PropGeoW.IsReadOnly = PropGeoH.IsReadOnly = true;
		if (bounds.Length == 0)
			PropGeoX.Text = PropGeoY.Text = PropGeoW.Text = PropGeoH.Text = "—";
		else
		{
			double left = bounds.Min(b => b.X0), top = bounds.Min(b => b.Y0), mm = PageMillimetresPerUnit;
			PropGeoX.Text = (left * mm).ToString("F1");
			PropGeoY.Text = (top * mm).ToString("F1");
			PropGeoW.Text = ((bounds.Max(b => b.X1) - left) * mm).ToString("F1");
			PropGeoH.Text = ((bounds.Max(b => b.Y1) - top) * mm).ToString("F1");
		}
		return true;

		void ShowColor(ComboBox box, GroupColorField field)
		{
			box.IsEnabled = editable && field.Available;
			box.PlaceholderText = field.Available ? DraftText("多种颜色", "Mixed colors") : DraftText("不适用", "Not applicable");
			if (field.Color is uint color)
				SelectTextBoxColorItem(box, color, allowNone: false, customIndex: 2);
			else
			{
				box.SelectedIndex = -1;
				if (box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Name == "CurrentTextBoxColor") is { } old)
					box.Items.Remove(old);
			}
		}
	}

	private void PropGroupEdit_Click(object sender, RoutedEventArgs e)
	{
		if (GetGroupProperties(GetSelectedAnnotationSet())?.Edit is { } edit) RunWindowCommand(edit);
	}

	private void GroupColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_propUpdating || _refreshingPropPanel || PropGroupAppearance.Visibility != Visibility.Visible ||
			sender is not ComboBox { IsEnabled: true, SelectedItem: ComboBoxItem { Tag: uint value } } box) return;
		var members = GetSelectedAnnotationSet();
		if (GetGroupProperties(members) is not { } group || !AnnotationSetCanEdit(members))
		{
			RefreshPropPanel();
			return;
		}
		bool text = box == PropGroupText;
		var field = text ? group.Appearance.Text : group.Appearance.Graphics;
		if (!field.Available) return;
		if (value == CustomColorSentinel)
		{
			uint initial = field.Color ?? members.First(a => (a.Type == "text") == text).Color;
			RunWindowCommand(() => PickCustomAsync(Apply, initial));
		}
		else Apply(value);

		void Apply(uint color)
		{
			var current = GetSelectedAnnotationSet();
			if (!current.SequenceEqual(members) || GetGroupProperties(current) == null || !AnnotationSetCanEdit(current)) return;
			ApplyStyleEdit(s => s with
			{
				Color = GroupColorField.ReplaceRgb(s.Color, color),
				FillColor = text ? s.FillColor : GroupColorField.ReplaceRgb(s.FillColor, color)
			}, (string)box.Header, a => (a.Type == "text") == text);
		}
	}
}
