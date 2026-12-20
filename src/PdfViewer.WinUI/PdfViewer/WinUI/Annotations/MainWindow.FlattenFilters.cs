// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private static (string Category, string Label) FlattenLabel(string key)
	{
		if (key.StartsWith("draft:") && Enum.TryParse<DraftKind>(key[6..], out var draft) &&
			DraftingSymbols.Tools.FirstOrDefault(t => t.Kind == draft) is { } tool)
		{
			var group = DraftCategory(tool);
			return (FlatText("建筑标注 · ", "Symbols · ") + FlatText(group.Zh, group.En), DraftName(tool));
		}
		if (key.StartsWith("measure:") && Enum.TryParse<MeasurementKind>(key[8..], out var kind))
			return (FlatText("测量", "Measurements"), UiText.L(MeasurementGeometry.Name(kind)));
		var category = key switch
		{
			"arrowNote" or "cloudNote" or "text" => FlatText("文字与引注", "Text and callouts"),
			"highlight" or "underline" or "squiggly" or "strikeout" or "caret" => FlatText("文本标记", "Text markup"),
			"image" or "stamp" or "snapshot" => FlatText("图片与图章", "Images and stamps"),
			"group" or "revu" => FlatText("批注组", "Groups"),
			"external" or "erase" => FlatText("其他", "Other"),
			_ => FlatText("线条与图形", "Lines and shapes")
		};
		return (category, key switch
		{
			"arrowNote" => ToolName(ArrowCalloutTool), "cloudNote" => ToolName(CloudCalloutTool),
			"image" => UiText.L("图片"), "group" => FlatText("普通批注组", "Annotation group"),
			"revu" => FlatText("外部批注组", "External markup group"), "caret" => FlatText("插入符号", "Caret"),
			"path:line" => FlatText("双圆端虚线（原外观）", "Dashed line with circles (original)"),
			"path:polygon" => FlatText("实色多边形（原外观）", "Solid polygon (original)"),
			"external" => FlatText("外部批注", "External markup"), _ => ToolName(key)
		});
	}

	private static string FlattenAuthor(string author) => author.Length == 0 ? FlatText("未署名", "Unnamed") : author;
	private static Button FlatAction(string label, Action invoke, bool quiet = false)
	{
		var button = new Button { Content = label, Padding = new Thickness(quiet ? 7 : 10, 3, quiet ? 7 : 10, 4),
			MinHeight = 28, MinWidth = 0, FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center };
		if (quiet)
		{
			if (Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var style) && style is Style subtle)
				button.Style = subtle;
			else
			{
				button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
				button.BorderThickness = new Thickness(0);
			}
		}
		button.Click += (_, _) => invoke();
		return button;
	}

	private static CheckBox FlatCheck(string text, bool? value) => new()
	{
		Content = text, IsChecked = value, MinWidth = 0, MinHeight = 26,
		FontSize = UiTypography.Compact, Padding = new Thickness(8,0,0,0),
		HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
		HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
	};

	private static Grid FlatGrid(params double[] widths)
	{
		var grid = new Grid();
		foreach (double w in widths)
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? GridLength.Auto :
				new GridLength(Math.Abs(w), w < 0 ? GridUnitType.Star : GridUnitType.Pixel) });
		return grid;
	}

	private static void FlatPut(Grid grid, FrameworkElement item, int column = 0, int row = 0)
	{
		Grid.SetColumn(item, column);
		Grid.SetRow(item, row);
		grid.Children.Add(item);
	}

	private static void FlatRows(Grid grid, params double[] heights)
	{
		foreach (double h in heights)
			grid.RowDefinitions.Add(new RowDefinition { Height = h == 0 ? GridLength.Auto : new GridLength(h, GridUnitType.Star) });
	}

	private static Border FlatFrame(MainWindow owner, UIElement child)
	{
		var frame = Dialogs.DialogTheme.Load<Border>("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource CardBg}' BorderBrush='{ThemeResource CardBorder}' BorderThickness='1' CornerRadius='3'/>", owner.RootGrid);
		frame.Child = child;
		return frame;
	}

	private static TextBlock FlatLabel(string text, bool strong = false) => new()
	{
		Text = text, FontSize = strong ? UiTypography.Body : UiTypography.Compact,
		FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
		TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
	};

	private sealed record FlatChoice(string Key, string Label, string Group, int Count, string Hint);

	private sealed class FlatFilter
	{
		private readonly MainWindow _owner;
		private readonly bool _authors;
		private readonly string _mine;
		private readonly TextBox _search;
		private readonly StackPanel _list = new() { Padding = new Thickness(6,3,24,3) };
		private readonly TextBlock _count = FlatLabel("");
		private readonly TextBlock _empty = FlatLabel("");
		private readonly HashSet<string> _folded = new();
		private readonly Button _all, _clear, _invert;
		private readonly Button? _myButton, _others;
		private readonly Action _changed;
		private readonly Dictionary<string, CheckBox> _checks = [];
		private readonly List<(CheckBox Check, FlatChoice[] Members)> _groups = [];
		private readonly ScrollViewer _scroll;
		private readonly bool _compactRows = new Windows.UI.ViewManagement.UISettings().TextScaleFactor <= 1;
		private List<FlatChoice> _choices = [];
		private FlatChoice[] _visible = [];
		public Grid View { get; } = FlatGrid(-1);
		private bool Searching => _search.Text.Trim().Length != 0;
		// Only null follows future additions. Explicit selections survive range edits.
		public HashSet<string>? Selected { get; private set; }
		public string SelectionCount => $"{_choices.Count(Has)} / {_choices.Count}";

		public FlatFilter(MainWindow owner, bool authors, string mine, Action changed)
		{
			_owner = owner;
			_authors = authors;
			_mine = mine;
			_changed = changed;
			string name = authors ? FlatText("批注作者", "Authors") : FlatText("批注类型", "Types");
			string id = authors ? "flatAuthor" : "flatKind";
			View.Tag = id + "Panel";
			View.RowSpacing = 5;
			FlatRows(View, 0, 0, 1);
			var title = FlatGrid(-1, 0);
			var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			left.Children.Add(FlatLabel(name, true));
			_count.Foreground = owner.ContractBrush("MutedFg");
			_count.Tag = id + "Count";
			left.Children.Add(_count);
			FlatPut(title, left);
			var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
			_all = Command("All", FlatText("全选", "All"), () =>
			{
				if (Searching) Toggle(MatchingChoices(), true); else Set(null);
			});
			_clear = Command("Clear", FlatText("清空", "Clear"), () =>
			{
				if (Searching) Toggle(MatchingChoices(), false); else Set([]);
			});
			_invert = Command("Invert", FlatText("反选", "Invert"), () => Toggle(MatchingChoices(), null));
			FlatPut(title, actions, 1);
			FlatPut(View, title);
			_search = new TextBox { PlaceholderText = authors ? FlatText("搜索作者", "Search authors") : FlatText("搜索类型", "Search types"),
				FontSize = UiTypography.Compact, Padding = new Thickness(8,5,6,3), VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 30, Tag = id + "Search" };
			AutomationProperties.SetName(_search, _search.PlaceholderText);
			_search.TextChanged += (_, _) => Draw(resetScroll: true);
			var find = FlatGrid(-1, 0);
			find.ColumnSpacing = 4;
			FlatPut(find, _search);
			if (authors)
			{
				_myButton = FlatAction(FlatText("仅我的", "Mine"), () => Only(c => c.Key == _mine), true);
				_myButton.Tag = "flatMine";
				ToolTipService.SetToolTip(_myButton, FlatText("仅选择当前作者 · ", "Only this author · ") + FlattenAuthor(mine));
				_others = FlatAction(FlatText("其他署名", "Others"), () => Only(c => c.Key != _mine && c.Key != ""), true);
				ToolTipService.SetToolTip(_others, FlatText("仅选择其他已署名作者", "Other named authors only"));
				FlatPut(find, new StackPanel { Orientation = Orientation.Horizontal, Children = { _myButton, _others } }, 1);
			}
			FlatPut(View, find, 0, 1);
			_empty.Foreground = owner.ContractBrush("MutedFg");
			_empty.HorizontalAlignment = HorizontalAlignment.Center;
			_empty.TextWrapping = TextWrapping.Wrap;
			_empty.Margin = new Thickness(10,4,10,4);
			_scroll = new ScrollViewer { Tag = id + "Scroll", Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
			AutomationProperties.SetName(_scroll, name);
			FlatPut(View, FlatFrame(owner, new Grid { Children = { _scroll, _empty } }), 0, 2);

			Button Command(string key, string label, Action handler)
			{
				var button = FlatAction(label, handler, true);
				button.Tag = id + key;
				AutomationProperties.SetName(button, name + " · " + label);
				actions.Children.Add(button);
				return button;
			}
		}

		private bool Has(FlatChoice choice) => Selected?.Contains(choice.Key) ?? true;

		private void Only(Func<FlatChoice, bool> predicate)
		{
			_search.Text = "";
			Set(_choices.Where(predicate).Select(c => c.Key).ToHashSet());
		}

		private void Set(HashSet<string>? value)
		{
			Selected = value;
			SyncChecks();
			_changed();
		}

		private void Toggle(IEnumerable<FlatChoice> entries, bool? add)
		{
			var selected = Selected ?? _choices.Select(a => a.Key).ToHashSet();
			foreach (var item in entries)
				if (add ?? !selected.Contains(item.Key)) selected.Add(item.Key); else selected.Remove(item.Key);
			Set(selected);
		}

		public void Update(List<FlatChoice> choices)
		{
			if (_choices.SequenceEqual(choices) && _empty.Text.Length > 0) return;
			_choices = choices;
			_search.IsEnabled = choices.Count > 0 || Searching;
			if (_myButton != null) _myButton.IsEnabled = _mine.Length > 0 && choices.Any(c => c.Key == _mine);
			if (_others != null) _others.IsEnabled = choices.Any(c => c.Key != _mine && c.Key.Length != 0);
			Draw(resetScroll: false);
		}

		// Keep the clicked element, keyboard focus, scroll anchor and tab order intact.
		private void SyncChecks()
		{
			_count.Text = SelectionCount;
			foreach (var choice in _visible)
				if (_checks.TryGetValue(choice.Key, out var box)) box.IsChecked = Has(choice);
			foreach (var (check, members) in _groups)
			{
				int n = members.Count(Has);
				check.IsChecked = n == 0 ? false : n == members.Length ? true : null;
			}
			_all.IsEnabled = _clear.IsEnabled = _invert.IsEnabled = _visible.Length != 0;
		}

		private CheckBox Choice(string label, int count, bool heading = false)
		{
			var check = FlatCheck("", false);
			if (_compactRows) check.Height = 28;
			var content = FlatGrid(-1, 0);
			var text = FlatLabel(label);
			if (heading) text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
			FlatPut(content, text);
			var tally = FlatLabel(count.ToString());
			tally.Foreground = _owner.ContractBrush("MutedFg");
			tally.Margin = new Thickness(8,0,1,0);
			FlatPut(content, tally, 1);
			check.Content = content;
			AutomationProperties.SetName(check, $"{label} · {count}");
			return check;
		}

		// TextChanged may still be queued when a keyboard or automation command arrives.
		private FlatChoice[] MatchingChoices()
		{
			string term = _search.Text.Trim();
			return _choices.Where(a => a.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
				a.Group.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
		}

		private void Draw(bool resetScroll)
		{
			_visible = MatchingChoices();
			_list.Children.Clear();
			_groups.Clear();
			_checks.Clear();
			foreach (var group in _visible.GroupBy(a => a.Group))
			{
				var members = group.ToArray();
				bool folded = !Searching && _folded.Contains(group.Key);
				if (!_authors)
				{
					var summary = Choice(group.Key, group.Sum(a => a.Count), true);
					_groups.Add((summary, members));
					summary.Click += (_, _) => Toggle(members, !members.All(Has));
					var expand = FlatAction("", () =>
					{
						if (!_folded.Remove(group.Key)) _folded.Add(group.Key);
						Draw(resetScroll: false);
					}, true);
					expand.Tag = "flatGroup:" + group.Key;
					expand.Padding = new Thickness(0);
					expand.Width = 24;
					expand.MinHeight = 26;
					expand.Content = Dialogs.DialogTheme.Load<PathIcon>("<PathIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='10' Height='10' Data='" +
						(folded ? "M2 0 L3.5 0 L8.5 5 L3.5 10 L2 10 L7 5 Z" : "M0 2 L5 7 L10 2 L10 3.5 L5 8.5 L0 3.5 Z") + "'/>", _owner.RootGrid);
					expand.IsEnabled = !Searching;
					AutomationProperties.SetName(expand, (folded ? FlatText("展开", "Expand ") : FlatText("折叠", "Collapse ")) + group.Key);
					var row = FlatGrid(24, -1);
					FlatPut(row, expand);
					FlatPut(row, summary, 1);
					_list.Children.Add(row);
					if (folded) continue;
				}
				foreach (var choice in members)
				{
					var check = Choice(choice.Label, choice.Count);
					check.Tag = (_authors ? "flatAuthor:" : "flatKind:") + choice.Key;
					if (!_authors) check.Margin = new Thickness(44,0,0,0);
					ToolTipService.SetToolTip(check, _authors ? choice.Label + "\n" + choice.Hint : choice.Hint);
					check.Click += (_, _) => Toggle([choice], check.IsChecked == true);
					_checks[choice.Key] = check;
					_list.Children.Add(check);
				}
			}
			_empty.Text = _choices.Count == 0 ? FlatText("暂无可选项", "No available options") : FlatText("没有匹配项", "No matches");
			_empty.Visibility = _visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
			string scope = Searching ? FlatText("仅作用于搜索结果", "Applies to search results only") : FlatText("作用于全部选项", "Applies to all options");
			foreach (var button in new[] { _all, _clear, _invert }) ToolTipService.SetToolTip(button, scope);
			SyncChecks();
			if (resetScroll) _scroll.ChangeView(null, 0, null, true);
		}
	}
}
