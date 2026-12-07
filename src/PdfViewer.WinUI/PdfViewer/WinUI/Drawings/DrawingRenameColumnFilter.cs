using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Drawings;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

internal sealed class DrawingRenameColumnFilter(string id, Func<DrawingFolderRow, DrawingRenameColumnFilter.Option> value,
    Func<IReadOnlyList<DrawingFolderRow>> rows, Action changed)
{
    internal sealed record Option(string Key, string Label);

    private HashSet<string>? _selected;
    private Button? _header;
    private string _label = "";

    internal bool IsActive => _selected != null;
    internal bool Matches(DrawingFolderRow row) => _selected?.Contains(value(row).Key) ?? true;

    internal void Reset()
    {
        _selected = null;
        UpdateHeader();
    }

    internal Button Header(string label)
    {
        _label = label;
        var header = new Button
        {
            Tag = "renameFilter:" + id, FontSize = UiTypography.Caption,
            Padding = new Microsoft.UI.Xaml.Thickness(2, 0, 2, 0), MinWidth = 0, MinHeight = 22,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(header, label);
        ToolTipService.SetToolTip(header, UiText.L("筛选仅影响清单显示。"));
        var choices = new ListView
        {
            Tag = "renameFilterChoices:" + id, SelectionMode = ListViewSelectionMode.Multiple,
            MaxHeight = 260, MinWidth = 180
        };
        var apply = new Button { Content = UiText.L("应用"), Tag = "renameFilterApply:" + id };
        var clear = new Button { Content = UiText.L("清除筛选"), Tag = "renameFilterClear:" + id };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { apply, clear } };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 7, Children = { choices, buttons } } };
        flyout.Opening += (_, _) =>
        {
            Option[] options = rows().Select(value).DistinctBy(option => option.Key, StringComparer.OrdinalIgnoreCase)
                .OrderBy(option => option.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var items = options.Select(option => new ListViewItem { Content = option.Label, Tag = option }).ToArray();
            choices.ItemsSource = items;
            if (_selected == null)
                choices.SelectAll();
            else
                foreach (var item in items.Where(item => _selected.Contains(((Option)item.Tag).Key)))
                    choices.SelectedItems.Add(item);
            clear.IsEnabled = IsActive;
            apply.IsEnabled = options.Length > 0;
        };
        apply.Click += (_, _) =>
        {
            _selected = choices.SelectedItems.Count == choices.Items.Count ? null :
                choices.SelectedItems.OfType<ListViewItem>().Select(item => ((Option)item.Tag).Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Apply();
        };
        clear.Click += (_, _) => { _selected = null; Apply(); };
        header.Flyout = flyout;
        _header = header;
        UpdateHeader();
        return header;

        void Apply()
        {
            flyout.Hide();
            UpdateHeader();
            changed();
        }
    }

    private void UpdateHeader()
    {
        if (_header != null)
            _header.Content = _label + (IsActive ? " ▾●" : " ▾");
    }
}
