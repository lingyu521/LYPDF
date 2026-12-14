// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private UIElement BuildShortcutPage(Dictionary<string, string> draft)
    {
        var search = new TextBox { PlaceholderText = UiText.L("搜索命令或快捷键"), MinWidth = 120, Name = "ShortcutSearch" };
        var reset = new Button { Content = UiText.L("全部恢复默认"), Name = "ShortcutReset" };
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(reset, 1);
        header.Children.Add(search);
        header.Children.Add(reset);
        string hint = UiText.L("点击右侧按键后输入新组合。Backspace 清除，Esc 取消，保存后生效。");
        var status = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Caption };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, Name = "ShortcutList" };
        var panel = new Grid { RowSpacing = 8, Padding = new Thickness(0, 0, 4, 0) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(status, 1);
        Grid.SetRow(list, 2);
        panel.Children.Add(header);
        panel.Children.Add(status);
        panel.Children.Add(list);

        var rows = new List<(ReaderShortcut Command, ListViewItem Row, Button Key)>();
        Button? recording = null;
        string Label(string id) => draft[id] == "" ? UiText.L("未分配") : draft[id];
        void EndRecording()
        {
            if (recording?.Tag is string old) recording.Content = Label(old);
            recording = null;
        }
        void Assign(ReaderShortcut command, Button button, string value)
        {
            EndRecording();
            var conflict = value == "" ? null : rows.FirstOrDefault(r => r.Command.Id != command.Id &&
                draft[r.Command.Id] == value).Command;
            if (conflict != null)
            {
                status.Text = UiText.LF($"{value} 已用于「{conflict.Title}」，请先清除原绑定。");
                return;
            }
            draft[command.Id] = value;
            button.Content = Label(command.Id);
            status.Text = hint;
        }
        var menuOrder = MainMenu.Items.Select(menu => menu.Title).ToList();
        foreach (var command in _shortcutCommands.Values.OrderBy(c => menuOrder.IndexOf(c.Group))
                     .ThenBy(c => c.Default == ""))
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = command.Group + "  ·  " + command.Title, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = UiTypography.Compact
            };
            ToolTipService.SetToolTip(title, title.Text);
            var button = new Button { MinWidth = 123, Tag = command.Id, Content = Label(command.Id), FontSize = UiTypography.Compact };
            var restore = new Button { Content = UiText.L("还原"), FontSize = UiTypography.Compact };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title.Text);
            ToolTipService.SetToolTip(restore, UiText.L("默认快捷键") + "  " + (command.Default == "" ? UiText.L("未分配") : command.Default));
            Grid.SetColumn(button, 1);
            Grid.SetColumn(restore, 2);
            row.Children.Add(title);
            row.Children.Add(button);
            row.Children.Add(restore);
            var item = new ListViewItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(2) };
            rows.Add((command, item, button));
            button.Click += (_, _) =>
            {
                bool stop = button == recording;
                EndRecording();
                if (stop) return;
                button.Focus(FocusState.Programmatic);
                recording = button;
                button.Content = UiText.L("请按键…");
                status.Text = hint;
            };
            button.LostFocus += (_, _) => { if (recording == button) EndRecording(); };
            button.PreviewKeyDown += (_, args) =>
            {
                if (recording != button) return;
                args.Handled = true;
                if (args.Key == VirtualKey.Escape) { EndRecording(); return; }
                if (args.Key == VirtualKey.Back) { Assign(command, button, ""); return; }
                if (args.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
                int modifiers = (BookmarkModifier(VirtualKey.Control) ? ShortcutKey.Ctrl : 0) |
                    (BookmarkModifier(VirtualKey.Menu) ? ShortcutKey.Alt : 0) |
                    (BookmarkModifier(VirtualKey.Shift) ? ShortcutKey.Shift : 0);
                int code = args.Key switch { VirtualKey.Add => 187, VirtualKey.Subtract => 189, _ => (int)args.Key };
                var key = new ShortcutKey(code, modifiers);
                if (!key.Allowed || BookmarkModifier(VirtualKey.LeftWindows) || BookmarkModifier(VirtualKey.RightWindows))
                {
                    status.Text = UiText.L("该按键已保留或不支持，请换一个组合。");
                    return;
                }
                Assign(command, button, key.ToString());
            };
            restore.Click += (_, _) => Assign(command, button, command.Default);
        }
        void Filter()
        {
            EndRecording();
            list.Items.Clear();
            string query = search.Text.Trim();
            foreach (var row in rows)
                if ((row.Command.Group + " " + row.Command.Title + " " + draft[row.Command.Id])
                    .Contains(query, StringComparison.OrdinalIgnoreCase)) list.Items.Add(row.Row);
            status.Text = list.Items.Count == 0 ? UiText.L("没有匹配的命令。") : hint;
        }
        search.TextChanged += (_, _) => Filter();
        reset.Click += (_, _) =>
        {
            foreach (var row in rows)
            {
                draft[row.Command.Id] = row.Command.Default;
                row.Key.Content = Label(row.Command.Id);
            }
            Filter();
        };
        Filter();
        return panel;
    }
}
